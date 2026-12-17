using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace PersonalFinanceTracker.Core;

internal sealed class TefasMarketProvider
{
    internal const string EndpointUrl = "https://www.tefas.gov.tr/api/DB/BindHistoryInfo";
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] FundTypes = ["YAT", "EMK", "BYF"];

    private readonly MarketHttpExecutor _http;
    private readonly Func<DateTime> _utcNow;

    internal TefasMarketProvider(MarketHttpExecutor http, Func<DateTime>? utcNow = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    internal async Task<MarketAssetSnapshot?> FetchFundSnapshotAsync(
        string fundCode,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
    {
        var code = (fundCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length == 0 || code.Contains('.', StringComparison.Ordinal))
            return null;

        var nowUtc = _utcNow();
        var endDate = nowUtc.Date;
        var primaryWindowDays = Math.Clamp(historyDays, 14, 365);

        foreach (var fundType in FundTypes)
        {
            var startDate = endDate.AddDays(-primaryWindowDays);
            var snapshot = await QueryWindowAsync(code, fundType, startDate, endDate, nowUtc, cancellationToken).ConfigureAwait(false);
            if (snapshot is not null)
                return snapshot;

            // Weekend / public holiday / partial history fallback: look back 14 days
            if (primaryWindowDays > 14)
            {
                var recentSnapshot = await QueryWindowAsync(code, fundType, endDate.AddDays(-14), endDate, nowUtc, cancellationToken).ConfigureAwait(false);
                if (recentSnapshot is not null)
                    return recentSnapshot;
            }
        }

        return null;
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
