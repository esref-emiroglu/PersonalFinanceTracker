using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal enum RecurrenceFrequency { Daily, Weekly, Monthly, Yearly }
internal enum RecurrenceOccurrenceStatus { Pending, Paid, Skipped }

internal sealed record RecurringPlan(
    int Id, int WorkspaceId, string Name, string Type, decimal Amount, string Category,
    int? AccountId, DateTime StartDate, RecurrenceFrequency Frequency, DateTime? EndDate,
    string Description, bool IsActive, bool IsCancelled);

internal sealed record RecurringPlanInput(
    string Name, string Type, decimal Amount, string Category, int? AccountId,
    DateTime StartDate, RecurrenceFrequency Frequency, DateTime? EndDate, string Description);

internal sealed record RecurringOccurrence(
    int? Id, int PlanId, string PlanName, string Type, decimal Amount, string Category,
    int? AccountId, string AccountName, DateTime ScheduledDate, DateTime EffectiveDate,
    RecurrenceOccurrenceStatus Status, string Description, int? TransactionId);

/// <summary>Pure recurrence calculation. Monthly dates remain anchored to the original day and clamp at month end.</summary>
internal static class RecurrenceSchedule
{
    internal static DateTime DateAt(RecurringPlanInput plan, int index) => DateAt(
        plan.StartDate.Date, plan.Frequency, index);

    internal static DateTime DateAt(DateTime anchor, RecurrenceFrequency frequency, int index)
    {
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
        return frequency switch
        {
            RecurrenceFrequency.Daily => anchor.AddDays(index),
            RecurrenceFrequency.Weekly => anchor.AddDays(checked(index * 7)),
            RecurrenceFrequency.Monthly => anchor.AddMonths(index),
            RecurrenceFrequency.Yearly => anchor.AddYears(index),
            _ => throw new ArgumentOutOfRangeException(nameof(frequency))
        };
    }

    internal static IReadOnlyList<DateTime> Between(RecurringPlan plan, DateTime start, DateTime end)
    {
        start = start.Date;
        end = end.Date;
        if (end < start) return [];
        var result = new List<DateTime>();
        for (var index = 0; index < 100_000; index++)
        {
            DateTime due;
            try { due = DateAt(plan.StartDate.Date, plan.Frequency, index); }
            catch (ArgumentOutOfRangeException) { break; }
            if (due > end || (plan.EndDate.HasValue && due > plan.EndDate.Value.Date)) break;
            if (due >= start) result.Add(due);
        }
        return result;
    }
}

