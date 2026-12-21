using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Persists user market watchlist symbols in a lazy SQLite table (MarketWatchlist)
/// without modifying PRAGMA user_version.
/// </summary>
internal sealed class WatchlistStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    internal WatchlistStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    internal static IReadOnlyList<WatchlistItemInput> DefaultSamples { get; } =
    [
        new("THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, "TRY"),
        new("AAPL", "Apple Inc.", InvestmentAssetType.Stock, "USD"),
        new("BTC", "Bitcoin", InvestmentAssetType.Crypto, "USD"),
        new("ETH", "Ethereum", InvestmentAssetType.Crypto, "USD"),
        new("GAU", "Gram Altın", InvestmentAssetType.GoldCommodity, "TRY"),
        new("USD", "ABD Doları", InvestmentAssetType.Currency, "TRY"),
        new("AFT", "Ak Portföy Yeni Teknolojiler Fonu", InvestmentAssetType.Fund, "TRY")
    ];

    internal IReadOnlyList<WatchlistItem> Load()
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "MarketWatchlist"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, WorkspaceId, Symbol, Name, AssetType, CurrencyCode, CreatedAtUtc
            FROM MarketWatchlist
            WHERE WorkspaceId = $workspaceId
            ORDER BY Id ASC;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var items = new List<WatchlistItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt32(0);
            var wsId = reader.GetInt32(1);
            var sym = reader.GetString(2);
            var name = reader.GetString(3);
            var type = InvestmentAssetTypes.ParseStorageKey(reader.GetString(4));
            var cur = reader.GetString(5);
            var created = DateTime.TryParse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                ? dt.ToUniversalTime()
                : DateTime.UtcNow;

            items.Add(new WatchlistItem(id, wsId, sym, name, type, cur, created));
        }

        return items;
    }

    internal IReadOnlyList<WatchlistItem> EnsureDefaultsIfEmpty()
    {
        var existing = Load();
        if (existing.Count > 0 || !File.Exists(_database.PathName))
            return existing;

        using (var readConn = _database.OpenReadOnly())
        {
            if (TableExists(readConn, "MarketWatchlistMeta") && IsWorkspaceInitialized(readConn))
                return [];
        }

        AddRange(DefaultSamples);
        return Load();
    }

    internal int Add(WatchlistItemInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalized = NormalizeInput(input);

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTable(connection, transaction);
            var id = UpsertSingle(connection, transaction, normalized);
            MarkWorkspaceInitialized(connection, transaction);
            transaction.Commit();
            return id;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void AddRange(IEnumerable<WatchlistItemInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var list = inputs.Select(NormalizeInput).ToList();
        if (list.Count == 0)
            return;

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTable(connection, transaction);
            foreach (var item in list)
                UpsertSingle(connection, transaction, item);
            MarkWorkspaceInitialized(connection, transaction);
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal bool Remove(int id)
    {
        if (id <= 0 || !File.Exists(_database.PathName))
            return false;

        using var connection = _database.OpenReadWrite();
        if (!TableExists(connection, "MarketWatchlist"))
            return false;

        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTable(connection, transaction);
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "DELETE FROM MarketWatchlist WHERE Id = $id AND WorkspaceId = $workspaceId;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
            var affected = cmd.ExecuteNonQuery();
            MarkWorkspaceInitialized(connection, transaction);
            transaction.Commit();
            return affected > 0;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal int RemoveBySymbol(string symbol, InvestmentAssetType assetType)
    {
        var cleanSymbol = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        if (cleanSymbol.Length == 0 || !File.Exists(_database.PathName))
            return 0;

        using var connection = _database.OpenReadWrite();
        if (!TableExists(connection, "MarketWatchlist"))
            return 0;

        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTable(connection, transaction);
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "DELETE FROM MarketWatchlist WHERE WorkspaceId = $workspaceId AND UPPER(Symbol) = $symbol AND AssetType = $assetType;";
            cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
            cmd.Parameters.AddWithValue("$symbol", cleanSymbol);
            cmd.Parameters.AddWithValue("$assetType", InvestmentAssetTypes.ToStorageKey(assetType));
            var affected = cmd.ExecuteNonQuery();
            MarkWorkspaceInitialized(connection, transaction);
            transaction.Commit();
            return affected;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private bool IsWorkspaceInitialized(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM MarketWatchlistMeta WHERE WorkspaceId = $workspaceId LIMIT 1;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        return cmd.ExecuteScalar() is not null;
    }

    private void MarkWorkspaceInitialized(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT OR IGNORE INTO MarketWatchlistMeta (WorkspaceId, InitializedAtUtc)
            VALUES ($workspaceId, $initializedAtUtc);
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$initializedAtUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private int UpsertSingle(SqliteConnection connection, SqliteTransaction transaction, WatchlistItemInput item)
    {
        var nowUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO MarketWatchlist (WorkspaceId, Symbol, Name, AssetType, CurrencyCode, CreatedAtUtc)
            VALUES ($workspaceId, $symbol, $name, $assetType, $currency, $createdAt)
            ON CONFLICT(WorkspaceId, Symbol, AssetType, CurrencyCode) DO UPDATE SET
                Name = CASE WHEN length(trim(excluded.Name)) > 0 THEN excluded.Name ELSE MarketWatchlist.Name END
            RETURNING Id;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$symbol", item.Symbol);
        cmd.Parameters.AddWithValue("$name", item.Name);
        cmd.Parameters.AddWithValue("$assetType", InvestmentAssetTypes.ToStorageKey(item.AssetType));
        cmd.Parameters.AddWithValue("$currency", item.CurrencyCode);
        cmd.Parameters.AddWithValue("$createdAt", nowUtc);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static WatchlistItemInput NormalizeInput(WatchlistItemInput input)
    {
        var symbol = (input.Symbol ?? string.Empty).Trim().ToUpperInvariant();
        if (symbol.Length is < 1 or > 24)
            throw new ArgumentException("Sembol 1 ile 24 karakter arasında olmalıdır.", nameof(input));

        var currency = (input.CurrencyCode ?? "TRY").Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            throw new ArgumentException("Para birimi 3 harfli ISO kodu olmalıdır.", nameof(input));

        var name = string.IsNullOrWhiteSpace(input.Name) ? symbol : input.Name.Trim();
        if (name.Length > 120) name = name[..120];
        return new WatchlistItemInput(symbol, name, input.AssetType, currency);
    }

    internal static void EnsureTable(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS MarketWatchlist (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                Symbol TEXT NOT NULL CHECK (length(trim(Symbol)) BETWEEN 1 AND 24),
                Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 120),
                AssetType TEXT NOT NULL CHECK (AssetType IN ('Stock', 'Fund', 'GoldCommodity', 'Currency', 'Crypto', 'FixedIncome')),
                CurrencyCode TEXT NOT NULL CHECK (length(CurrencyCode) = 3),
                CreatedAtUtc TEXT NOT NULL,
                UNIQUE (WorkspaceId, Symbol, AssetType, CurrencyCode)
            );
            CREATE INDEX IF NOT EXISTS IX_MarketWatchlist_Workspace
                ON MarketWatchlist (WorkspaceId, Id ASC);
            CREATE TABLE IF NOT EXISTS MarketWatchlistMeta (
                WorkspaceId INTEGER PRIMARY KEY CHECK (WorkspaceId > 0),
                InitializedAtUtc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }
}
