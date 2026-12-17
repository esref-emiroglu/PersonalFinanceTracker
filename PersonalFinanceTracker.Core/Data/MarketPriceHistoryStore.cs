using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Persists historical asset price series and latest quote metadata in lazy SQLite sidecar tables
/// (MarketPriceHistory, MarketQuoteCache) without modifying PRAGMA user_version.
/// </summary>
internal sealed class MarketPriceHistoryStore
{
    private readonly FinanceDatabase _database;

    public MarketPriceHistoryStore() : this(FinanceDatabase.ForApplication()) { }

    internal MarketPriceHistoryStore(FinanceDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    internal static string BuildAssetKey(string symbol, InvestmentAssetType assetType, string currencyCode)
    {
        var cleanSymbol = NormalizeSymbol(symbol);
        var cleanCur = NormalizeCurrency(currencyCode);
        return $"{cleanSymbol}|{InvestmentAssetTypes.ToStorageKey(assetType)}|{cleanCur}";
    }

    internal IReadOnlyList<MarketPricePoint> LoadHistory(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        int days = 365)
    {
        if (!File.Exists(_database.PathName))
            return [];

        var cleanSymbol = NormalizeSymbol(symbol);
        if (cleanSymbol.Length == 0)
            return [];

        var typeKey = InvestmentAssetTypes.ToStorageKey(assetType);
        var cur = NormalizeCurrency(currencyCode);
        var cutoff = DateTime.Today.AddDays(-Math.Clamp(days, 1, 3650)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "MarketPriceHistory"))
            return [];

        var hasVolumeColumn = ColumnExists(connection, "MarketPriceHistory", "Volume");
        using var command = connection.CreateCommand();
        command.CommandText = hasVolumeColumn
            ? """
              SELECT PriceDate, ClosePrice, OpenPrice, HighPrice, LowPrice, Volume
              FROM MarketPriceHistory
              WHERE Symbol = $symbol AND AssetType = $assetType AND CurrencyCode = $currency AND PriceDate >= $cutoff
              ORDER BY PriceDate ASC;
              """
            : """
              SELECT PriceDate, ClosePrice, OpenPrice, HighPrice, LowPrice
              FROM MarketPriceHistory
              WHERE Symbol = $symbol AND AssetType = $assetType AND CurrencyCode = $currency AND PriceDate >= $cutoff
              ORDER BY PriceDate ASC;
              """;
        command.Parameters.AddWithValue("$symbol", cleanSymbol);
        command.Parameters.AddWithValue("$assetType", typeKey);
        command.Parameters.AddWithValue("$currency", cur);
        command.Parameters.AddWithValue("$cutoff", cutoff);

        var list = new List<MarketPricePoint>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!DateTime.TryParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            if (!TryParsePositiveDecimal(reader.GetString(1), out var close))
                continue;

            var open = reader.IsDBNull(2) ? (decimal?)null : TryParsePositiveDecimal(reader.GetString(2), out var o) ? o : null;
            var high = reader.IsDBNull(3) ? (decimal?)null : TryParsePositiveDecimal(reader.GetString(3), out var h) ? h : null;
            var low = reader.IsDBNull(4) ? (decimal?)null : TryParsePositiveDecimal(reader.GetString(4), out var l) ? l : null;
            var volume = hasVolumeColumn && !reader.IsDBNull(5)
                && decimal.TryParse(reader.GetString(5), NumberStyles.Number, CultureInfo.InvariantCulture, out var vol)
                && vol >= 0m
                ? vol
                : (decimal?)null;
            list.Add(new MarketPricePoint(date, close, open, high, low, volume));
        }