/// <summary>Workspace-scoped recurring plans and payment occurrences; all mutations are backed up and transactional.</summary>
internal sealed class RecurringPlanStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly TransactionWriteStore _backupProvider;

    internal RecurringPlanStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<RecurringPlan> LoadPlans()
    {
        EnsureSchema();
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id,WorkspaceId,Name,Type,Amount,Category,AccountId,StartDate,Frequency,EndDate,Description,IsActive,IsCancelled FROM RecurringPlans WHERE WorkspaceId=$workspace ORDER BY IsCancelled,IsActive DESC,Name COLLATE NOCASE;";
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        using var reader = command.ExecuteReader();
        var plans = new List<RecurringPlan>();
        while (reader.Read()) plans.Add(ReadPlan(reader));
        return plans;
    }

    internal int Create(RecurringPlanInput input)
    {
        Validate(input);
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            ValidateAccount(connection, transaction, input.AccountId);
            var now = Now();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO RecurringPlans(WorkspaceId,Name,Type,Amount,Category,AccountId,StartDate,Frequency,EndDate,Description,IsActive,CreatedAt,UpdatedAt) VALUES($workspace,$name,$type,$amount,$category,$account,$start,$frequency,$end,$description,1,$now,$now); SELECT last_insert_rowid();";
            Bind(command, input);
            command.Parameters.AddWithValue("$workspace", _workspaceId);
            command.Parameters.AddWithValue("$now", now);
            var id = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            transaction.Commit();
            return id;
        }
        catch { TryRollback(transaction); throw; }
    }

    internal void Update(int id, RecurringPlanInput input)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        Validate(input);
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            ValidateAccount(connection, transaction, input.AccountId);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE RecurringPlans SET Name=$name,Type=$type,Amount=$amount,Category=$category,AccountId=$account,StartDate=$start,Frequency=$frequency,EndDate=$end,Description=$description,UpdatedAt=$now WHERE Id=$id AND WorkspaceId=$workspace AND IsCancelled=0;";
            Bind(command, input);
            command.Parameters.AddWithValue("$now", Now());
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$workspace", _workspaceId);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Düzenlenecek plan bu çalışma alanında bulunamadı.");
            transaction.Commit();
        }
        catch { TryRollback(transaction); throw; }
    }

    /// <summary>Pause/resume and cancellation are soft state changes so occurrence history is retained.</summary>
    internal void SetActive(int id, bool active)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE RecurringPlans SET IsActive=$active,UpdatedAt=$now WHERE Id=$id AND WorkspaceId=$workspace AND IsCancelled=0;";
        command.Parameters.AddWithValue("$active", active ? 1 : 0);
        command.Parameters.AddWithValue("$now", Now());
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Düzenli işlem planı bulunamadı.");
        transaction.Commit();
    }

    internal void CancelPlan(int id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE RecurringPlans SET IsActive=0,IsCancelled=1,UpdatedAt=$now WHERE Id=$id AND WorkspaceId=$workspace AND IsCancelled=0;";
        command.Parameters.AddWithValue("$now", Now());
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("İptal edilecek plan bulunamadı veya zaten iptal edilmiş.");
        transaction.Commit();
    }

    internal IReadOnlyList<RecurringOccurrence> LoadOccurrences(DateTime start, DateTime end)
    {
        EnsureSchema();
        start = start.Date;
        end = end.Date;
        var plans = LoadPlans();
        var states = new Dictionary<(int PlanId, string Date), StoredOccurrence>();
        using (var connection = _database.OpenReadOnly())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT o.Id,o.PlanId,o.ScheduledDate,o.DeferredUntil,o.Status,o.Amount,o.Type,o.Category,o.AccountId,o.Description,o.TransactionId,COALESCE(a.Name,'—') FROM RecurringOccurrences o LEFT JOIN FinancialAccounts a ON a.Id=o.AccountId WHERE o.WorkspaceId=$workspace;";
            command.Parameters.AddWithValue("$workspace", _workspaceId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var key = (reader.GetInt32(1), reader.GetString(2));
                states[key] = new StoredOccurrence(reader.GetInt32(0), reader.IsDBNull(3) ? null : Date(reader.GetString(3)),
                    Enum.Parse<RecurrenceOccurrenceStatus>(reader.GetString(4)), Money(reader.GetString(5)), reader.GetString(6),
                    reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetInt32(10), reader.GetString(11));
            }
        }

        var rows = new List<RecurringOccurrence>();
        foreach (var plan in plans)
        {
            foreach (var due in RecurrenceSchedule.Between(plan, plan.StartDate, end))
            {
                var key = (plan.Id, DateKey(due));
                states.TryGetValue(key, out var state);
                if (!plan.IsActive || plan.IsCancelled)
                {
                    if (state is null || state.Status == RecurrenceOccurrenceStatus.Pending) continue;
                }
                var effective = state?.DeferredUntil ?? due;
                if (effective.Date < start || effective.Date > end) continue;
                rows.Add(new RecurringOccurrence(state?.Id, plan.Id, plan.Name, state?.Type ?? plan.Type,
                    state?.Amount ?? plan.Amount, state?.Category ?? plan.Category, state?.AccountId ?? plan.AccountId,
                    state?.AccountName ?? "—", due, effective, state?.Status ?? RecurrenceOccurrenceStatus.Pending,
                    state?.Description ?? plan.Description, state?.TransactionId));
            }
        }
        return rows.OrderBy(x => x.EffectiveDate).ThenBy(x => x.PlanName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal void Defer(int planId, DateTime scheduledDate, DateTime newDate)
    {
        if (newDate.Date <= scheduledDate.Date) throw new ArgumentException("Erteleme tarihi planlanan tarihten sonra olmalı.");
        MutateOccurrence(planId, scheduledDate, RecurrenceOccurrenceStatus.Pending, newDate.Date, null);
    }

    internal void Skip(int planId, DateTime scheduledDate) =>
        MutateOccurrence(planId, scheduledDate, RecurrenceOccurrenceStatus.Skipped, null, null);

    internal int MarkPaid(int planId, DateTime scheduledDate)
    {
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            var plan = ReadPlanForAction(connection, transaction, planId);
            var due = scheduledDate.Date;
            if (!RecurrenceSchedule.Between(plan, due, due).Contains(due))
                throw new InvalidOperationException("Bu tarih seçilen planın tekrarlama tarihine uymuyor.");
            EnsureOccurrence(connection, transaction, plan, due);
            var occurrence = ReadOccurrence(connection, transaction, plan.Id, due);
            if (occurrence.Status != RecurrenceOccurrenceStatus.Pending)
                throw new InvalidOperationException("Bu ödeme dönemi zaten işlendi veya atlandı.");
            if (occurrence.AccountId.HasValue) ValidateAccount(connection, transaction, occurrence.AccountId);

            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO Transactions(Type,Description,Amount,Category,TransactionDate,WorkspaceId,AccountId) VALUES($type,$description,$amount,$category,$date,$workspace,$account); SELECT last_insert_rowid();";
            insert.Parameters.AddWithValue("$type", occurrence.Type);
            insert.Parameters.AddWithValue("$description", string.IsNullOrWhiteSpace(occurrence.Description) ? plan.Name : occurrence.Description);
            insert.Parameters.AddWithValue("$amount", occurrence.Amount.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$category", occurrence.Category);
            insert.Parameters.AddWithValue("$date", DateKey(due));
            insert.Parameters.AddWithValue("$workspace", _workspaceId);
            insert.Parameters.AddWithValue("$account", (object?)occurrence.AccountId ?? DBNull.Value);
            var transactionId = Convert.ToInt32(insert.ExecuteScalar(), CultureInfo.InvariantCulture);

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE RecurringOccurrences SET Status='Paid',TransactionId=$transaction,UpdatedAt=$now WHERE WorkspaceId=$workspace AND PlanId=$plan AND ScheduledDate=$date AND Status='Pending';";
            update.Parameters.AddWithValue("$transaction", transactionId);
            update.Parameters.AddWithValue("$now", Now());
            update.Parameters.AddWithValue("$workspace", _workspaceId);
            update.Parameters.AddWithValue("$plan", planId);
            update.Parameters.AddWithValue("$date", DateKey(due));
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Ödeme durumu güncellenemedi; hiçbir kayıt kaydedilmedi.");
            transaction.Commit();
            return transactionId;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            TryRollback(transaction);
            throw new InvalidOperationException("Ödeme kaydedilemedi. Hesabı, planı veya işlem bilgilerini kontrol edin.", ex);
        }
        catch { TryRollback(transaction); throw; }
    }

    private void MutateOccurrence(int planId, DateTime scheduledDate, RecurrenceOccurrenceStatus status, DateTime? deferred, int? transactionId)
    {
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            var plan = ReadPlanForAction(connection, transaction, planId);
            var due = scheduledDate.Date;
            if (!RecurrenceSchedule.Between(plan, due, due).Contains(due))
                throw new InvalidOperationException("Bu tarih seçilen planın tekrarlama tarihine uymuyor.");
            EnsureOccurrence(connection, transaction, plan, due);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE RecurringOccurrences SET Status=$status,DeferredUntil=$deferred,TransactionId=$transaction,UpdatedAt=$now WHERE WorkspaceId=$workspace AND PlanId=$plan AND ScheduledDate=$date AND Status='Pending';";
            command.Parameters.AddWithValue("$status", status.ToString());
            command.Parameters.AddWithValue("$deferred", deferred.HasValue ? DateKey(deferred.Value) : DBNull.Value);
            command.Parameters.AddWithValue("$transaction", (object?)transactionId ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", Now());
            command.Parameters.AddWithValue("$workspace", _workspaceId);
            command.Parameters.AddWithValue("$plan", planId);
            command.Parameters.AddWithValue("$date", DateKey(due));
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Bu ödeme dönemi zaten işlendi veya atlandı.");
            transaction.Commit();
        }
        catch { TryRollback(transaction); throw; }
    }

    private void EnsureOccurrence(SqliteConnection connection, SqliteTransaction transaction, RecurringPlan plan, DateTime due)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR IGNORE INTO RecurringOccurrences(WorkspaceId,PlanId,ScheduledDate,Status,Amount,Type,Category,AccountId,Description,CreatedAt,UpdatedAt) VALUES($workspace,$plan,$date,'Pending',$amount,$type,$category,$account,$description,$now,$now);";
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        command.Parameters.AddWithValue("$plan", plan.Id);
        command.Parameters.AddWithValue("$date", DateKey(due));
        command.Parameters.AddWithValue("$amount", plan.Amount.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$type", plan.Type);
        command.Parameters.AddWithValue("$category", plan.Category);
        command.Parameters.AddWithValue("$account", (object?)plan.AccountId ?? DBNull.Value);
        command.Parameters.AddWithValue("$description", plan.Description);
        command.Parameters.AddWithValue("$now", Now());
        command.ExecuteNonQuery();
    }

    private StoredOccurrence ReadOccurrence(SqliteConnection connection, SqliteTransaction transaction, int planId, DateTime due)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id,DeferredUntil,Status,Amount,Type,Category,AccountId,Description,TransactionId,COALESCE((SELECT Name FROM FinancialAccounts WHERE Id=RecurringOccurrences.AccountId),'—') FROM RecurringOccurrences WHERE WorkspaceId=$workspace AND PlanId=$plan AND ScheduledDate=$date;";
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        command.Parameters.AddWithValue("$plan", planId);
        command.Parameters.AddWithValue("$date", DateKey(due));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Ödeme dönemi oluşturulamadı.");
        return new StoredOccurrence(reader.GetInt32(0), reader.IsDBNull(1) ? null : Date(reader.GetString(1)),
            Enum.Parse<RecurrenceOccurrenceStatus>(reader.GetString(2)), Money(reader.GetString(3)), reader.GetString(4),
            reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.GetString(9));
    }

    private RecurringPlan ReadPlanForAction(SqliteConnection connection, SqliteTransaction transaction, int id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id,WorkspaceId,Name,Type,Amount,Category,AccountId,StartDate,Frequency,EndDate,Description,IsActive,IsCancelled FROM RecurringPlans WHERE Id=$id AND WorkspaceId=$workspace;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Düzenli işlem planı bu çalışma alanında bulunamadı.");
        var plan = ReadPlan(reader);
        if (!plan.IsActive || plan.IsCancelled) throw new InvalidOperationException("Duraklatılmış veya iptal edilmiş plan için yeni ödeme işlenemez.");
        return plan;
    }

    private void ValidateAccount(SqliteConnection connection, SqliteTransaction transaction, int? accountId)
    {
        if (!accountId.HasValue) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT IsArchived,CurrencyCode,AccountType FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace;";
        command.Parameters.AddWithValue("$id", accountId.Value);
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Planın hesabı bu çalışma alanında bulunamadı.");
        if (reader.GetInt32(0) != 0) throw new InvalidOperationException("Arşivlenmiş hesaba plan bağlanamaz.");
        if (!string.Equals(reader.GetString(1), "TRY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Gelir/gider tablosu şu anda yalnızca TRY tutarları destekliyor.");
        if (reader.GetString(2) == "CreditCard" && reader.GetString(1) != "TRY")
            throw new InvalidOperationException("Bu işlem modeli kredi kartı para birimini desteklemiyor.");
    }

    private void EnsureSchema()
    {
        if (!_database.SupportsRecurringSchema())
            throw new InvalidOperationException("Düzenli işlemler için şema 4 gerekir. Veritabanı değiştirilmedi; yalnızca test kopyalarında migration yapılabilir.");
    }

    private static RecurringPlan ReadPlan(SqliteDataReader reader)
    {
        if (!Enum.TryParse<RecurrenceFrequency>(reader.GetString(8), out var frequency))
            throw new InvalidDataException("Tekrarlama sıklığı tanınmıyor.");
        return new RecurringPlan(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
            Money(reader.GetString(4)), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetInt32(6),
            Date(reader.GetString(7)), frequency, reader.IsDBNull(9) ? null : Date(reader.GetString(9)),
            reader.GetString(10), reader.GetInt32(11) != 0, reader.GetInt32(12) != 0);
    }

    private static void Validate(RecurringPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100) throw new ArgumentException("Plan adı 1-100 karakter olmalıdır.");
        if (input.Type is not ("Gelir" or "Gider")) throw new ArgumentException("İşlem türü gelir veya gider olmalıdır.");
        if (input.Amount <= 0) throw new ArgumentOutOfRangeException(nameof(input.Amount), "Tutar sıfırdan büyük olmalıdır.");
        if (string.IsNullOrWhiteSpace(input.Category) || input.Category.Trim().Length > 100) throw new ArgumentException("Geçerli bir kategori seçin.");
        if (input.AccountId is null or <= 0) throw new ArgumentException("İlgili bir hesap seçin.");
        if (input.StartDate == default || (input.EndDate.HasValue && input.EndDate.Value.Date < input.StartDate.Date)) throw new ArgumentException("Başlangıç ve bitiş tarihlerini kontrol edin.");
        if (!Enum.IsDefined(input.Frequency)) throw new ArgumentOutOfRangeException(nameof(input.Frequency));
        if (input.Description?.Trim().Length > 200) throw new ArgumentException("Açıklama en fazla 200 karakter olabilir.");
    }

    private static void Bind(SqliteCommand command, RecurringPlanInput input)
    {
        command.Parameters.AddWithValue("$name", input.Name.Trim());
        command.Parameters.AddWithValue("$type", input.Type);
        command.Parameters.AddWithValue("$amount", input.Amount.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$category", input.Category.Trim());
        command.Parameters.AddWithValue("$account", (object?)input.AccountId ?? DBNull.Value);
        command.Parameters.AddWithValue("$start", DateKey(input.StartDate));
        command.Parameters.AddWithValue("$frequency", input.Frequency.ToString());
        command.Parameters.AddWithValue("$end", input.EndDate.HasValue ? DateKey(input.EndDate.Value) : DBNull.Value);
        command.Parameters.AddWithValue("$description", input.Description?.Trim() ?? string.Empty);
    }

    private static string DateKey(DateTime date) => date.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTime Date(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static decimal Money(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
    private static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    private static void TryRollback(SqliteTransaction transaction) { try { transaction.Rollback(); } catch (SqliteException) { } }

    private sealed record StoredOccurrence(int Id, DateTime? DeferredUntil, RecurrenceOccurrenceStatus Status,
        decimal Amount, string Type, string Category, int? AccountId, string Description, int? TransactionId, string AccountName);
}
