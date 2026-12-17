using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal enum FinancialAccountType { Cash, Bank, CreditCard }

internal sealed record FinancialAccount(
    int Id, int WorkspaceId, string Name, FinancialAccountType Type, string? BankName,
    string CurrencyCode, decimal OpeningBalance, decimal CreditLimit, decimal OpeningDebt,
    DateTime CreatedAt, DateTime UpdatedAt, bool IsArchived,
    decimal Income = 0, decimal Expense = 0,
    decimal TransferIn = 0, decimal TransferOut = 0,
    decimal CardPaymentsOut = 0, decimal CardPaymentsIn = 0,
    decimal InvestmentIn = 0, decimal InvestmentOut = 0,
    int StatementDay = 15, int DueDay = 25, decimal InstallmentPrincipal = 0m)
{
    public decimal Balance => Type == FinancialAccountType.CreditCard ? 0 : OpeningBalance + Income - Expense + TransferIn - TransferOut - CardPaymentsOut + InvestmentIn - InvestmentOut;
    public decimal Debt => Type == FinancialAccountType.CreditCard ? Math.Max(0, OpeningDebt + Expense - Income - CardPaymentsIn + InstallmentPrincipal) : 0;
    public decimal AvailableCredit => Type == FinancialAccountType.CreditCard ? CreditLimit - Debt : 0;
    public string TypeLabel => Type switch { FinancialAccountType.Cash => "Nakit", FinancialAccountType.Bank => "Banka Hesabı", _ => "Kredi Kartı" };
    public string PrimaryValue => FormatMoney(Type == FinancialAccountType.CreditCard ? Debt : Balance, CurrencyCode);
    public string SecondaryValue => Type == FinancialAccountType.CreditCard
        ? $"Limit {FormatMoney(CreditLimit, CurrencyCode)} · Kullanılabilir {FormatMoney(AvailableCredit, CurrencyCode)}"
        : $"Açılış {FormatMoney(OpeningBalance, CurrencyCode)}";
    public string ArchiveAction => IsArchived ? "Yeniden etkinleştir" : "Arşivle";
    private static string FormatMoney(decimal value, string currency) => currency == "TRY"
        ? value.ToString("C2", CultureInfo.GetCultureInfo("tr-TR"))
        : $"{value.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))} {currency}";
}

internal sealed record FinancialAccountInput(
    string Name, FinancialAccountType Type, string? BankName, string CurrencyCode,
    decimal OpeningBalance, decimal CreditLimit, decimal OpeningDebt,
    int StatementDay = 15, int DueDay = 25);