        return list;
    }

    internal IReadOnlyDictionary<string, IReadOnlyList<MarketPricePoint>> LoadRecentSparklines(
        IEnumerable<InvestmentHolding> holdings,
        int days = 30)
    {
        ArgumentNullException.ThrowIfNull(holdings);
        return LoadRecentSparklines(holdings.Select(h => (h.Symbol, h.AssetType, h.CurrencyCode)), days);
    }

    internal IReadOnlyDictionary<string, IReadOnlyList<MarketPricePoint>> LoadRecentSparklines(
        IEnumerable<(string Symbol, InvestmentAssetType AssetType, string CurrencyCode)> assetKeys,
        int days = 30)
    {
        ArgumentNullException.ThrowIfNull(assetKeys);
        var wantedKeys = new HashSet<string>(
            assetKeys.Select(k => BuildAssetKey(k.Symbol, k.AssetType, k.CurrencyCode)),
            StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, IReadOnlyList<MarketPricePoint>>(StringComparer.OrdinalIgnoreCase);
        if (wantedKeys.Count == 0 || !File.Exists(_database.PathName))
            return result;

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "MarketPriceHistory"))
            return result;

        var cutoff = DateTime.Today.AddDays(-Math.Clamp(days, 1, 3650)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Symbol, AssetType, CurrencyCode, PriceDate, ClosePrice
            FROM MarketPriceHistory
            WHERE PriceDate >= $cutoff
            ORDER BY PriceDate ASC;
            """;
        command.Parameters.AddWithValue("$cutoff", cutoff);

        var buckets = new Dictionary<string, List<MarketPricePoint>>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var symbol = reader.GetString(0);
            var typeRaw = reader.GetString(1);
            var cur = reader.GetString(2);
            var key = $"{symbol.Trim().ToUpperInvariant()}|{typeRaw}|{cur.Trim().ToUpperInvariant()}";
            if (!wantedKeys.Contains(key))
                continue;

            if (!DateTime.TryParseExact(reader.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            if (!TryParsePositiveDecimal(reader.GetString(4), out var close))
                continue;

            if (!buckets.TryGetValue(key, out var pts))
            {
                pts = [];
                buckets[key] = pts;
            }
            pts.Add(new MarketPricePoint(date, close));
        }

        foreach (var (key, pts) in buckets)
            result[key] = pts;

        return result;
    }

    internal IReadOnlyDictionary<string, MarketQuoteMetadata> LoadAllQuoteMetadata()
    {
        var result = new Dictionary<string, MarketQuoteMetadata>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_database.PathName))
            return result;

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "MarketQuoteCache"))
            return result;

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Symbol, AssetType, CurrencyCode, Price, PreviousClose, DailyChangePercent, SourceName, DelayBadge, ResolvedName, LastUpdatedUtc
            FROM MarketQuoteCache;
            """;

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var symbol = reader.GetString(0);
            var assetType = InvestmentAssetTypes.ParseStorageKey(reader.GetString(1));
            var cur = reader.GetString(2);
            if (!TryParsePositiveDecimal(reader.GetString(3), out var price))
                continue;

            var prev = reader.IsDBNull(4) ? (decimal?)null : TryParsePositiveDecimal(reader.GetString(4), out var p) ? p : null;
            var pct = reader.IsDBNull(5) ? (decimal?)null : decimal.TryParse(reader.GetString(5), NumberStyles.Number, CultureInfo.InvariantCulture, out var dp) ? dp : null;
            var sourceName = reader.GetString(6);
            var delayBadge = reader.GetString(7);
            var resolvedName = reader.IsDBNull(8) ? null : reader.GetString(8);
            var updatedUtc = DateTime.TryParse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                ? dt.ToUniversalTime()
                : DateTime.UtcNow;

            var key = BuildAssetKey(symbol, assetType, cur);
            result[key] = new MarketQuoteMetadata(symbol, assetType, cur, price, prev, pct, sourceName, delayBadge, updatedUtc, resolvedName);
        }

        return result;
    }

    internal int UpsertSnapshotBatch(IEnumerable<(InvestmentAssetType AssetType, MarketAssetSnapshot Snapshot)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var validItems = items
            .Where(x => x.Snapshot?.Quote is { Price: > 0m } && !string.IsNullOrWhiteSpace(x.Snapshot.Quote.Symbol))
            .ToList();

        if (validItems.Count == 0)
            return 0;

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTables(connection, transaction);
            var historyRowsWritten = 0;

            using var quoteCmd = connection.CreateCommand();
            quoteCmd.Transaction = transaction;
            quoteCmd.CommandText = """
                INSERT INTO MarketQuoteCache (
                    Symbol, AssetType, CurrencyCode, Price, PreviousClose, DailyChangePercent,
                    SourceName, DelayBadge, ResolvedName, LastUpdatedUtc
                )
                VALUES (
                    $symbol, $assetType, $currency, $price, $prev, $pct,
                    $source, $delay, $name, $updatedUtc
                )
                ON CONFLICT(Symbol, AssetType, CurrencyCode) DO UPDATE SET
                    Price = excluded.Price,
                    PreviousClose = COALESCE(excluded.PreviousClose, MarketQuoteCache.PreviousClose),
                    DailyChangePercent = COALESCE(excluded.DailyChangePercent, MarketQuoteCache.DailyChangePercent),
                    SourceName = excluded.SourceName,
                    DelayBadge = excluded.DelayBadge,
                    ResolvedName = COALESCE(excluded.ResolvedName, MarketQuoteCache.ResolvedName),
                    LastUpdatedUtc = excluded.LastUpdatedUtc;
                """;
            var pSym = quoteCmd.Parameters.Add("$symbol", SqliteType.Text);
            var pType = quoteCmd.Parameters.Add("$assetType", SqliteType.Text);
            var pCur = quoteCmd.Parameters.Add("$currency", SqliteType.Text);
            var pPrice = quoteCmd.Parameters.Add("$price", SqliteType.Text);
            var pPrev = quoteCmd.Parameters.Add("$prev", SqliteType.Text);
            var pPct = quoteCmd.Parameters.Add("$pct", SqliteType.Text);
            var pSrc = quoteCmd.Parameters.Add("$source", SqliteType.Text);
            var pDelay = quoteCmd.Parameters.Add("$delay", SqliteType.Text);
            var pName = quoteCmd.Parameters.Add("$name", SqliteType.Text);
            var pUpd = quoteCmd.Parameters.Add("$updatedUtc", SqliteType.Text);

            using var histCmd = connection.CreateCommand();
            histCmd.Transaction = transaction;
            histCmd.CommandText = """
                INSERT INTO MarketPriceHistory (
                    Symbol, AssetType, CurrencyCode, PriceDate, ClosePrice, OpenPrice, HighPrice, LowPrice, Volume, SourceName
                )
                VALUES (
                    $symbol, $assetType, $currency, $date, $close, $open, $high, $low, $volume, $source
                )
                ON CONFLICT(Symbol, AssetType, CurrencyCode, PriceDate) DO UPDATE SET
                    ClosePrice = excluded.ClosePrice,
                    OpenPrice = COALESCE(excluded.OpenPrice, MarketPriceHistory.OpenPrice),
                    HighPrice = COALESCE(excluded.HighPrice, MarketPriceHistory.HighPrice),
                    LowPrice = COALESCE(excluded.LowPrice, MarketPriceHistory.LowPrice),
                    Volume = COALESCE(excluded.Volume, MarketPriceHistory.Volume),
                    SourceName = excluded.SourceName;
                """;
            var hSym = histCmd.Parameters.Add("$symbol", SqliteType.Text);
            var hType = histCmd.Parameters.Add("$assetType", SqliteType.Text);
            var hCur = histCmd.Parameters.Add("$currency", SqliteType.Text);
            var hDate = histCmd.Parameters.Add("$date", SqliteType.Text);
            var hClose = histCmd.Parameters.Add("$close", SqliteType.Text);
            var hOpen = histCmd.Parameters.Add("$open", SqliteType.Text);
            var hHigh = histCmd.Parameters.Add("$high", SqliteType.Text);
            var hLow = histCmd.Parameters.Add("$low", SqliteType.Text);
            var hVol = histCmd.Parameters.Add("$volume", SqliteType.Text);
            var hSrc = histCmd.Parameters.Add("$source", SqliteType.Text);

            foreach (var (assetType, snapshot) in validItems)
            {
                var q = snapshot.Quote;
                var symbol = NormalizeSymbol(q.Symbol);
                var typeKey = InvestmentAssetTypes.ToStorageKey(assetType);
                var cur = NormalizeCurrency(q.CurrencyCode);
                var source = string.IsNullOrWhiteSpace(q.Source) ? "Manual" : q.Source.Trim();
                var delay = string.IsNullOrWhiteSpace(q.DelayBadge) ? "Canlı" : q.DelayBadge.Trim();
                var updatedUtc = q.UpdatedAtUtc.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(q.UpdatedAtUtc, DateTimeKind.Utc)
                    : q.UpdatedAtUtc.ToUniversalTime();

                pSym.Value = symbol;
                pType.Value = typeKey;
                pCur.Value = cur;
                pPrice.Value = q.Price.ToString(CultureInfo.InvariantCulture);
                pPrev.Value = q.PreviousClose is > 0m ? q.PreviousClose.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
                pPct.Value = q.DailyChangePercent.HasValue ? q.DailyChangePercent.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
                pSrc.Value = source;
                pDelay.Value = delay;
                pName.Value = string.IsNullOrWhiteSpace(q.ResolvedName) ? DBNull.Value : q.ResolvedName.Trim();
                pUpd.Value = updatedUtc.ToString("O", CultureInfo.InvariantCulture);
                quoteCmd.ExecuteNonQuery();

                foreach (var point in snapshot.History)
                {
                    if (point.ClosePrice <= 0m)
                        continue;

                    hSym.Value = symbol;
                    hType.Value = typeKey;
                    hCur.Value = cur;
                    hDate.Value = point.Date.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    hClose.Value = point.ClosePrice.ToString(CultureInfo.InvariantCulture);
                    hOpen.Value = point.OpenPrice is > 0m ? point.OpenPrice.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
                    hHigh.Value = point.HighPrice is > 0m ? point.HighPrice.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
                    hLow.Value = point.LowPrice is > 0m ? point.LowPrice.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
                    hVol.Value = point.Volume is >= 0m ? point.Volume.Value.ToString(CultureInfo.InvariantCulture) : DBNull.Value;
                    hSrc.Value = source;
                    histCmd.ExecuteNonQuery();
                    historyRowsWritten++;
                }
            }

            transaction.Commit();
            return historyRowsWritten;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal static void EnsureTables(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS MarketQuoteCache (
                Symbol TEXT NOT NULL CHECK (length(trim(Symbol)) BETWEEN 1 AND 24),
                AssetType TEXT NOT NULL CHECK (AssetType IN ('Stock', 'Fund', 'GoldCommodity', 'Currency', 'Crypto', 'FixedIncome')),
                CurrencyCode TEXT NOT NULL CHECK (length(CurrencyCode) = 3),
                Price TEXT NOT NULL,
                PreviousClose TEXT NULL,
                DailyChangePercent TEXT NULL,
                SourceName TEXT NOT NULL,
                DelayBadge TEXT NOT NULL DEFAULT 'Canlı',
                ResolvedName TEXT NULL,
                LastUpdatedUtc TEXT NOT NULL,
                PRIMARY KEY (Symbol, AssetType, CurrencyCode)
            );
            CREATE INDEX IF NOT EXISTS IX_MarketQuoteCache_Updated
                ON MarketQuoteCache (LastUpdatedUtc DESC);

            CREATE TABLE IF NOT EXISTS MarketPriceHistory (
                Symbol TEXT NOT NULL CHECK (length(trim(Symbol)) BETWEEN 1 AND 24),
                AssetType TEXT NOT NULL CHECK (AssetType IN ('Stock', 'Fund', 'GoldCommodity', 'Currency', 'Crypto', 'FixedIncome')),
                CurrencyCode TEXT NOT NULL CHECK (length(CurrencyCode) = 3),
                PriceDate TEXT NOT NULL,
                ClosePrice TEXT NOT NULL,
                OpenPrice TEXT NULL,
                HighPrice TEXT NULL,
                LowPrice TEXT NULL,
                Volume TEXT NULL,
                SourceName TEXT NOT NULL DEFAULT 'Manual',
                PRIMARY KEY (Symbol, AssetType, CurrencyCode, PriceDate)
            );
            CREATE INDEX IF NOT EXISTS IX_MarketPriceHistory_Lookup
                ON MarketPriceHistory (Symbol, AssetType, CurrencyCode, PriceDate DESC);
            """;
        command.ExecuteNonQuery();

        if (!ColumnExists(connection, "MarketPriceHistory", "Volume", transaction))
        {
            using var alter = connection.CreateCommand();
            alter.Transaction = transaction;
            alter.CommandText = "ALTER TABLE MarketPriceHistory ADD COLUMN Volume TEXT NULL;";
            alter.ExecuteNonQuery();
        }
    }

    private static bool ColumnExists(SqliteConnection connection, string tableName, string columnName, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string NormalizeSymbol(string? symbol) => (symbol ?? string.Empty).Trim().ToUpperInvariant();

    private static string NormalizeCurrency(string? currencyCode)
    {
        var c = (currencyCode ?? string.Empty).Trim().ToUpperInvariant();
        return c.Length == 3 && c.All(char.IsAsciiLetter) ? c : "TRY";
    }

    private static bool TryParsePositiveDecimal(string raw, out decimal value)
        => decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value) && value > 0m;

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }
}
