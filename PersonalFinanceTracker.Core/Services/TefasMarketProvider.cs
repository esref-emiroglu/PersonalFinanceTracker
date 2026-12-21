using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace PersonalFinanceTracker.Core;

internal sealed class TefasMarketProvider
{
    internal const string EndpointUrl = "https://www.tefas.gov.tr/api/DB/BindHistoryInfo";
    internal const string ComparisonReturnsUrl = "https://www.tefas.gov.tr/api/DB/BindComparisonFundReturns";
    internal const string WarmupPageUrl = "https://www.tefas.gov.tr/TarihselVeriler.aspx";
    private static readonly TimeSpan BulkCacheTtl = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan SnapshotCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan WarmupTtl = TimeSpan.FromMinutes(15);
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] FundTypes = ["YAT", "EMK", "BYF"];

    private readonly MarketHttpExecutor _http;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _tefasGate = new(1, 1);
    private readonly ConcurrentDictionary<string, (MarketAssetSnapshot Snapshot, int WindowDays, DateTime StoredUtc)> _snapshotCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, MarketPriceQuote> _bulkCache = new Dictionary<string, MarketPriceQuote>(StringComparer.OrdinalIgnoreCase);
    private DateTime _bulkCacheUtc = DateTime.MinValue;
    private DateTime _lastWarmupUtc = DateTime.MinValue;

    internal TefasMarketProvider(MarketHttpExecutor http, Func<DateTime>? utcNow = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    internal async Task<IReadOnlyDictionary<string, MarketPriceQuote>> FetchAllFundQuotesBulkAsync(CancellationToken cancellationToken = default)
    {
        if (_bulkCache.Count > 0 && (_utcNow() - _bulkCacheUtc) < BulkCacheTtl)
            return _bulkCache;

        await _tefasGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_bulkCache.Count > 0 && (_utcNow() - _bulkCacheUtc) < BulkCacheTtl)
                return _bulkCache;

            await WarmupSessionSafeAsync(cancellationToken).ConfigureAwait(false);
            var nowUtc = _utcNow();
            var endDate = nowUtc.Date;
            var startDate = endDate.AddDays(-7);

            var fields = new Dictionary<string, string>
            {
                ["fontip"] = "YAT",
                ["sfontur"] = string.Empty,
                ["fonkod"] = string.Empty,
                ["fongrup"] = string.Empty,
                ["bastarih"] = startDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                ["bittarih"] = endDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                ["fonturkod"] = string.Empty,
                ["fonunvantip"] = string.Empty
            };

            var json = await _http.TryPostFormAsync(EndpointUrl, fields, ConfigureTefasHeaders, cancellationToken).ConfigureAwait(false);
            Dictionary<string, MarketPriceQuote> parsed = [];
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    parsed = ParseBulkBindHistoryInfoJson(json, nowUtc);
                }
                catch (JsonException)
                {
                    parsed = [];
                }
            }

            if (parsed.Count == 0)
            {
                var compFields = new Dictionary<string, string>
                {
                    ["calismatipi"] = "2",
                    ["fontip"] = "YAT",
                    ["sfontur"] = string.Empty,
                    ["kurucukod"] = string.Empty,
                    ["fongrup"] = string.Empty,
                    ["bastarih"] = string.Empty,
                    ["bittarih"] = string.Empty,
                    ["fonturkod"] = string.Empty,
                    ["fonunvantip"] = string.Empty
                };
                var compJson = await _http.TryPostFormAsync(ComparisonReturnsUrl, compFields, ConfigureTefasHeaders, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(compJson))
                {
                    try
                    {
                        parsed = ParseComparisonFundReturnsJson(compJson, nowUtc);
                    }
                    catch (JsonException)
                    {
                        parsed = [];
                    }
                }
            }

            if (parsed.Count > 0)
            {
                _bulkCache = parsed;
                _bulkCacheUtc = nowUtc;
            }

            return _bulkCache;
        }
        finally
        {
            _tefasGate.Release();
        }
    }

    internal async Task<MarketAssetSnapshot?> FetchFundSnapshotAsync(
        string fundCode,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
    {
        var code = (fundCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length == 0 || code.Contains('.', StringComparison.Ordinal))
            return null;

        var primaryWindowDays = Math.Clamp(historyDays, 30, 365);
        var nowUtc = _utcNow();
        if (_snapshotCache.TryGetValue(code, out var cached)
            && (nowUtc - cached.StoredUtc) < SnapshotCacheTtl
            && cached.WindowDays >= primaryWindowDays)
        {
            return cached.Snapshot;
        }

        await _tefasGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            nowUtc = _utcNow();
            if (_snapshotCache.TryGetValue(code, out cached)
                && (nowUtc - cached.StoredUtc) < SnapshotCacheTtl
                && cached.WindowDays >= primaryWindowDays)
            {
                return cached.Snapshot;
            }

            await WarmupSessionSafeAsync(cancellationToken).ConfigureAwait(false);
            var endDate = nowUtc.Date;

            foreach (var fundType in FundTypes)
            {
                var windows = BuildFallbackWindows(primaryWindowDays);
                foreach (var winDays in windows)
                {
                    var snapshot = await QueryWindowAsync(code, fundType, endDate.AddDays(-winDays), endDate, nowUtc, cancellationToken).ConfigureAwait(false);
                    if (snapshot is not null)
                    {
                        _snapshotCache[code] = (snapshot, winDays, nowUtc);
                        return snapshot;
                    }
                }
            }

            return null;
        }
        finally
        {
            _tefasGate.Release();
        }
    }

    private static List<int> BuildFallbackWindows(int primaryWindowDays)
    {
        var list = new List<int> { primaryWindowDays };
        if (primaryWindowDays > 90)
            list.Add(90);
        if (primaryWindowDays > 30)
            list.Add(30);
        if (primaryWindowDays > 14)
            list.Add(14);
        return list;
    }

    private async Task WarmupSessionSafeAsync(CancellationToken cancellationToken)
    {
        if ((_utcNow() - _lastWarmupUtc) < WarmupTtl)
            return;

        try
        {
            await _http.TryGetStringAsync(WarmupPageUrl, req =>
            {
                req.Headers.TryAddWithoutValidation("User-Agent", MarketHttpExecutor.BrowserUserAgent);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            }, cancellationToken).ConfigureAwait(false);
            _lastWarmupUtc = _utcNow();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            _lastWarmupUtc = _utcNow();
        }
    }

    private async Task<MarketAssetSnapshot?> QueryWindowAsync(
        string code,
        string fundType,
        DateTime startDate,
        DateTime endDate,
        DateTime timestampUtc,
        CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, string>
        {
            ["fontip"] = fundType,
            ["sfontur"] = string.Empty,
            ["fonkod"] = code,
            ["fongrup"] = string.Empty,
            ["bastarih"] = startDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            ["bittarih"] = endDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            ["fonturkod"] = string.Empty,
            ["fonunvantip"] = string.Empty
        };

        var json = await _http.TryPostFormAsync(EndpointUrl, fields, ConfigureTefasHeaders, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return ParseBindHistoryInfoJson(json, code, timestampUtc);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static MarketAssetSnapshot? ParseBindHistoryInfoJson(string json, string fundCode, DateTime timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataElem) || dataElem.ValueKind != JsonValueKind.Array)
            return null;

        var byDate = new SortedDictionary<DateTime, MarketPricePoint>();
        string? resolvedName = null;

        foreach (var row in dataElem.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
                continue;

            var price = TryReadPrice(row, "FIYAT");
            if (price is not > 0m)
                continue;

            var date = TryReadDate(row, "TARIH");
            if (!date.HasValue)
                continue;

            if (string.IsNullOrWhiteSpace(resolvedName)
                && row.TryGetProperty("FONUNVAN", out var nameElem)
                && nameElem.ValueKind == JsonValueKind.String)
            {
                resolvedName = nameElem.GetString()?.Trim();
            }

            byDate[date.Value.Date] = new MarketPricePoint(date.Value.Date, decimal.Round(price.Value, 6));
        }

        if (byDate.Count == 0)
            return null;

        var history = byDate.Values.ToList();
        var latest = history[^1];
        decimal? previousClose = history.Count >= 2 ? history[^2].ClosePrice : null;
        decimal? dailyPct = previousClose is > 0m
            ? decimal.Round(((latest.ClosePrice - previousClose.Value) / previousClose.Value) * 100m, 2)
            : null;

        var quote = new MarketPriceQuote(
            fundCode.Trim().ToUpperInvariant(),
            "TRY",
            latest.ClosePrice,
            "TEFAS",
            timestampUtc,
            previousClose,
            dailyPct,
            "TEFAS Günlük",
            resolvedName);

        return new MarketAssetSnapshot(quote, history, HasOhlc: false, IsIntraday: false);
    }

    internal static Dictionary<string, MarketPriceQuote> ParseBulkBindHistoryInfoJson(string json, DateTime timestampUtc)
    {
        var result = new Dictionary<string, MarketPriceQuote>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return result;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataElem) || dataElem.ValueKind != JsonValueKind.Array)
            return result;

        var grouped = new Dictionary<string, (string? Name, SortedDictionary<DateTime, decimal> Prices)>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in dataElem.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
                continue;

            var code = row.TryGetProperty("FONKOD", out var codeEl) && codeEl.ValueKind == JsonValueKind.String
                ? codeEl.GetString()?.Trim().ToUpperInvariant()
                : null;
            if (string.IsNullOrWhiteSpace(code))
                continue;

            var price = TryReadPrice(row, "FIYAT");
            if (price is not > 0m)
                continue;

            var date = TryReadDate(row, "TARIH");
            if (!date.HasValue)
                continue;

            if (!grouped.TryGetValue(code, out var bucket))
            {
                bucket = (null, new SortedDictionary<DateTime, decimal>());
            }

            if (string.IsNullOrWhiteSpace(bucket.Name)
                && row.TryGetProperty("FONUNVAN", out var nameElem)
                && nameElem.ValueKind == JsonValueKind.String)
            {
                bucket.Name = nameElem.GetString()?.Trim();
            }

            bucket.Prices[date.Value.Date] = decimal.Round(price.Value, 6);
            grouped[code] = bucket;
        }

        foreach (var kvp in grouped)
        {
            var points = kvp.Value.Prices.Values.ToList();
            if (points.Count == 0)
                continue;

            var latest = points[^1];
            decimal? previousClose = points.Count >= 2 ? points[^2] : null;
            decimal? dailyPct = previousClose is > 0m
                ? decimal.Round(((latest - previousClose.Value) / previousClose.Value) * 100m, 2)
                : null;

            result[kvp.Key] = new MarketPriceQuote(
                kvp.Key,
                "TRY",
                latest,
                "TEFAS",
                timestampUtc,
                previousClose,
                dailyPct,
                "TEFAS Günlük",
                kvp.Value.Name);
        }

        return result;
    }

    internal static Dictionary<string, MarketPriceQuote> ParseComparisonFundReturnsJson(string json, DateTime timestampUtc)
    {
        var result = new Dictionary<string, MarketPriceQuote>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return result;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataElem) || dataElem.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var row in dataElem.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
                continue;

            var code = row.TryGetProperty("FONKOD", out var codeEl) && codeEl.ValueKind == JsonValueKind.String
                ? codeEl.GetString()?.Trim().ToUpperInvariant()
                : null;
            if (string.IsNullOrWhiteSpace(code))
                continue;

            var price = TryReadPrice(row, "FIYAT") ?? TryReadPrice(row, "SONFIYAT");
            if (price is not > 0m)
                continue;

            var name = row.TryGetProperty("FONUNVAN", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString()?.Trim()
                : null;

            decimal? dailyPct = TryReadSignedDecimal(row, "GETIRI1G") ?? TryReadSignedDecimal(row, "GUNLUKGETIRI");
            decimal? prevClose = dailyPct is { } pct && pct != -100m
                ? decimal.Round(price.Value / (1m + pct / 100m), 6)
                : null;

            result[code] = new MarketPriceQuote(
                code,
                "TRY",
                decimal.Round(price.Value, 6),
                "TEFAS",
                timestampUtc,
                prevClose,
                dailyPct.HasValue ? decimal.Round(dailyPct.Value, 2) : null,
                "TEFAS Günlük",
                name);
        }

        return result;
    }

    private static decimal? TryReadSignedDecimal(JsonElement row, string prop)
    {
        if (!row.TryGetProperty(prop, out var el))
            return null;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dbl))
            return double.IsNaN(dbl) || double.IsInfinity(dbl) || Math.Abs(dbl) > (double)decimal.MaxValue ? null : (decimal)dbl;

        if (el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var inv))
                return inv;
            if (decimal.TryParse(raw, NumberStyles.Number, Turkish, out var tr))
                return tr;
        }

        return null;
    }

    private static void ConfigureTefasHeaders(HttpRequestMessage req)
    {
        req.Headers.TryAddWithoutValidation("User-Agent", MarketHttpExecutor.BrowserUserAgent);
        req.Headers.TryAddWithoutValidation("Referer", "https://www.tefas.gov.tr/TarihselVeriler.aspx");
        req.Headers.TryAddWithoutValidation("Origin", "https://www.tefas.gov.tr");
        req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/javascript, */*; q=0.01");
    }

    private static decimal? TryReadPrice(JsonElement row, string prop)
    {
        if (!row.TryGetProperty(prop, out var el))
            return null;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dbl))
        {
            if (double.IsNaN(dbl) || double.IsInfinity(dbl) || dbl <= 0d || dbl > (double)decimal.MaxValue)
                return null;
            return (decimal)dbl;
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var inv) && inv > 0m)
                return inv;
            if (decimal.TryParse(raw, NumberStyles.Number, Turkish, out var tr) && tr > 0m)
                return tr;
        }

        return null;
    }

    private static DateTime? TryReadDate(JsonElement row, string prop)
    {
        if (!row.TryGetProperty(prop, out var el))
            return null;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var ms))
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.Date;

        if (el.ValueKind != JsonValueKind.String)
            return null;

        var raw = el.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMs))
            return DateTimeOffset.FromUnixTimeMilliseconds(parsedMs).UtcDateTime.Date;

        if (raw.StartsWith("/Date(", StringComparison.Ordinal) && raw.EndsWith(")/", StringComparison.Ordinal))
        {
            var inner = raw[6..^2];
            var plusIdx = inner.IndexOf('+');
            if (plusIdx > 0) inner = inner[..plusIdx];
            if (long.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dotNetMs))
                return DateTimeOffset.FromUnixTimeMilliseconds(dotNetMs).UtcDateTime.Date;
        }

        if (DateTime.TryParseExact(raw, ["dd.MM.yyyy", "yyyy-MM-dd", "dd/MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.Date;

        return null;
    }
}