internal sealed class FinancialAccountStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly TransactionWriteStore _backupProvider;

    internal FinancialAccountStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<FinancialAccount> Load(bool includeArchived = false, FinancialAccountType? type = null)
    {
        EnsureSchema();
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id,WorkspaceId,Name,AccountType,BankName,CurrencyCode,OpeningBalance,CreditLimit,OpeningDebt,CreatedAt,UpdatedAt,IsArchived FROM FinancialAccounts WHERE WorkspaceId=$workspaceId AND ($includeArchived=1 OR IsArchived=0) AND ($type IS NULL OR AccountType=$type) ORDER BY IsArchived,AccountType,Name COLLATE NOCASE;";
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        command.Parameters.AddWithValue("$includeArchived", includeArchived ? 1 : 0);
        command.Parameters.AddWithValue("$type", type?.ToString() is { } typeName ? typeName : DBNull.Value);
        var accounts = new List<FinancialAccount>();
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!Enum.TryParse<FinancialAccountType>(reader.GetString(3), out var accountType))
                    throw new InvalidDataException("Veritabanındaki hesap türü tanınmıyor.");
                accounts.Add(new FinancialAccount(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), accountType,
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), Money(reader.GetString(6)),
                    Money(reader.GetString(7)), Money(reader.GetString(8)), DateTime.Parse(reader.GetString(9), CultureInfo.InvariantCulture),
                    DateTime.Parse(reader.GetString(10), CultureInfo.InvariantCulture), reader.GetInt32(11) != 0));
            }
        }
        if (accounts.Count == 0) return accounts;
        var balances = accounts.ToDictionary(x => x.Id, _ => new AccountTotals());
        using (var transactions = connection.CreateCommand())
        {
            transactions.CommandText = "SELECT AccountId,Type,Amount FROM Transactions WHERE WorkspaceId=$workspaceId AND AccountId IS NOT NULL;";
            transactions.Parameters.AddWithValue("$workspaceId", _workspaceId);
            using var rows = transactions.ExecuteReader();
            while (rows.Read())
            {
                var id = rows.GetInt32(0);
                if (!balances.TryGetValue(id, out var totals)) continue;
                var amount = Money(rows.GetString(2));
                if (rows.GetString(1) == "Gelir") totals.Income += amount;
                else if (rows.GetString(1) == "Gider") totals.Expense += amount;
            }
        }
        if (_database.SupportsAccountMovementsSchema())
        {
            using var movements = connection.CreateCommand();
            movements.CommandText = "SELECT MovementType,SourceAccountId,TargetAccountId,Amount FROM AccountMovements WHERE WorkspaceId=$workspace AND IsCancelled=0;";
            movements.Parameters.AddWithValue("$workspace", _workspaceId);
            using var rows = movements.ExecuteReader();
            while (rows.Read())
            {
                var movementType = rows.GetString(0);
                var sourceId = rows.GetInt32(1);
                var targetId = rows.GetInt32(2);
                var amount = Money(rows.GetString(3));
                if (balances.TryGetValue(sourceId, out var source))
                {
                    if (movementType == "Transfer") source.TransferOut += amount;
                    else if (movementType == "CreditCardPayment") source.CardPaymentsOut += amount;
                }
                if (balances.TryGetValue(targetId, out var target))
                {
                    if (movementType == "Transfer") target.TransferIn += amount;
                    else if (movementType == "CreditCardPayment") target.CardPaymentsIn += amount;
                }
            }
        }
        if (TableExists(connection, "InvestmentTransactions"))
        {
            using var investmentTx = connection.CreateCommand();
            investmentTx.CommandText = "SELECT TransactionType,AccountId,TotalAmount FROM InvestmentTransactions WHERE WorkspaceId=$workspace AND AccountId IS NOT NULL AND IsCancelled=0;";
            investmentTx.Parameters.AddWithValue("$workspace", _workspaceId);
            using var rows = investmentTx.ExecuteReader();
            while (rows.Read())
            {
                var txType = rows.GetString(0);
                var accountId = rows.GetInt32(1);
                if (!balances.TryGetValue(accountId, out var totals)) continue;
                var amount = Money(rows.GetString(2));
                if (string.Equals(txType, "Buy", StringComparison.OrdinalIgnoreCase)) totals.InvestmentOut += amount;
                else if (string.Equals(txType, "Sell", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(txType, "Dividend", StringComparison.OrdinalIgnoreCase)) totals.InvestmentIn += amount;
            }
        }
        if (TableExists(connection, "InstallmentSchedules"))
        {
            using var installments = connection.CreateCommand();
            installments.CommandText = "SELECT AccountId,Amount FROM InstallmentSchedules WHERE WorkspaceId=$workspace AND Status <> 'Cancelled';";
            installments.Parameters.AddWithValue("$workspace", _workspaceId);
            using var rows = installments.ExecuteReader();
            while (rows.Read())
            {
                var accountId = rows.GetInt32(0);
                if (!balances.TryGetValue(accountId, out var totals)) continue;
                totals.InstallmentPrincipal += Money(rows.GetString(1));
            }
        }
        if (TableExists(connection, "FxAccountTransfers"))
        {
            using var fxCmd = connection.CreateCommand();
            fxCmd.CommandText = "SELECT SourceAccountId, TargetAccountId, SourceAmount, TargetAmount FROM FxAccountTransfers WHERE WorkspaceId=$workspace AND IsCancelled=0;";
            fxCmd.Parameters.AddWithValue("$workspace", _workspaceId);
            using var fxRows = fxCmd.ExecuteReader();
            while (fxRows.Read())
            {
                var sourceId = fxRows.GetInt32(0);
                var targetId = fxRows.GetInt32(1);
                var srcAmount = Money(fxRows.GetString(2));
                var dstAmount = Money(fxRows.GetString(3));
                if (balances.TryGetValue(sourceId, out var srcTotals)) srcTotals.TransferOut += srcAmount;
                if (balances.TryGetValue(targetId, out var dstTotals)) dstTotals.TransferIn += dstAmount;
            }
        }
        var cardProfiles = new Dictionary<int, (int StatementDay, int DueDay)>();
        if (TableExists(connection, "CreditCardProfiles"))
        {
            using var profiles = connection.CreateCommand();
            profiles.CommandText = "SELECT AccountId,StatementDay,DueDay FROM CreditCardProfiles WHERE WorkspaceId=$workspace;";
            profiles.Parameters.AddWithValue("$workspace", _workspaceId);
            using var rows = profiles.ExecuteReader();
            while (rows.Read())
            {
                cardProfiles[rows.GetInt32(0)] = (rows.GetInt32(1), rows.GetInt32(2));
            }
        }
        return accounts.Select(account =>
        {
            var (statementDay, dueDay) = cardProfiles.TryGetValue(account.Id, out var prof) ? prof : (15, 25);
            return account with
            {
                Income = balances[account.Id].Income,
                Expense = balances[account.Id].Expense,
                TransferIn = balances[account.Id].TransferIn,
                TransferOut = balances[account.Id].TransferOut,
                CardPaymentsOut = balances[account.Id].CardPaymentsOut,
                CardPaymentsIn = balances[account.Id].CardPaymentsIn,
                InvestmentIn = balances[account.Id].InvestmentIn,
                InvestmentOut = balances[account.Id].InvestmentOut,
                StatementDay = statementDay,
                DueDay = dueDay,
                InstallmentPrincipal = balances[account.Id].InstallmentPrincipal
            };
        }).ToList();
    }

    internal int Create(FinancialAccountInput input)
    {
        Validate(input);
        EnsureSchema();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO FinancialAccounts(WorkspaceId,Name,AccountType,BankName,CurrencyCode,OpeningBalance,CreditLimit,OpeningDebt,CreatedAt,UpdatedAt,IsArchived)
                VALUES($workspaceId,$name,$type,$bank,$currency,$opening,$limit,$debt,$now,$now,0);
                SELECT last_insert_rowid();
                """;
            Bind(command, input);
            var id = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (input.Type == FinancialAccountType.CreditCard)
                UpsertCardProfile(connection, transaction, id, input.StatementDay, input.DueDay);
            transaction.Commit();
            return id;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void Update(int id, FinancialAccountInput input)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        Validate(input);
        EnsureSchema();
        long linkedCount;
        using (var read = _database.OpenReadOnly())
        using (var check = read.CreateCommand())
        {
            var hasMovements = _database.SupportsAccountMovementsSchema();
            var hasRecurring = _database.SupportsRecurringSchema();
            var hasInvestments = TableExists(read, "InvestmentTransactions");
            var baseQuery = hasRecurring
                ? "(SELECT COUNT(*) FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=$id) + (SELECT COUNT(*) FROM AccountMovements WHERE WorkspaceId=$workspace AND (SourceAccountId=$id OR TargetAccountId=$id)) + (SELECT COUNT(*) FROM RecurringPlans WHERE WorkspaceId=$workspace AND AccountId=$id) + (SELECT COUNT(*) FROM RecurringOccurrences WHERE WorkspaceId=$workspace AND AccountId=$id)"
                : hasMovements
                    ? "(SELECT COUNT(*) FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=$id) + (SELECT COUNT(*) FROM AccountMovements WHERE WorkspaceId=$workspace AND (SourceAccountId=$id OR TargetAccountId=$id))"
                    : "(SELECT COUNT(*) FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=$id)";
            check.CommandText = hasInvestments
                ? $"SELECT {baseQuery} + (SELECT COUNT(*) FROM InvestmentTransactions WHERE WorkspaceId=$workspace AND AccountId=$id);"
                : $"SELECT {baseQuery};";
            check.Parameters.AddWithValue("$workspace", _workspaceId); check.Parameters.AddWithValue("$id", id);
            linkedCount = Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        if (linkedCount > 0)
        {
            using var read = _database.OpenReadOnly(); using var accountCommand = read.CreateCommand();
            accountCommand.CommandText = "SELECT AccountType,CurrencyCode,OpeningBalance,OpeningDebt FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace;";
            accountCommand.Parameters.AddWithValue("$id", id); accountCommand.Parameters.AddWithValue("$workspace", _workspaceId);
            using var account = accountCommand.ExecuteReader();
            if (!account.Read()) throw new InvalidOperationException("Düzenlenecek hesap bu çalışma alanında bulunamadı.");
            if (account.GetString(0) != input.Type.ToString() || account.GetString(1) != input.CurrencyCode.Trim().ToUpperInvariant()
                || Money(account.GetString(2)) != input.OpeningBalance || Money(account.GetString(3)) != input.OpeningDebt)
                throw new InvalidOperationException("İşlem geçmişi bulunan hesabın türü, para birimi ve açılış değerleri değiştirilemez.");
        }
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE FinancialAccounts SET Name=$name,AccountType=$type,BankName=$bank,CurrencyCode=$currency,OpeningBalance=$opening,CreditLimit=$limit,OpeningDebt=$debt,UpdatedAt=$now WHERE Id=$id AND WorkspaceId=$workspace;";
            Bind(command, input); command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$workspace", _workspaceId);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Düzenlenecek hesap bulunamadı.");
            if (input.Type == FinancialAccountType.CreditCard)
                UpsertCardProfile(connection, transaction, id, input.StatementDay, input.DueDay);
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void SetArchived(int id, bool archived)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        EnsureSchema(); _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite(); using var command = connection.CreateCommand();
        command.CommandText = "UPDATE FinancialAccounts SET IsArchived=$archived,UpdatedAt=$now WHERE Id=$id AND WorkspaceId=$workspace AND IsArchived<>$archived;";
        command.Parameters.AddWithValue("$archived", archived ? 1 : 0); command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$workspace", _workspaceId);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Hesap bulunamadı veya durumu zaten değişmiş.");
    }

    internal void Delete(int id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        EnsureSchema();

        using (var read = _database.OpenReadOnly())
        using (var check = read.CreateCommand())
        {
            var hasMovements = _database.SupportsAccountMovementsSchema();
            var hasRecurring = _database.SupportsRecurringSchema();
            var hasInvestments = TableExists(read, "InvestmentTransactions");
            var invExpr = hasInvestments
                ? "EXISTS(SELECT 1 FROM InvestmentTransactions WHERE WorkspaceId=$workspace AND AccountId=$id)"
                : "0";
            check.CommandText = hasRecurring
                ? $"SELECT EXISTS(SELECT 1 FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace), EXISTS(SELECT 1 FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=$id), EXISTS(SELECT 1 FROM AccountMovements WHERE WorkspaceId=$workspace AND (SourceAccountId=$id OR TargetAccountId=$id)), EXISTS(SELECT 1 FROM RecurringPlans WHERE WorkspaceId=$workspace AND AccountId=$id) OR EXISTS(SELECT 1 FROM RecurringOccurrences WHERE WorkspaceId=$workspace AND AccountId=$id), {invExpr};"
                : hasMovements
                ? $"SELECT EXISTS(SELECT 1 FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace), EXISTS(SELECT 1 FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=$id), EXISTS(SELECT 1 FROM AccountMovements WHERE WorkspaceId=$workspace AND (SourceAccountId=$id OR TargetAccountId=$id)), 0, {invExpr};"
                : $"SELECT EXISTS(SELECT 1 FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace), EXISTS(SELECT 1 FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=$id), 0, 0, {invExpr};";
            check.Parameters.AddWithValue("$id", id);
            check.Parameters.AddWithValue("$workspace", _workspaceId);
            using var result = check.ExecuteReader();
            if (!result.Read() || result.GetInt64(0) == 0)
                throw new InvalidOperationException("Silinecek hesap bu çalışma alanında bulunamadı.");
            if (result.GetInt64(1) != 0 || result.GetInt64(2) != 0 || result.GetInt64(3) != 0 || result.GetInt64(4) != 0)
                throw new InvalidOperationException("İşlem geçmişi bulunan hesap kalıcı olarak silinemez. Geçmiş kayıtları korumak için hesabı arşivleyin.");
        }

        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var baseDelete = _database.SupportsRecurringSchema()
            ? "DELETE FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace AND NOT EXISTS(SELECT 1 FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=FinancialAccounts.Id) AND NOT EXISTS(SELECT 1 FROM AccountMovements WHERE WorkspaceId=$workspace AND (SourceAccountId=FinancialAccounts.Id OR TargetAccountId=FinancialAccounts.Id)) AND NOT EXISTS(SELECT 1 FROM RecurringPlans WHERE WorkspaceId=$workspace AND AccountId=FinancialAccounts.Id) AND NOT EXISTS(SELECT 1 FROM RecurringOccurrences WHERE WorkspaceId=$workspace AND AccountId=FinancialAccounts.Id)"
            : _database.SupportsAccountMovementsSchema()
                ? "DELETE FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace AND NOT EXISTS(SELECT 1 FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=FinancialAccounts.Id) AND NOT EXISTS(SELECT 1 FROM AccountMovements WHERE WorkspaceId=$workspace AND (SourceAccountId=FinancialAccounts.Id OR TargetAccountId=FinancialAccounts.Id))"
                : "DELETE FROM FinancialAccounts WHERE Id=$id AND WorkspaceId=$workspace AND NOT EXISTS(SELECT 1 FROM Transactions WHERE WorkspaceId=$workspace AND AccountId=FinancialAccounts.Id)";
        command.CommandText = TableExists(connection, "InvestmentTransactions", transaction)
            ? baseDelete + " AND NOT EXISTS(SELECT 1 FROM InvestmentTransactions WHERE WorkspaceId=$workspace AND AccountId=FinancialAccounts.Id);"
            : baseDelete + ";";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        if (command.ExecuteNonQuery() != 1)
        {
            transaction.Rollback();
            throw new InvalidOperationException("Hesap bulunamadı veya bu hesaba işlem bağlandı. İşlem geçmişi olan hesaplar silinemez.");
        }
        transaction.Commit();
    }

    internal IReadOnlyList<string> LoadCurrencies() => Load(includeArchived: true).Select(x => x.CurrencyCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private void EnsureSchema()
    {
        if (!_database.SupportsAccountsSchema())
            throw new InvalidOperationException("Hesap yönetimi için veritabanı şema 2 gereklidir. Uygulama veritabanınızı kendiliğinden yükseltmez.");
        using var connection = _database.OpenReadOnly(); using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id=$id;"; command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null) throw new InvalidOperationException("Seçili çalışma alanı bulunamadı.");
    }

    private static void Validate(FinancialAccountInput x)
    {
        ArgumentNullException.ThrowIfNull(x);
        if (string.IsNullOrWhiteSpace(x.Name) || x.Name.Trim().Length > 100) throw new ArgumentException("Hesap adı 1-100 karakter olmalıdır.");
        if (!Enum.IsDefined(x.Type)) throw new ArgumentOutOfRangeException(nameof(x.Type));
        if (x.CurrencyCode?.Trim().Length != 3 || x.CurrencyCode.Any(c => !char.IsAsciiLetter(c))) throw new ArgumentException("Para birimi üç harfli kod olmalıdır (ör. TRY).");
        if (x.OpeningBalance < 0 || x.CreditLimit < 0 || x.OpeningDebt < 0) throw new ArgumentOutOfRangeException(nameof(x), "Tutarlar negatif olamaz.");
        if (x.Type == FinancialAccountType.CreditCard)
        {
            if (x.OpeningDebt > x.CreditLimit) throw new ArgumentException("Başlangıç kart borcu kredi limitini aşamaz.");
            if (x.StatementDay is < 1 or > 28) throw new ArgumentOutOfRangeException(nameof(x), "Hesap kesim günü 1 ile 28 arasında olmalıdır.");
            if (x.DueDay is < 1 or > 28) throw new ArgumentOutOfRangeException(nameof(x), "Son ödeme günü 1 ile 28 arasında olmalıdır.");
        }
        if (x.Type != FinancialAccountType.CreditCard && (x.CreditLimit != 0 || x.OpeningDebt != 0)) throw new ArgumentException("Kredi kartı değerleri yalnızca kredi kartında kullanılabilir.");
        if (x.Type == FinancialAccountType.Cash && !string.IsNullOrWhiteSpace(x.BankName)) throw new ArgumentException("Nakit hesabında banka adı kullanılamaz.");
    }

    private void UpsertCardProfile(SqliteConnection connection, SqliteTransaction transaction, int accountId, int statementDay, int dueDay)
    {
        using (var ddl = connection.CreateCommand())
        {
            ddl.Transaction = transaction;
            ddl.CommandText = """
                CREATE TABLE IF NOT EXISTS CreditCardProfiles (
                    AccountId INTEGER PRIMARY KEY,
                    WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                    StatementDay INTEGER NOT NULL CHECK (StatementDay BETWEEN 1 AND 28),
                    DueDay INTEGER NOT NULL CHECK (DueDay BETWEEN 1 AND 28),
                    UpdatedAt TEXT NOT NULL
                );
                """;
            ddl.ExecuteNonQuery();
        }
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO CreditCardProfiles (AccountId, WorkspaceId, StatementDay, DueDay, UpdatedAt)
            VALUES ($accountId, $workspace, $statementDay, $dueDay, $now)
            ON CONFLICT(AccountId) DO UPDATE SET
                StatementDay = excluded.StatementDay,
                DueDay = excluded.DueDay,
                UpdatedAt = excluded.UpdatedAt;
            """;
        cmd.Parameters.AddWithValue("$accountId", accountId);
        cmd.Parameters.AddWithValue("$workspace", _workspaceId);
        cmd.Parameters.AddWithValue("$statementDay", statementDay);
        cmd.Parameters.AddWithValue("$dueDay", dueDay);
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private void Bind(SqliteCommand command, FinancialAccountInput x)
    {
        command.Parameters.AddWithValue("$workspaceId", _workspaceId); command.Parameters.AddWithValue("$name", x.Name.Trim());
        command.Parameters.AddWithValue("$type", x.Type.ToString()); command.Parameters.AddWithValue("$bank", (object?)NormalizeBank(x) ?? DBNull.Value);
        command.Parameters.AddWithValue("$currency", x.CurrencyCode.Trim().ToUpperInvariant());
        command.Parameters.AddWithValue("$opening", x.OpeningBalance.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$limit", x.CreditLimit.ToString(CultureInfo.InvariantCulture)); command.Parameters.AddWithValue("$debt", x.OpeningDebt.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
    }
    private static string? NormalizeBank(FinancialAccountInput x) => x.Type == FinancialAccountType.Cash || string.IsNullOrWhiteSpace(x.BankName) ? null : x.BankName.Trim();
    private static decimal Money(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static bool TableExists(SqliteConnection connection, string name, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", name);
        return command.ExecuteScalar() is not null;
    }

    private sealed class AccountTotals
    {
        internal decimal Income { get; set; }
        internal decimal Expense { get; set; }
        internal decimal TransferIn { get; set; }
        internal decimal TransferOut { get; set; }
        internal decimal CardPaymentsOut { get; set; }
        internal decimal CardPaymentsIn { get; set; }
        internal decimal InvestmentIn { get; set; }
        internal decimal InvestmentOut { get; set; }
        internal decimal InstallmentPrincipal { get; set; }
    }
}
