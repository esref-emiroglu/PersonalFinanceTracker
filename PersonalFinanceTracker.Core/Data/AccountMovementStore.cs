using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal enum AccountMovementType { Transfer, CreditCardPayment }

internal sealed record AccountMovement(
    int Id, int WorkspaceId, AccountMovementType Type, int SourceAccountId, int TargetAccountId,
    string SourceName, string TargetName, decimal Amount, string CurrencyCode,
    DateTime Date, string Description, string IdempotencyKey, bool IsCancelled);

internal sealed record AccountMovementInput(
    AccountMovementType Type, int SourceAccountId, int TargetAccountId, decimal Amount,
    string CurrencyCode, DateTime Date, string Description, string IdempotencyKey);

/// <summary>Atomically records non-income/non-expense movements between accounts.</summary>
internal sealed class AccountMovementStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly TransactionWriteStore _backupProvider;

    internal AccountMovementStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<AccountMovement> Load(bool includeCancelled = true)
    {
        EnsureSchema();
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.Id,m.WorkspaceId,m.MovementType,m.SourceAccountId,m.TargetAccountId,
                   s.Name,t.Name,m.Amount,m.CurrencyCode,m.MovementDate,m.Description,m.IdempotencyKey,m.IsCancelled
            FROM AccountMovements m
            JOIN FinancialAccounts s ON s.Id=m.SourceAccountId
            JOIN FinancialAccounts t ON t.Id=m.TargetAccountId
            WHERE m.WorkspaceId=$workspace AND ($includeCancelled=1 OR m.IsCancelled=0)
            ORDER BY m.MovementDate DESC,m.Id DESC;
            """;
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        command.Parameters.AddWithValue("$includeCancelled", includeCancelled ? 1 : 0);
        using var reader = command.ExecuteReader();
        var items = new List<AccountMovement>();
        while (reader.Read())
        {
            if (!Enum.TryParse<AccountMovementType>(reader.GetString(2), out var type))
                throw new InvalidDataException("Veritabanındaki hesap hareketi türü tanınmıyor.");
            items.Add(new AccountMovement(reader.GetInt32(0), reader.GetInt32(1), type,
                reader.GetInt32(3), reader.GetInt32(4), reader.GetString(5), reader.GetString(6),
                Money(reader.GetString(7)), reader.GetString(8), DateTime.Parse(reader.GetString(9), CultureInfo.InvariantCulture),
                reader.GetString(10), reader.GetString(11), reader.GetInt32(12) != 0));
        }
        return items;
    }

    internal int Create(AccountMovementInput input)
    {
        ValidateInput(input);
        EnsureSchema();
        if (!Guid.TryParse(input.IdempotencyKey, out _))
            throw new ArgumentException("Hareket anahtarı geçersiz.", nameof(input));
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            if (KeyExists(connection, transaction, input.IdempotencyKey))
                throw new InvalidOperationException("Bu hareket zaten kaydedildi.");
            var source = ReadAccount(connection, transaction, input.SourceAccountId);
            var target = ReadAccount(connection, transaction, input.TargetAccountId);
            ValidateAccounts(source, target, input);
            ValidateAvailableFunds(connection, transaction, input, source, target, excludeMovementId: null);

            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO AccountMovements(WorkspaceId,MovementType,SourceAccountId,TargetAccountId,Amount,CurrencyCode,MovementDate,Description,IdempotencyKey,IsCancelled,CreatedAt,UpdatedAt)
                VALUES($workspace,$type,$source,$target,$amount,$currency,$date,$description,$key,0,$now,$now);
                SELECT last_insert_rowid();
                """;
            Bind(command, input);
            command.Parameters.AddWithValue("$workspace", _workspaceId);
            command.Parameters.AddWithValue("$now", now);
            var id = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            transaction.Commit();
            return id;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            TryRollback(transaction);
            throw new InvalidOperationException("Hareket kaydedilemedi. Hesap, çalışma alanı, para birimi veya hareket bilgilerini kontrol edin.", ex);
        }
        catch
        {
            TryRollback(transaction);
            throw;
        }
    }

    internal void Update(int id, AccountMovementInput input)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        ValidateInput(input);
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            var existing = ReadMovement(connection, transaction, id);
            if (existing.IsCancelled) throw new InvalidOperationException("İptal edilmiş hareket düzenlenemez.");
            if (existing.Type != input.Type) throw new InvalidOperationException("Hareket türü düzenleme sırasında değiştirilemez.");
            var source = ReadAccount(connection, transaction, input.SourceAccountId);
            var target = ReadAccount(connection, transaction, input.TargetAccountId);
            ValidateAccounts(source, target, input);
            ValidateAvailableFunds(connection, transaction, input, source, target, id);

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE AccountMovements SET SourceAccountId=$source,TargetAccountId=$target,Amount=$amount,CurrencyCode=$currency,MovementDate=$date,Description=$description,UpdatedAt=$now WHERE Id=$id AND WorkspaceId=$workspace AND IsCancelled=0;";
            Bind(command, input);
            command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$workspace", _workspaceId);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Düzenlenecek hareket bulunamadı.");
            transaction.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            TryRollback(transaction);
            throw new InvalidOperationException("Hareket düzenlenemedi. Hesap, çalışma alanı veya para birimi bilgilerini kontrol edin.", ex);
        }
        catch
        {
            TryRollback(transaction);
            throw;
        }
    }

    internal void Cancel(int id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE AccountMovements SET IsCancelled=1,CancelledAt=$now,UpdatedAt=$now WHERE Id=$id AND WorkspaceId=$workspace AND IsCancelled=0;";
            command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$workspace", _workspaceId);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Hareket bulunamadı veya daha önce iptal edilmiş.");
            transaction.Commit();
        }
        catch { TryRollback(transaction); throw; }
    }

    private bool KeyExists(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM AccountMovements WHERE WorkspaceId=$workspace AND IdempotencyKey=$key);";
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        command.Parameters.AddWithValue("$key", key);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    private FinancialAccount ReadAccount(SqliteConnection connection, SqliteTransaction transaction, int id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id,WorkspaceId,Name,AccountType,BankName,CurrencyCode,OpeningBalance,CreditLimit,OpeningDebt,CreatedAt,UpdatedAt,IsArchived FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Seçilen hesap bu çalışma alanında bulunamadı.");
        if (!Enum.TryParse<FinancialAccountType>(reader.GetString(3), out var type))
            throw new InvalidDataException("Hesap türü tanınmıyor.");
        var account = new FinancialAccount(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), type,
            reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), Money(reader.GetString(6)),
            Money(reader.GetString(7)), Money(reader.GetString(8)), DateTime.Parse(reader.GetString(9), CultureInfo.InvariantCulture),
            DateTime.Parse(reader.GetString(10), CultureInfo.InvariantCulture), reader.GetInt32(11) != 0);
        reader.Close();
        var totals = ReadAccountTotals(connection, transaction, id, null);
        return account with { Income = totals.Income, Expense = totals.Expense, TransferIn = totals.TransferIn,
            TransferOut = totals.TransferOut, CardPaymentsOut = totals.CardPaymentsOut, CardPaymentsIn = totals.CardPaymentsIn };
    }

    private AccountMovement ReadMovement(SqliteConnection connection, SqliteTransaction transaction, int id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id,WorkspaceId,MovementType,SourceAccountId,TargetAccountId,Amount,CurrencyCode,MovementDate,Description,IdempotencyKey,IsCancelled FROM AccountMovements WHERE Id=$id AND WorkspaceId=$workspace;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Düzenlenecek hareket bu çalışma alanında bulunamadı.");
        if (!Enum.TryParse<AccountMovementType>(reader.GetString(2), out var type))
            throw new InvalidDataException("Hareket türü tanınmıyor.");
        return new AccountMovement(reader.GetInt32(0), reader.GetInt32(1), type, reader.GetInt32(3), reader.GetInt32(4),
            string.Empty, string.Empty, Money(reader.GetString(5)), reader.GetString(6),
            DateTime.Parse(reader.GetString(7), CultureInfo.InvariantCulture), reader.GetString(8), reader.GetString(9), reader.GetInt32(10) != 0);
    }

    private void ValidateAvailableFunds(SqliteConnection connection, SqliteTransaction transaction,
        AccountMovementInput input, FinancialAccount source, FinancialAccount target, int? excludeMovementId)
    {
        var sourceTotals = ReadAccountTotals(connection, transaction, source.Id, excludeMovementId);
        source = source with { Income = sourceTotals.Income, Expense = sourceTotals.Expense,
            TransferIn = sourceTotals.TransferIn, TransferOut = sourceTotals.TransferOut,
            CardPaymentsOut = sourceTotals.CardPaymentsOut, CardPaymentsIn = sourceTotals.CardPaymentsIn };
        if (source.Balance < input.Amount)
            throw new InvalidOperationException($"‘{source.Name}’ hesabında yeterli bakiye yok. Kullanılabilir bakiye: {source.Balance.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))} {source.CurrencyCode}.");

        if (input.Type == AccountMovementType.CreditCardPayment)
        {
            var targetTotals = ReadAccountTotals(connection, transaction, target.Id, excludeMovementId);
            target = target with { Income = targetTotals.Income, Expense = targetTotals.Expense,
                TransferIn = targetTotals.TransferIn, TransferOut = targetTotals.TransferOut,
                CardPaymentsOut = targetTotals.CardPaymentsOut, CardPaymentsIn = targetTotals.CardPaymentsIn,
                InstallmentPrincipal = targetTotals.InstallmentPrincipal };
            if (input.Amount > target.Debt)
                throw new InvalidOperationException($"Ödeme mevcut kart borcunu aşamaz. Mevcut borç: {target.Debt.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))} {target.CurrencyCode}.");
        }
    }

    private AccountTotals ReadAccountTotals(SqliteConnection connection, SqliteTransaction transaction, int accountId, int? excludeMovementId)
    {
        var totals = new AccountTotals();
        using (var commands = connection.CreateCommand())
        {
            commands.Transaction = transaction;
            commands.CommandText = "SELECT Type,Amount FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=$account;";
            commands.Parameters.AddWithValue("$workspace", _workspaceId);
            commands.Parameters.AddWithValue("$account", accountId);
            using var rows = commands.ExecuteReader();
            while (rows.Read())
            {
                var amount = Money(rows.GetString(1));
                if (rows.GetString(0) == "Gelir") totals.Income += amount;
                else if (rows.GetString(0) == "Gider") totals.Expense += amount;
            }
        }
        using (var commands = connection.CreateCommand())
        {
            commands.Transaction = transaction;
            commands.CommandText = "SELECT Id,MovementType,SourceAccountId,TargetAccountId,Amount FROM AccountMovements WHERE WorkspaceId=$workspace AND IsCancelled=0 AND (SourceAccountId=$account OR TargetAccountId=$account);";
            commands.Parameters.AddWithValue("$workspace", _workspaceId);
            commands.Parameters.AddWithValue("$account", accountId);
            using var rows = commands.ExecuteReader();
            while (rows.Read())
            {
                if (excludeMovementId == rows.GetInt32(0)) continue;
                var type = rows.GetString(1);
                var isSource = rows.GetInt32(2) == accountId;
                var amount = Money(rows.GetString(4));
                if (type == "Transfer")
                {
                    if (isSource) totals.TransferOut += amount;
                    else totals.TransferIn += amount;
                }
                else if (type == "CreditCardPayment")
                {
                    if (isSource) totals.CardPaymentsOut += amount;
                    else totals.CardPaymentsIn += amount;
                }
            }
        }
        using (var tableCheck = connection.CreateCommand())
        {
            tableCheck.Transaction = transaction;
            tableCheck.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='InstallmentSchedules' LIMIT 1;";
            if (tableCheck.ExecuteScalar() is not null)
            {
                using var inst = connection.CreateCommand();
                inst.Transaction = transaction;
                inst.CommandText = "SELECT Amount FROM InstallmentSchedules WHERE WorkspaceId=$workspace AND AccountId=$account AND Status <> 'Cancelled';";
                inst.Parameters.AddWithValue("$workspace", _workspaceId);
                inst.Parameters.AddWithValue("$account", accountId);
                using var rows = inst.ExecuteReader();
                while (rows.Read())
                {
                    totals.InstallmentPrincipal += Money(rows.GetString(0));
                }
            }
        }
        using (var fxTableCheck = connection.CreateCommand())
        {
            fxTableCheck.Transaction = transaction;
            fxTableCheck.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='FxAccountTransfers' LIMIT 1;";
            if (fxTableCheck.ExecuteScalar() is not null)
            {
                using var fx = connection.CreateCommand();
                fx.Transaction = transaction;
                fx.CommandText = "SELECT SourceAccountId, TargetAccountId, SourceAmount, TargetAmount FROM FxAccountTransfers WHERE WorkspaceId=$workspace AND IsCancelled=0 AND (SourceAccountId=$account OR TargetAccountId=$account);";
                fx.Parameters.AddWithValue("$workspace", _workspaceId);
                fx.Parameters.AddWithValue("$account", accountId);
                using var fxRows = fx.ExecuteReader();
                while (fxRows.Read())
                {
                    if (fxRows.GetInt32(0) == accountId) totals.TransferOut += Money(fxRows.GetString(2));
                    if (fxRows.GetInt32(1) == accountId) totals.TransferIn += Money(fxRows.GetString(3));
                }
            }
        }
        return totals;
    }

    private static void ValidateInput(AccountMovementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Type)) throw new ArgumentOutOfRangeException(nameof(input.Type));
        if (input.SourceAccountId <= 0 || input.TargetAccountId <= 0) throw new ArgumentException("Kaynak ve hedef hesap seçin.");
        if (input.SourceAccountId == input.TargetAccountId) throw new ArgumentException("Kaynak ve hedef hesap aynı olamaz.");
        if (input.Amount <= 0) throw new ArgumentOutOfRangeException(nameof(input.Amount), "Tutar sıfırdan büyük olmalıdır.");
        if (input.CurrencyCode?.Trim().Length != 3) throw new ArgumentException("Para birimi kodu geçersiz.");
        if (input.Date == default) throw new ArgumentException("Geçerli bir tarih seçin.");
        if (string.IsNullOrWhiteSpace(input.Description) || input.Description.Trim().Length > 200)
            throw new ArgumentException("Açıklama 1-200 karakter olmalıdır.");
    }

    private static void ValidateAccounts(FinancialAccount source, FinancialAccount target, AccountMovementInput input)
    {
        if (source.IsArchived || target.IsArchived) throw new InvalidOperationException("Arşivlenmiş hesaplarla yeni hareket yapılamaz.");
        if (source.WorkspaceId != target.WorkspaceId) throw new InvalidOperationException("Farklı çalışma alanları arasında hareket yapılamaz.");
        if (!string.Equals(source.CurrencyCode, target.CurrencyCode, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(source.CurrencyCode, input.CurrencyCode.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Farklı para birimleri arasında kur dönüşümü desteklenmiyor.");
        if (source.Type == FinancialAccountType.CreditCard)
            throw new InvalidOperationException("Kaynak hesap nakit veya banka hesabı olmalıdır.");
        if (input.Type == AccountMovementType.Transfer && target.Type == FinancialAccountType.CreditCard)
            throw new InvalidOperationException("Para transferinin hedefi nakit veya banka hesabı olmalıdır.");
        if (input.Type == AccountMovementType.CreditCardPayment && target.Type != FinancialAccountType.CreditCard)
            throw new InvalidOperationException("Kart borcu ödemesinin hedefi kredi kartı olmalıdır.");
    }

    private static void Bind(SqliteCommand command, AccountMovementInput input)
    {
        command.Parameters.AddWithValue("$type", input.Type.ToString());
        command.Parameters.AddWithValue("$source", input.SourceAccountId);
        command.Parameters.AddWithValue("$target", input.TargetAccountId);
        command.Parameters.AddWithValue("$amount", input.Amount.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$currency", input.CurrencyCode.Trim().ToUpperInvariant());
        command.Parameters.AddWithValue("$date", input.Date.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$description", input.Description.Trim());
        command.Parameters.AddWithValue("$key", input.IdempotencyKey);
    }

    private void EnsureSchema()
    {
        if (!_database.SupportsAccountMovementsSchema())
            throw new InvalidOperationException("Transfer ve kart ödemeleri için veritabanı şema 3 gereklidir. Uygulama veritabanınızı kendiliğinden yükseltmez.");
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id=$id;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null) throw new InvalidOperationException("Seçili çalışma alanı bulunamadı.");
    }

    private static void TryRollback(SqliteTransaction transaction)
    {
        try { transaction.Rollback(); }
        catch (SqliteException) { }
    }

    private static decimal Money(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private sealed class AccountTotals
    {
        internal decimal Income { get; set; }
        internal decimal Expense { get; set; }
        internal decimal TransferIn { get; set; }
        internal decimal TransferOut { get; set; }
        internal decimal CardPaymentsOut { get; set; }
        internal decimal CardPaymentsIn { get; set; }
        internal decimal InstallmentPrincipal { get; set; }
    }
}
