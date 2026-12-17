using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Persists investment buy, sell, and dividend ledger entries atomically with holding position updates
/// without altering PRAGMA user_version.
/// </summary>
internal sealed class InvestmentTransactionStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;
    private readonly int _workspaceId;

    public InvestmentTransactionStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public InvestmentTransactionStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal InvestmentTransactionStore(FinanceDatabase database) : this(database, WorkspaceSchemaMigrator.DefaultWorkspaceId) { }

    internal InvestmentTransactionStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<InvestmentTransaction> Load(int? holdingId = null, bool includeCancelled = true)
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "InvestmentTransactions"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, WorkspaceId, HoldingId, Symbol, HoldingName, TransactionType,
                   Quantity, UnitPrice, Fee, TotalAmount, RealizedProfitLoss, CurrencyCode,
                   AccountId, TransactionDate, Notes, QuantityBefore, AverageCostBefore,
                   IsCancelled, CreatedAt, UpdatedAt
            FROM InvestmentTransactions
            WHERE WorkspaceId = $workspaceId
              AND ($holdingId IS NULL OR HoldingId = $holdingId)
              AND ($includeCancelled = 1 OR IsCancelled = 0)
            ORDER BY TransactionDate DESC, Id DESC;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        command.Parameters.AddWithValue("$holdingId", (object?)holdingId ?? DBNull.Value);
        command.Parameters.AddWithValue("$includeCancelled", includeCancelled ? 1 : 0);

        var items = new List<InvestmentTransaction>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new InvestmentTransaction(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                InvestmentTransactionTypes.ParseStorageKey(reader.GetString(5)),
                ParseInvariantDecimal(reader.GetString(6), "Adet"),
                ParseInvariantDecimal(reader.GetString(7), "Birim fiyat"),
                ParseInvariantDecimal(reader.GetString(8), "Komisyon"),
                ParseInvariantDecimal(reader.GetString(9), "Toplam tutar"),
                ParseInvariantDecimal(reader.GetString(10), "Gerçekleşen kâr/zarar"),
                reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetInt32(12),
                DateTime.ParseExact(reader.GetString(13), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(14),
                ParseInvariantDecimal(reader.GetString(15), "Önceki adet"),
                ParseInvariantDecimal(reader.GetString(16), "Önceki ortalama maliyet"),
                reader.GetInt32(17) != 0,
                DateTime.Parse(reader.GetString(18), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                DateTime.Parse(reader.GetString(19), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return items;
    }

    internal int Record(InvestmentTransactionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.HoldingId <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "Yatırım varlığı kimliği geçersiz.");

        EnsureWorkspaceExists();

        using (var read = _database.OpenReadOnly())
        {
            var preHolding = LoadHolding(read, null, input.HoldingId);
            InvestmentTransactionCalculator.Simulate(preHolding, input);
            ValidateAccount(read, null, input.AccountId, preHolding.CurrencyCode);
        }

        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var holding = LoadHolding(connection, transaction, input.HoldingId);
            var simulation = InvestmentTransactionCalculator.Simulate(holding, input);
            ValidateAccount(connection, transaction, input.AccountId, holding.CurrencyCode);

            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO InvestmentTransactions (
                    WorkspaceId, HoldingId, Symbol, HoldingName, TransactionType,
                    Quantity, UnitPrice, Fee, TotalAmount, RealizedProfitLoss, CurrencyCode,
                    AccountId, TransactionDate, Notes, QuantityBefore, AverageCostBefore,
                    IsCancelled, CreatedAt, UpdatedAt
                )
                VALUES (
                    $workspaceId, $holdingId, $symbol, $holdingName, $txType,
                    $quantity, $unitPrice, $fee, $totalAmount, $realizedPl, $currency,
                    $accountId, $txDate, $notes, $qtyBefore, $avgBefore,
                    0, $now, $now
                );
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$workspaceId", _workspaceId);
            insert.Parameters.AddWithValue("$holdingId", holding.Id);
            insert.Parameters.AddWithValue("$symbol", holding.Symbol);
            insert.Parameters.AddWithValue("$holdingName", holding.Name);
            insert.Parameters.AddWithValue("$txType", InvestmentTransactionTypes.ToStorageKey(input.TransactionType));
            insert.Parameters.AddWithValue("$quantity", simulation.Quantity.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$unitPrice", simulation.UnitPrice.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$fee", simulation.Fee.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$totalAmount", simulation.TotalAmount.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$realizedPl", simulation.RealizedProfitLoss.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$currency", holding.CurrencyCode);
            insert.Parameters.AddWithValue("$accountId", (object?)input.AccountId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$txDate", input.TransactionDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$notes", simulation.NormalizedNotes);
            insert.Parameters.AddWithValue("$qtyBefore", holding.Quantity.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$avgBefore", holding.AverageCost.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$now", now);

            var id = Convert.ToInt32(insert.ExecuteScalar(), CultureInfo.InvariantCulture);

            if (input.TransactionType is InvestmentTransactionType.Buy or InvestmentTransactionType.Sell)
            {
                using var updateHolding = connection.CreateCommand();
                updateHolding.Transaction = transaction;
                updateHolding.CommandText = """
                    UPDATE Investments
                    SET Quantity = $qty,
                        AverageCost = $avg,
                        UpdatedAt = $now
                    WHERE Id = $holdingId AND WorkspaceId = $workspaceId;
                    """;
                updateHolding.Parameters.AddWithValue("$qty", simulation.NewQuantity.ToString(CultureInfo.InvariantCulture));
                updateHolding.Parameters.AddWithValue("$avg", simulation.NewAverageCost.ToString(CultureInfo.InvariantCulture));
                updateHolding.Parameters.AddWithValue("$now", now);
                updateHolding.Parameters.AddWithValue("$holdingId", holding.Id);
                updateHolding.Parameters.AddWithValue("$workspaceId", _workspaceId);
                if (updateHolding.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Yatırım pozisyonu güncellenemedi.");
            }

            transaction.Commit();
            return id;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void Cancel(int transactionId)
    {
        if (transactionId <= 0)
            throw new ArgumentOutOfRangeException(nameof(transactionId), "Yatırım işlem kimliği geçersiz.");

        EnsureWorkspaceExists();

        using (var read = _database.OpenReadOnly())
        {
            EnsureCancellable(read, null, transactionId);
        }

        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var (holdingId, txType, qtyBefore, avgBefore) = EnsureCancellable(connection, transaction, transactionId);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            using var cancel = connection.CreateCommand();
            cancel.Transaction = transaction;
            cancel.CommandText = """
                UPDATE InvestmentTransactions
                SET IsCancelled = 1,
                    UpdatedAt = $now
                WHERE Id = $id AND WorkspaceId = $workspaceId AND IsCancelled = 0;
                """;
            cancel.Parameters.AddWithValue("$now", now);
            cancel.Parameters.AddWithValue("$id", transactionId);
            cancel.Parameters.AddWithValue("$workspaceId", _workspaceId);
            if (cancel.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("İptal edilecek yatırım işlemi bulunamadı veya zaten iptal edilmiş.");

            if (txType is InvestmentTransactionType.Buy or InvestmentTransactionType.Sell)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText = """
                    UPDATE Investments
                    SET Quantity = $qty,
                        AverageCost = $avg,
                        UpdatedAt = $now
                    WHERE Id = $holdingId AND WorkspaceId = $workspaceId;
                    """;
                restore.Parameters.AddWithValue("$qty", qtyBefore.ToString(CultureInfo.InvariantCulture));
                restore.Parameters.AddWithValue("$avg", avgBefore.ToString(CultureInfo.InvariantCulture));
                restore.Parameters.AddWithValue("$now", now);
                restore.Parameters.AddWithValue("$holdingId", holdingId);
                restore.Parameters.AddWithValue("$workspaceId", _workspaceId);
                if (restore.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Yatırım pozisyonu önceki durumuna geri alınamadı.");
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private (int HoldingId, InvestmentTransactionType TxType, decimal QtyBefore, decimal AvgBefore) EnsureCancellable(
        SqliteConnection connection, SqliteTransaction? transaction, int transactionId)
    {
        if (!TableExists(connection, "InvestmentTransactions", transaction))
            throw new InvalidOperationException("Yatırım işlem geçmişi bulunamadı.");

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT HoldingId, TransactionType, QuantityBefore, AverageCostBefore, IsCancelled
            FROM InvestmentTransactions
            WHERE Id = $id AND WorkspaceId = $workspaceId;
            """;
        command.Parameters.AddWithValue("$id", transactionId);
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);

        int holdingId;
        InvestmentTransactionType txType;
        decimal qtyBefore;
        decimal avgBefore;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
                throw new InvalidOperationException("İptal edilecek yatırım işlemi bu çalışma alanında bulunamadı.");
            if (reader.GetInt32(4) != 0)
                throw new InvalidOperationException("Bu yatırım işlemi zaten iptal edilmiş.");

            holdingId = reader.GetInt32(0);
            txType = InvestmentTransactionTypes.ParseStorageKey(reader.GetString(1));
            qtyBefore = ParseInvariantDecimal(reader.GetString(2), "Önceki adet");
            avgBefore = ParseInvariantDecimal(reader.GetString(3), "Önceki ortalama maliyet");
        }

        if (txType is InvestmentTransactionType.Buy or InvestmentTransactionType.Sell)
        {
            using var newer = connection.CreateCommand();
            newer.Transaction = transaction;
            newer.CommandText = """
                SELECT 1
                FROM InvestmentTransactions
                WHERE WorkspaceId = $workspaceId
                  AND HoldingId = $holdingId
                  AND IsCancelled = 0
                  AND TransactionType IN ('Buy', 'Sell')
                  AND Id > $id
                LIMIT 1;
                """;
            newer.Parameters.AddWithValue("$workspaceId", _workspaceId);
            newer.Parameters.AddWithValue("$holdingId", holdingId);
            newer.Parameters.AddWithValue("$id", transactionId);
            if (newer.ExecuteScalar() is not null)
                throw new InvalidOperationException("Bu varlıkta bu işlemden sonra yapılmış alım veya satım bulunuyor. Önce en son pozisyon işlemini iptal edin.");
        }

        return (holdingId, txType, qtyBefore, avgBefore);
    }

    private InvestmentHolding LoadHolding(SqliteConnection connection, SqliteTransaction? transaction, int holdingId)
    {
        if (!TableExists(connection, "Investments", transaction))
            throw new InvalidOperationException("Yatırım varlığı bulunamadı.");

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Id, WorkspaceId, Symbol, Name, AssetType, Quantity, AverageCost, CurrentPrice, CurrencyCode, PurchaseDate, Notes, UpdatedAt
            FROM Investments
            WHERE Id = $holdingId AND WorkspaceId = $workspaceId;
            """;
        command.Parameters.AddWithValue("$holdingId", holdingId);
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException("İşlem yapılacak yatırım varlığı seçili çalışma alanında bulunamadı.");

        return new InvestmentHolding(
            reader.GetInt32(0),
            reader.GetInt32(1),
            reader.GetString(2),
            reader.GetString(3),
            InvestmentAssetTypes.ParseStorageKey(reader.GetString(4)),
            ParseInvariantDecimal(reader.GetString(5), "Adet"),
            ParseInvariantDecimal(reader.GetString(6), "Ortalama maliyet"),
            ParseInvariantDecimal(reader.GetString(7), "Güncel fiyat"),
            reader.GetString(8),
            DateTime.ParseExact(reader.GetString(9), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            reader.GetString(10),
            DateTime.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    private void ValidateAccount(SqliteConnection connection, SqliteTransaction? transaction, int? accountId, string holdingCurrency)
    {
        if (accountId is null) return;
        if (accountId <= 0)
            throw new ArgumentOutOfRangeException(nameof(accountId), "Hesap kimliği geçersiz.");
        if (!_database.SupportsAccountsSchema())
            throw new InvalidOperationException("Hesap bağlantısı için veritabanı şema 2 gereklidir.");

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT WorkspaceId, IsArchived, AccountType, CurrencyCode
            FROM FinancialAccounts
            WHERE Id = $accountId;
            """;
        command.Parameters.AddWithValue("$accountId", accountId.Value);

        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(0) != _workspaceId)
            throw new InvalidOperationException("Seçilen hesap bu çalışma alanında bulunamadı.");
        if (reader.GetInt32(1) != 0)
            throw new InvalidOperationException("Arşivlenmiş hesaplara yatırım işlemi bağlanamaz.");
        if (string.Equals(reader.GetString(2), nameof(FinancialAccountType.CreditCard), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Yatırım işlemleri yalnızca nakit veya banka hesaplarına bağlanabilir.");

        var accountCurrency = reader.GetString(3);
        if (!string.Equals(accountCurrency, holdingCurrency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Seçilen hesabın para birimi ({accountCurrency}) varlığın para birimiyle ({holdingCurrency}) eşleşmiyor.");
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. Yatırım işlemi kaydedilmedi.");
    }

    private static bool TableExists(SqliteConnection connection, string tableName, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }

    private static void EnsureTableExists(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS InvestmentTransactions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0),
                HoldingId INTEGER NOT NULL CHECK (HoldingId > 0),
                Symbol TEXT NOT NULL CHECK (length(trim(Symbol)) BETWEEN 1 AND 24),
                HoldingName TEXT NOT NULL CHECK (length(trim(HoldingName)) BETWEEN 1 AND 120),
                TransactionType TEXT NOT NULL CHECK (TransactionType IN ('Buy', 'Sell', 'Dividend')),
                Quantity TEXT NOT NULL,
                UnitPrice TEXT NOT NULL,
                Fee TEXT NOT NULL,
                TotalAmount TEXT NOT NULL,
                RealizedProfitLoss TEXT NOT NULL,
                CurrencyCode TEXT NOT NULL CHECK (length(CurrencyCode) = 3),
                AccountId INTEGER NULL,
                TransactionDate TEXT NOT NULL,
                Notes TEXT NOT NULL DEFAULT '',
                QuantityBefore TEXT NOT NULL,
                AverageCostBefore TEXT NOT NULL,
                IsCancelled INTEGER NOT NULL DEFAULT 0 CHECK (IsCancelled IN (0, 1)),
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_InvestmentTransactions_Workspace_Date
                ON InvestmentTransactions (WorkspaceId, TransactionDate DESC, Id DESC);
            CREATE INDEX IF NOT EXISTS IX_InvestmentTransactions_Holding_Active
                ON InvestmentTransactions (WorkspaceId, HoldingId, IsCancelled, Id DESC);
            """;
        command.ExecuteNonQuery();
    }

    private static decimal ParseInvariantDecimal(string value, string field)
    {
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            throw new InvalidDataException($"{field} değeri geçerli bir sayı değil: {value}");
        return parsed;
    }
}
