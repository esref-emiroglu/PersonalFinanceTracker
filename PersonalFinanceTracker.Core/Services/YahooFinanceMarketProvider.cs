using System.Text.Json;

namespace PersonalFinanceTracker.Core;

internal sealed class YahooFinanceMarketProvider
{
    private readonly MarketHttpExecutor _http;
    private readonly Func<DateTime> _utcNow;

    internal YahooFinanceMarketProvider(MarketHttpExecutor http, Func<DateTime>? utcNow = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    internal Task<MarketAssetSnapshot?> FetchEquityOrEtfAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
        => FetchEquityOrEtfCoreAsync(symbol, assetType, currencyCode, historyDays, isIntraday: false, cancellationToken);

    internal async Task<MarketAssetSnapshot?> FetchIntradayEquityOrEtfAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        CancellationToken cancellationToken = default)
        => await FetchEquityOrEtfCoreAsync(symbol, assetType, currencyCode, historyDays: 1, isIntraday: true, cancellationToken).ConfigureAwait(false);

    private async Task<MarketAssetSnapshot?> FetchEquityOrEtfCoreAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        int historyDays,
        bool isIntraday,
        CancellationToken cancellationToken)
    {
        var cleanSymbol = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        if (cleanSymbol.Length == 0)
            return null;

        var currency = NormalizeCurrency(currencyCode);
        var candidates = new List<string>(2);
        if ((assetType == InvestmentAssetType.Stock || assetType == InvestmentAssetType.Fund)
            && string.Equals(currency, "TRY", StringComparison.OrdinalIgnoreCase)
            && !cleanSymbol.StartsWith('^')
            && !cleanSymbol.Contains('.', StringComparison.Ordinal)
            && !cleanSymbol.Contains('=', StringComparison.Ordinal)
            && !cleanSymbol.Contains('-', StringComparison.Ordinal))
        {
            candidates.Add($"{cleanSymbol}.IS");
        }
        candidates.Add(cleanSymbol);

        foreach (var candidate in candidates)
        {
            var snapshot = isIntraday
                ? await FetchIntradayRawChartAsync(candidate, cleanSymbol, cancellationToken).ConfigureAwait(false)
                : await FetchRawChartSnapshotAsync(candidate, cleanSymbol, historyDays, cancellationToken).ConfigureAwait(false);
            if (snapshot is not null && snapshot.Quote.Price > 0m)
                return snapshot;
        }

        return null;
    }

    internal async Task<MarketAssetSnapshot?> FetchIntradayRawChartAsync(
        string yahooTicker,
        string? logicalSymbol = null,
        CancellationToken cancellationToken = default,
        string sourceName = "Yahoo",
        string delayBadge = "15 dk gecikmeli")
    {
        var ticker = (yahooTicker ?? string.Empty).Trim();
        if (ticker.Length == 0)
            return null;

        string[] hosts = ["query1.finance.yahoo.com", "query2.finance.yahoo.com"];
        string[] ranges = ["1d", "5d"];

        foreach (var range in ranges)
        {
            foreach (var host in hosts)
            {
                var url = $"https://{host}/v8/finance/chart/{Uri.EscapeDataString(ticker)}?interval=15m&range={range}";
                var json = await _http.TryGetStringAsync(url, null, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json))
                    continue;

                try
                {
                    var parsed = ParseYahooChartSnapshot(
                        json,
                        logicalSymbol ?? ticker,
                        _utcNow(),
                        sourceName,
                        delayBadge,
                        allowChartPreviousCloseFallback: true,
                        isIntraday: true);
                    if (parsed is not null && parsed.Quote.Price > 0m && parsed.History.Count >= 2)
                        return parsed;
                }
                catch (JsonException)
                {
                    // Try mirror host
                }
            }
        }

        return null;
    }

    internal async Task<MarketAssetSnapshot?> FetchRawChartSnapshotAsync(
        string yahooTicker,
        string? logicalSymbol = null,
        int historyDays = 365,
        CancellationToken cancellationToken = default,
        string sourceName = "Yahoo",
        string delayBadge = "15 dk gecikmeli")
    {
        var ticker = (yahooTicker ?? string.Empty).Trim();
        if (ticker.Length == 0)
            return null;

        var range = ResolveRange(historyDays);
        string[] hosts = ["query1.finance.yahoo.com", "query2.finance.yahoo.com"];

        foreach (var host in hosts)
        {
            var url = $"https://{host}/v8/finance/chart/{Uri.EscapeDataString(ticker)}?interval=1d&range={range}";
            var json = await _http.TryGetStringAsync(url, null, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                continue;

            try
            {
                var parsed = ParseYahooChartSnapshot(
                    json,
                    logicalSymbol ?? ticker,
                    _utcNow(),
                    sourceName,
                    delayBadge,
                    allowChartPreviousCloseFallback: range is "1d" or "5d");
                if (parsed is not null && parsed.Quote.Price > 0m)
                    return parsed;
            }
            catch (JsonException)
            {
                // Try mirror host
            }
        }

        return null;
    }

    internal static MarketAssetSnapshot? ParseYahooChartSnapshot(
        string json,
        string symbol,
        DateTime timestampUtc,
        string sourceName = "Yahoo",
        string delayBadge = "15 dk gecikmeli",
        bool allowChartPreviousCloseFallback = false,
        bool isIntraday = false)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("chart", out var chart)
            || !chart.TryGetProperty("result", out var results)
            || results.ValueKind != JsonValueKind.Array
            || results.GetArrayLength() == 0)
            return null;

        var first = results[0];
        if (!first.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
            return null;

        var resolvedCurrency = meta.TryGetProperty("currency", out var curElem) && curElem.ValueKind == JsonValueKind.String
            ? NormalizeCurrency(curElem.GetString())
            : "USD";

        var resolvedName = TryGetNonEmptyString(meta, "shortName")
            ?? TryGetNonEmptyString(meta, "longName")
            ?? TryGetNonEmptyString(meta, "symbol");

        var history = ParseHistoryPoints(first, isIntraday);
        var marketPrice = TryGetPositiveDecimal(meta, "regularMarketPrice")
            ?? (history.Count > 0 ? history[^1].ClosePrice : (decimal?)null);

        if (marketPrice is not > 0m)
            return null;

        // Guard against Yahoo's chartPreviousClose pitfall on 1mo/3mo/1y ranges:
        // chartPreviousClose on multi-month charts is the window start, NOT yesterday's close.
        var previousClose = TryGetPositiveDecimal(meta, "regularMarketPreviousClose")
            ?? TryGetPositiveDecimal(meta, "previousClose");

        if (previousClose is not > 0m && history.Count >= 2 && !isIntraday)
        {
            var lastDate = history[^1].Date;
            previousClose = history[^1].ClosePrice == marketPrice.Value || lastDate.Date >= DateTime.UtcNow.Date.AddDays(-1)
                ? history[^2].ClosePrice
                : history[^1].ClosePrice;
        }

        if (previousClose is not > 0m && allowChartPreviousCloseFallback)
            previousClose = TryGetPositiveDecimal(meta, "chartPreviousClose");

        decimal? dailyChangePct = previousClose is > 0m
            ? decimal.Round(((marketPrice.Value - previousClose.Value) / previousClose.Value) * 100m, 2)
            : null;

        var roundedPrice = marketPrice.Value < 10m
            ? decimal.Round(marketPrice.Value, 4)
            : decimal.Round(marketPrice.Value, 2);

        var quote = new MarketPriceQuote(
            symbol.Trim().ToUpperInvariant(),
            resolvedCurrency,
            roundedPrice,
            sourceName,
            timestampUtc,
            previousClose.HasValue ? decimal.Round(previousClose.Value, marketPrice.Value < 10m ? 4 : 2) : null,
            dailyChangePct,
            delayBadge,
            resolvedName);

        return new MarketAssetSnapshot(quote, history, HasOhlc: true, IsIntraday: isIntraday);
    }

    private static List<MarketPricePoint> ParseHistoryPoints(JsonElement resultElement, bool isIntraday)
    {
        if (!resultElement.TryGetProperty("timestamp", out var tsElem) || tsElem.ValueKind != JsonValueKind.Array)
            return [];

        if (!resultElement.TryGetProperty("indicators", out var indElem)
            || !indElem.TryGetProperty("quote", out var quotesElem)
            || quotesElem.ValueKind != JsonValueKind.Array
            || quotesElem.GetArrayLength() == 0)
            return [];

        var quoteObj = quotesElem[0];
        if (!quoteObj.TryGetProperty("close", out var closesElem) || closesElem.ValueKind != JsonValueKind.Array)
            return [];

        quoteObj.TryGetProperty("open", out var opensElem);
        quoteObj.TryGetProperty("high", out var highsElem);
        quoteObj.TryGetProperty("low", out var lowsElem);
        quoteObj.TryGetProperty("volume", out var volumesElem);

        var count = Math.Min(tsElem.GetArrayLength(), closesElem.GetArrayLength());
        var byDate = new SortedDictionary<DateTime, MarketPricePoint>();

        for (var i = 0; i < count; i++)
        {
            if (tsElem[i].ValueKind != JsonValueKind.Number || !tsElem[i].TryGetInt64(out var unixSec))
                continue;

            var close = TryReadDecimal(closesElem[i]);
            if (close is not > 0m)
                continue;

            var dtUtc = DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime;
            var keyDate = isIntraday ? dtUtc.ToLocalTime() : dtUtc.Date;
            var open = opensElem.ValueKind == JsonValueKind.Array && i < opensElem.GetArrayLength()
                ? TryReadDecimal(opensElem[i]) : null;
            var high = highsElem.ValueKind == JsonValueKind.Array && i < highsElem.GetArrayLength()
                ? TryReadDecimal(highsElem[i]) : null;
            var low = lowsElem.ValueKind == JsonValueKind.Array && i < lowsElem.GetArrayLength()
                ? TryReadDecimal(lowsElem[i]) : null;
            var volume = volumesElem.ValueKind == JsonValueKind.Array && i < volumesElem.GetArrayLength()
                ? TryReadNonNegativeDecimal(volumesElem[i]) : null;

            byDate[keyDate] = new MarketPricePoint(keyDate, close.Value, open, high, low, volume);
        }

        return byDate.Values.ToList();
    }

    private static decimal? TryReadNonNegativeDecimal(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
            return null;

        if (element.TryGetDouble(out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl) && dbl >= 0d)
            return dbl <= (double)decimal.MaxValue ? decimal.Round((decimal)dbl, 2) : null;

        return null;
    }

    private static string ResolveRange(int historyDays) => historyDays switch
    {
        <= 5 => "5d",
        <= 30 => "1mo",
        <= 90 => "3mo",
        _ => "1y"
    };

    private static string? TryGetNonEmptyString(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString())
            ? el.GetString()!.Trim()
            : null;

    private static decimal? TryGetPositiveDecimal(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) ? TryReadDecimal(el) is > 0m and var v ? v : null : null;

    private static decimal? TryReadDecimal(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
            return null;

        if (element.TryGetDouble(out var dbl))
        {
            if (double.IsNaN(dbl) || double.IsInfinity(dbl) || dbl <= 0d)
                return null;
            if (dbl <= (double)decimal.MaxValue)
                return (decimal)dbl;
        }
        return null;
    }

    private static string NormalizeCurrency(string? code)
    {
        var c = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (c == "TRY" || c == "TRL") return "TRY";
        return c.Length == 3 && c.All(char.IsAsciiLetter) ? c : "USD";
    }
}
