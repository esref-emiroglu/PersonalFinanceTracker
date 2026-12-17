using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Persists portfolio investment holdings in SQLite without altering PRAGMA user_version
/// or requiring manual schema upgrades.
/// </summary>
internal sealed class InvestmentStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;
    private readonly int _workspaceId;

    public InvestmentStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public InvestmentStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal InvestmentStore(FinanceDatabase database) : this(database, WorkspaceSchemaMigrator.DefaultWorkspaceId) { }

    internal InvestmentStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database);
    }

    internal IReadOnlyList<InvestmentHolding> Load(bool includeClosed = false)
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "Investments"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, WorkspaceId, Symbol, Name, AssetType, Quantity, AverageCost, CurrentPrice, CurrencyCode, PurchaseDate, Notes, UpdatedAt
            FROM Investments
            WHERE WorkspaceId = $workspaceId
            ORDER BY Symbol ASC, Id DESC;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var items = new List<InvestmentHolding>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var quantity = ParseInvariantDecimal(reader.GetString(5), "Adet");
            if (!includeClosed && quantity <= 0m)
                continue;

            items.Add(new InvestmentHolding(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                InvestmentAssetTypes.ParseStorageKey(reader.GetString(4)),
                quantity,
                ParseInvariantDecimal(reader.GetString(6), "Ortalama maliyet"),
                ParseInvariantDecimal(reader.GetString(7), "Güncel fiyat"),
                reader.GetString(8),
                DateTime.ParseExact(reader.GetString(9), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(10),
                DateTime.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return items;
    }

    internal int Create(InvestmentHoldingInput input)
    {
        var normalized = Validate(input);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO Investments (
                    WorkspaceId, Symbol, Name, AssetType, Quantity, AverageCost, CurrentPrice,
                    CurrencyCode, PurchaseDate, Notes, CreatedAt, UpdatedAt
                )
                VALUES (
                    $workspaceId, $symbol, $name, $assetType, $quantity, $averageCost, $currentPrice,
                    $currency, $purchaseDate, $notes, $now, $now
                );
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            BindInput(command, normalized);
            command.Parameters.AddWithValue("$now", now);
            var id = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            transaction.Commit();
            return id;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void Update(int id, InvestmentHoldingInput input)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id), "Yatırım kaydı kimliği geçersiz.");
        var normalized = Validate(input);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE Investments
                SET Symbol = $symbol,
                    Name = $name,
                    AssetType = $assetType,
                    Quantity = $quantity,
                    AverageCost = $averageCost,
                    CurrentPrice = $currentPrice,
                    CurrencyCode = $currency,
                    PurchaseDate = $purchaseDate,
                    Notes = $notes,
                    UpdatedAt = $now
                WHERE Id = $id AND WorkspaceId = $workspaceId;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            BindInput(command, normalized);
            command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Düzenlenecek yatırım kaydı veritabanında bulunamadı.");
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void UpdateCurrentPrice(int id, decimal newPrice)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id), "Yatırım kaydı kimliği geçersiz.");
        if (newPrice < 0m) throw new ArgumentOutOfRangeException(nameof(newPrice), "Güncel fiyat negatif olamaz.");
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE Investments
                SET CurrentPrice = $price,
                    UpdatedAt = $now
                WHERE Id = $id AND WorkspaceId = $workspaceId;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            command.Parameters.AddWithValue("$price", newPrice.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Fiyatı güncellenecek yatırım kaydı veritabanında bulunamadı.");
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal int UpdateCurrentPricesBatch(IReadOnlyDictionary<int, decimal> pricesByHoldingId)
    {
        ArgumentNullException.ThrowIfNull(pricesByHoldingId);
        if (pricesByHoldingId.Count == 0)
            return 0;

        foreach (var (id, price) in pricesByHoldingId)
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(pricesByHoldingId), "Yatırım kaydı kimliği geçersiz.");
            if (price < 0m) throw new ArgumentOutOfRangeException(nameof(pricesByHoldingId), "Güncel fiyat negatif olamaz.");
        }

        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var updated = 0;

            foreach (var (id, price) in pricesByHoldingId)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE Investments
                    SET CurrentPrice = $price,
                        UpdatedAt = $now
                    WHERE Id = $id AND WorkspaceId = $workspaceId;
                    """;
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$workspaceId", _workspaceId);
                command.Parameters.AddWithValue("$price", price.ToString(CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$now", now);
                updated += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return updated;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void Delete(int id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id), "Yatırım kaydı kimliği geçersiz.");
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            if (TableExists(connection, "InvestmentTransactions", transaction))
            {
                using var txCheck = connection.CreateCommand();
                txCheck.Transaction = transaction;
                txCheck.CommandText = """
                    SELECT 1
                    FROM InvestmentTransactions
                    WHERE WorkspaceId = $workspaceId AND HoldingId = $id AND IsCancelled = 0
                    LIMIT 1;
                    """;
                txCheck.Parameters.AddWithValue("$workspaceId", _workspaceId);
                txCheck.Parameters.AddWithValue("$id", id);
                if (txCheck.ExecuteScalar() is not null)
                    throw new InvalidOperationException("Aktif işlem geçmişi bulunan varlık doğrudan silinemez. Önce işlem geçmişinden aktif işlemleri iptal edin veya satış işlemiyle pozisyonu kapatın.");
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM Investments WHERE Id = $id AND WorkspaceId = $workspaceId;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Silinecek yatırım kaydı veritabanında bulunamadı.");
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
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. Yatırım kaydedilmedi.");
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
            CREATE TABLE IF NOT EXISTS Investments (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0),
                Symbol TEXT NOT NULL CHECK (length(trim(Symbol)) BETWEEN 1 AND 24),
                Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 120),
                AssetType TEXT NOT NULL CHECK (AssetType IN ('Stock', 'Fund', 'GoldCommodity', 'Currency', 'Crypto', 'FixedIncome')),
                Quantity TEXT NOT NULL,
                AverageCost TEXT NOT NULL,
                CurrentPrice TEXT NOT NULL,
                CurrencyCode TEXT NOT NULL DEFAULT 'TRY' CHECK (length(CurrencyCode) = 3),
                PurchaseDate TEXT NOT NULL,
                Notes TEXT NOT NULL DEFAULT '',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Investments_Workspace_Type
                ON Investments (WorkspaceId, AssetType, Symbol);
            """;
        command.ExecuteNonQuery();
    }

    private static InvestmentHoldingInput Validate(InvestmentHoldingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var symbol = (input.Symbol ?? string.Empty).Trim().ToUpperInvariant();
        if (symbol.Length is < 1 or > 24)
            throw new ArgumentException("Sembol 1 ile 24 karakter arasında olmalıdır.", nameof(input));

        var name = (input.Name ?? string.Empty).Trim();
        if (name.Length is < 1 or > 120)
            throw new ArgumentException("Varlık adı 1 ile 120 karakter arasında olmalıdır.", nameof(input));

        if (input.Quantity <= 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Adet / miktar sıfırdan büyük olmalıdır.");
        if (input.AverageCost <= 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Ortalama alış fiyatı sıfırdan büyük olmalıdır.");
        if (input.CurrentPrice < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Güncel fiyat negatif olamaz.");

        var currency = (input.CurrencyCode ?? "TRY").Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(c => c is >= 'A' and <= 'Z'))
            throw new ArgumentException("Para birimi 3 harfli kod olmalıdır (örn. TRY, USD).", nameof(input));

        var notes = (input.Notes ?? string.Empty).Trim();
        if (notes.Length > 300)
            throw new ArgumentException("Notlar en fazla 300 karakter olabilir.", nameof(input));

        return new InvestmentHoldingInput(
            symbol,
            name,
            input.AssetType,
            input.Quantity,
            input.AverageCost,
            input.CurrentPrice,
            currency,
            input.PurchaseDate.Date,
            notes);
    }

    private static void BindInput(SqliteCommand command, InvestmentHoldingInput input)
    {
        command.Parameters.AddWithValue("$symbol", input.Symbol);
        command.Parameters.AddWithValue("$name", input.Name);
        command.Parameters.AddWithValue("$assetType", InvestmentAssetTypes.ToStorageKey(input.AssetType));
        command.Parameters.AddWithValue("$quantity", input.Quantity.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$averageCost", input.AverageCost.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$currentPrice", input.CurrentPrice.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$currency", input.CurrencyCode);
        command.Parameters.AddWithValue("$purchaseDate", input.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$notes", input.Notes);
    }

    private static decimal ParseInvariantDecimal(string value, string field)
    {
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            throw new InvalidDataException($"{field} değeri geçerli bir sayı değil: {value}");
        return parsed;
    }
}
