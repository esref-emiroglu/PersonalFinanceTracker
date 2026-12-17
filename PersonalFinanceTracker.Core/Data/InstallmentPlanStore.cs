using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal enum InstallmentStatus
{
    Scheduled,
    Billed,
    Paid,
    Cancelled
}

internal sealed record InstallmentPlan(
    int Id,
    int WorkspaceId,
    int AccountId,
    string AccountName,
    string Description,
    string Category,
    decimal TotalAmount,
    int InstallmentCount,
    DateTime PurchaseDate,
    DateTime FirstStatementDate,
    string CurrencyCode,
    bool IsCancelled,
    DateTime CreatedAt);

internal sealed record InstallmentScheduleItem(
    int Id,
    int PlanId,
    int WorkspaceId,
    int AccountId,
    string AccountName,
    string Description,
    string Category,
    int InstallmentNumber,
    int TotalInstallments,
    decimal Amount,
    DateTime StatementDate,
    DateTime DueDate,
    string CurrencyCode,
    InstallmentStatus Status,
    DateTime? PaidDate,
    int? PaymentMovementId);

internal sealed record InstallmentPlanInput(
    int AccountId,
    string Description,
    string Category,
    decimal TotalAmount,
    int InstallmentCount,
    DateTime PurchaseDate);

/// <summary>
/// Persists credit card installment purchases and monthly installment schedules without altering PRAGMA user_version.
/// </summary>
internal sealed class InstallmentPlanStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly TransactionWriteStore _backupProvider;

    public InstallmentPlanStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public InstallmentPlanStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal InstallmentPlanStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal static IReadOnlyList<decimal> SplitInstallments(decimal totalAmount, int installmentCount)
    {
        if (totalAmount <= 0m) throw new ArgumentOutOfRangeException(nameof(totalAmount), "Taksit toplam tutarı sıfırdan büyük olmalıdır.");
        if (installmentCount is < 2 or > 36) throw new ArgumentOutOfRangeException(nameof(installmentCount), "Taksit sayısı 2 ile 36 arasında olmalıdır.");

        var baseSlice = Math.Floor((totalAmount / installmentCount) * 100m) / 100m;
        var remainder = totalAmount - (baseSlice * installmentCount);
        var slices = new List<decimal>(installmentCount);
        for (var i = 0; i < installmentCount; i++)
        {
            slices.Add(i == installmentCount - 1 ? baseSlice + remainder : baseSlice);
        }
        return slices;
    }

    internal IReadOnlyList<InstallmentPlan> LoadPlans(int? accountId = null, bool includeCancelled = false)
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "InstallmentPlans"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.Id, p.WorkspaceId, p.AccountId, COALESCE(a.Name, 'Kredi Kartı'),
                   p.Description, p.Category, p.TotalAmount, p.InstallmentCount,
                   p.PurchaseDate, p.FirstStatementDate, p.CurrencyCode, p.IsCancelled, p.CreatedAt
            FROM InstallmentPlans p
            LEFT JOIN FinancialAccounts a ON a.Id = p.AccountId
            WHERE p.WorkspaceId = $workspaceId
              AND ($accountId IS NULL OR p.AccountId = $accountId)
              AND ($includeCancelled = 1 OR p.IsCancelled = 0)
            ORDER BY p.PurchaseDate DESC, p.Id DESC;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        command.Parameters.AddWithValue("$accountId", (object?)accountId ?? DBNull.Value);
        command.Parameters.AddWithValue("$includeCancelled", includeCancelled ? 1 : 0);

        var items = new List<InstallmentPlan>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new InstallmentPlan(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                ParseMoney(reader.GetString(6), "Toplam tutar"),
                reader.GetInt32(7),
                DateTime.ParseExact(reader.GetString(8), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTime.ParseExact(reader.GetString(9), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(10),
                reader.GetInt32(11) != 0,
                DateTime.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return items;
    }

    internal IReadOnlyList<InstallmentScheduleItem> LoadSchedule(int? accountId = null, bool includePaid = false, bool includeCancelled = false)
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "InstallmentSchedules"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.Id, s.PlanId, s.WorkspaceId, s.AccountId, COALESCE(a.Name, 'Kredi Kartı'),
                   s.Description, s.Category, s.InstallmentNumber, s.TotalInstallments,
                   s.Amount, s.StatementDate, s.DueDate, s.CurrencyCode, s.Status, s.PaidDate, s.PaymentMovementId
            FROM InstallmentSchedules s
            LEFT JOIN FinancialAccounts a ON a.Id = s.AccountId
            WHERE s.WorkspaceId = $workspaceId
              AND ($accountId IS NULL OR s.AccountId = $accountId)
              AND ($includePaid = 1 OR s.Status <> 'Paid')
              AND ($includeCancelled = 1 OR s.Status <> 'Cancelled')
            ORDER BY s.StatementDate ASC, s.Id ASC;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        command.Parameters.AddWithValue("$accountId", (object?)accountId ?? DBNull.Value);
        command.Parameters.AddWithValue("$includePaid", includePaid ? 1 : 0);
        command.Parameters.AddWithValue("$includeCancelled", includeCancelled ? 1 : 0);

        var items = new List<InstallmentScheduleItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new InstallmentScheduleItem(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                ParseMoney(reader.GetString(9), "Taksit tutarı"),
                DateTime.ParseExact(reader.GetString(10), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTime.ParseExact(reader.GetString(11), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(12),
                Enum.Parse<InstallmentStatus>(reader.GetString(13), ignoreCase: true),
                reader.IsDBNull(14) ? null : DateTime.ParseExact(reader.GetString(14), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.IsDBNull(15) ? null : reader.GetInt32(15)));
        }

        return items;
    }

    internal int CreatePlan(InstallmentPlanInput input, FinancialAccount cardAccount)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(cardAccount);

        if (cardAccount.Type != FinancialAccountType.CreditCard || cardAccount.IsArchived)
            throw new InvalidOperationException("Taksitli harcama yalnızca aktif bir kredi kartı hesabına eklenebilir.");
        if (string.IsNullOrWhiteSpace(input.Description) || input.Description.Trim().Length > 200)
            throw new ArgumentException("Açıklama 1-200 karakter arasında olmalıdır.", nameof(input));
        if (string.IsNullOrWhiteSpace(input.Category) || input.Category.Trim().Length > 60)
            throw new ArgumentException("Kategori 1-60 karakter arasında olmalıdır.", nameof(input));
        if (input.PurchaseDate == default)
            throw new ArgumentException("Geçerli bir harcama tarihi seçin.", nameof(input));

        var slices = SplitInstallments(input.TotalAmount, input.InstallmentCount);
        if (cardAccount.CreditLimit > 0m && input.TotalAmount > cardAccount.AvailableCredit)
            throw new InvalidOperationException($"Taksit toplamı ({input.TotalAmount:N2} {cardAccount.CurrencyCode}) kartın kullanılabilir limitini ({cardAccount.AvailableCredit:N2} {cardAccount.CurrencyCode}) aşıyor.");

        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        var firstStatementDate = CreditCardStatementService.ComputeFirstStatementDate(input.PurchaseDate.Date, cardAccount.StatementDay);
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTablesExist(connection, transaction);

            using var insertPlan = connection.CreateCommand();
            insertPlan.Transaction = transaction;
            insertPlan.CommandText = """
                INSERT INTO InstallmentPlans (
                    WorkspaceId, AccountId, Description, Category, TotalAmount, InstallmentCount,
                    PurchaseDate, FirstStatementDate, CurrencyCode, IsCancelled, CreatedAt
                )
                VALUES (
                    $workspaceId, $accountId, $description, $category, $totalAmount, $count,
                    $purchaseDate, $firstStatement, $currency, 0, $now
                );
                SELECT last_insert_rowid();
                """;
            insertPlan.Parameters.AddWithValue("$workspaceId", _workspaceId);
            insertPlan.Parameters.AddWithValue("$accountId", cardAccount.Id);
            insertPlan.Parameters.AddWithValue("$description", input.Description.Trim());
            insertPlan.Parameters.AddWithValue("$category", input.Category.Trim());
            insertPlan.Parameters.AddWithValue("$totalAmount", input.TotalAmount.ToString(CultureInfo.InvariantCulture));
            insertPlan.Parameters.AddWithValue("$count", input.InstallmentCount);
            insertPlan.Parameters.AddWithValue("$purchaseDate", input.PurchaseDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            insertPlan.Parameters.AddWithValue("$firstStatement", firstStatementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            insertPlan.Parameters.AddWithValue("$currency", cardAccount.CurrencyCode);
            insertPlan.Parameters.AddWithValue("$now", now);

            var planId = Convert.ToInt32(insertPlan.ExecuteScalar(), CultureInfo.InvariantCulture);

            for (var i = 0; i < slices.Count; i++)
            {
                var statementDate = firstStatementDate.AddMonths(i);
                var dueDate = CreditCardStatementService.ComputeDueDate(statementDate, cardAccount.DueDay);

                using var insertRow = connection.CreateCommand();
                insertRow.Transaction = transaction;
                insertRow.CommandText = """
                    INSERT INTO InstallmentSchedules (
                        PlanId, WorkspaceId, AccountId, Description, Category, InstallmentNumber, TotalInstallments,
                        Amount, StatementDate, DueDate, CurrencyCode, Status, PaidDate, PaymentMovementId
                    )
                    VALUES (
                        $planId, $workspaceId, $accountId, $description, $category, $num, $totalCount,
                        $amount, $statementDate, $dueDate, $currency, 'Scheduled', NULL, NULL
                    );
                    """;
                insertRow.Parameters.AddWithValue("$planId", planId);
                insertRow.Parameters.AddWithValue("$workspaceId", _workspaceId);
                insertRow.Parameters.AddWithValue("$accountId", cardAccount.Id);
                insertRow.Parameters.AddWithValue("$description", input.Description.Trim());
                insertRow.Parameters.AddWithValue("$category", input.Category.Trim());
                insertRow.Parameters.AddWithValue("$num", i + 1);
                insertRow.Parameters.AddWithValue("$totalCount", input.InstallmentCount);
                insertRow.Parameters.AddWithValue("$amount", slices[i].ToString(CultureInfo.InvariantCulture));
                insertRow.Parameters.AddWithValue("$statementDate", statementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                insertRow.Parameters.AddWithValue("$dueDate", dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                insertRow.Parameters.AddWithValue("$currency", cardAccount.CurrencyCode);
                insertRow.ExecuteNonQuery();
            }

            transaction.Commit();
            return planId;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal int MarkInstallmentsPaid(int accountId, decimal paymentAmount, DateTime paidDate, int paymentMovementId)
    {
        if (paymentAmount <= 0m) return 0;
        if (!File.Exists(_database.PathName)) return 0;

        var pending = LoadSchedule(accountId, includePaid: false, includeCancelled: false);
        if (pending.Count == 0) return 0;

        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            var remaining = paymentAmount;
            var marked = 0;
            var paidDateStr = paidDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            foreach (var item in pending)
            {
                if (remaining < item.Amount)
                    break;

                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE InstallmentSchedules
                    SET Status = 'Paid',
                        PaidDate = $paidDate,
                        PaymentMovementId = $movementId
                    WHERE Id = $id AND WorkspaceId = $workspaceId AND Status <> 'Paid' AND Status <> 'Cancelled';
                    """;
                update.Parameters.AddWithValue("$paidDate", paidDateStr);
                update.Parameters.AddWithValue("$movementId", paymentMovementId);
                update.Parameters.AddWithValue("$id", item.Id);
                update.Parameters.AddWithValue("$workspaceId", _workspaceId);
                if (update.ExecuteNonQuery() == 1)
                {
                    remaining -= item.Amount;
                    marked++;
                }
            }

            transaction.Commit();
            return marked;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void CancelPlan(int planId)
    {
        if (planId <= 0) throw new ArgumentOutOfRangeException(nameof(planId));
        if (!File.Exists(_database.PathName)) return;

        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            if (!TableExists(connection, "InstallmentPlans", transaction))
                throw new InvalidOperationException("Taksit planı bulunamadı.");

            using (var cancelPlan = connection.CreateCommand())
            {
                cancelPlan.Transaction = transaction;
                cancelPlan.CommandText = "UPDATE InstallmentPlans SET IsCancelled = 1 WHERE Id = $id AND WorkspaceId = $workspaceId AND IsCancelled = 0;";
                cancelPlan.Parameters.AddWithValue("$id", planId);
                cancelPlan.Parameters.AddWithValue("$workspaceId", _workspaceId);
                if (cancelPlan.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("İptal edilecek taksit planı bulunamadı.");
            }

            if (TableExists(connection, "InstallmentSchedules", transaction))
            {
                using var cancelRows = connection.CreateCommand();
                cancelRows.Transaction = transaction;
                cancelRows.CommandText = "UPDATE InstallmentSchedules SET Status = 'Cancelled' WHERE PlanId = $planId AND WorkspaceId = $workspaceId AND Status <> 'Paid';";
                cancelRows.Parameters.AddWithValue("$planId", planId);
                cancelRows.Parameters.AddWithValue("$workspaceId", _workspaceId);
                cancelRows.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı.");
    }

    private static bool TableExists(SqliteConnection connection, string tableName, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }

    private static void EnsureTablesExist(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS InstallmentPlans (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                AccountId INTEGER NOT NULL CHECK (AccountId > 0),
                Description TEXT NOT NULL CHECK (length(trim(Description)) BETWEEN 1 AND 200),
                Category TEXT NOT NULL CHECK (length(trim(Category)) BETWEEN 1 AND 60),
                TotalAmount TEXT NOT NULL,
                InstallmentCount INTEGER NOT NULL CHECK (InstallmentCount BETWEEN 2 AND 36),
                PurchaseDate TEXT NOT NULL,
                FirstStatementDate TEXT NOT NULL,
                CurrencyCode TEXT NOT NULL CHECK (length(CurrencyCode) = 3),
                IsCancelled INTEGER NOT NULL DEFAULT 0 CHECK (IsCancelled IN (0, 1)),
                CreatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_InstallmentPlans_Workspace_Account
                ON InstallmentPlans (WorkspaceId, AccountId, IsCancelled);

            CREATE TABLE IF NOT EXISTS InstallmentSchedules (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                PlanId INTEGER NOT NULL CHECK (PlanId > 0),
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                AccountId INTEGER NOT NULL CHECK (AccountId > 0),
                Description TEXT NOT NULL,
                Category TEXT NOT NULL,
                InstallmentNumber INTEGER NOT NULL,
                TotalInstallments INTEGER NOT NULL,
                Amount TEXT NOT NULL,
                StatementDate TEXT NOT NULL,
                DueDate TEXT NOT NULL,
                CurrencyCode TEXT NOT NULL CHECK (length(CurrencyCode) = 3),
                Status TEXT NOT NULL CHECK (Status IN ('Scheduled', 'Billed', 'Paid', 'Cancelled')),
                PaidDate TEXT NULL,
                PaymentMovementId INTEGER NULL
            );
            CREATE INDEX IF NOT EXISTS IX_InstallmentSchedules_Workspace_Due
                ON InstallmentSchedules (WorkspaceId, AccountId, Status, StatementDate ASC);
            """;
        command.ExecuteNonQuery();
    }

    private static decimal ParseMoney(string value, string field)
    {
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            throw new InvalidDataException($"{field} değeri geçerli bir sayı değil: {value}");
        return parsed;
    }
}
