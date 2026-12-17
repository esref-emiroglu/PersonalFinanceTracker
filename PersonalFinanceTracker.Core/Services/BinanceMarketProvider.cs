using System.Globalization;
using System.Text.Json;

namespace PersonalFinanceTracker.Core;

internal sealed class BinanceMarketProvider
{
    private readonly MarketHttpExecutor _http;
    private readonly Func<DateTime> _utcNow;

    internal BinanceMarketProvider(MarketHttpExecutor http, Func<DateTime>? utcNow = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    internal static string NormalizeBaseTicker(string? rawSymbol)
    {
        var sym = (rawSymbol ?? string.Empty).Trim().ToUpperInvariant();
        if (sym.EndsWith("-USD", StringComparison.Ordinal))
            sym = sym[..^4];
        else if (sym.EndsWith("USDT", StringComparison.Ordinal) && sym.Length > 4)
            sym = sym[..^4];
        else if (sym.EndsWith("TRY", StringComparison.Ordinal) && sym.Length > 3)
            sym = sym[..^3];
        else if (sym.EndsWith("-TRY", StringComparison.Ordinal))
            sym = sym[..^4];
        return sym;
    }

    internal Task<MarketAssetSnapshot?> FetchCryptoSnapshotAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
        => FetchCryptoCoreAsync(symbol, currencyCode, knownRates, historyDays, isIntraday: false, cancellationToken);

    internal Task<MarketAssetSnapshot?> FetchIntradayCryptoSnapshotAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
        => FetchCryptoCoreAsync(symbol, currencyCode, knownRates, historyDays: 1, isIntraday: true, cancellationToken);

    private async Task<MarketAssetSnapshot?> FetchCryptoCoreAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays,
        bool isIntraday,
        CancellationToken cancellationToken)
    {
        var baseTicker = NormalizeBaseTicker(symbol);
        if (baseTicker.Length == 0)
            return null;

        var targetCurrency = string.IsNullOrWhiteSpace(currencyCode)
            ? "USD"
            : currencyCode.Trim().ToUpperInvariant();

        var candidates = BuildCandidatePairs(baseTicker, targetCurrency, knownRates);
        var interval = isIntraday ? "15m" : "1d";
        var limit = isIntraday ? 96 : Math.Clamp(historyDays, 7, 365);

        foreach (var (binancePair, fxMultiplier) in candidates)
        {
            var tickerUrl = $"https://api.binance.com/api/v3/ticker/24hr?symbol={Uri.EscapeDataString(binancePair)}";
            var tickerJson = await _http.TryGetStringAsync(tickerUrl, null, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(tickerJson))
                continue;

            var klinesUrl = $"https://api.binance.com/api/v3/klines?symbol={Uri.EscapeDataString(binancePair)}&interval={interval}&limit={limit}";
            var klinesJson = await _http.TryGetStringAsync(klinesUrl, null, cancellationToken).ConfigureAwait(false);

            var parsed = ParseBinanceResponse(
                symbol.Trim().ToUpperInvariant(),
                targetCurrency,
                tickerJson,
                klinesJson,
                fxMultiplier,
                _utcNow(),
                isIntraday);
            if (parsed is not null && parsed.Quote.Price > 0m)
                return parsed;
        }

        return null;
    }

    internal static MarketAssetSnapshot? ParseBinanceResponse(
        string logicalSymbol,
        string targetCurrency,
        string tickerJson,
        string? klinesJson,
        decimal fxMultiplier,
        DateTime timestampUtc,
        bool isIntraday = false)
    {
        if (string.IsNullOrWhiteSpace(tickerJson) || fxMultiplier <= 0m)
            return null;

        try
        {
            using var tickerDoc = JsonDocument.Parse(tickerJson);
            var root = tickerDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var lastRaw = TryReadBinanceDecimal(root, "lastPrice");
            if (lastRaw is not > 0m)
                return null;

            var prevRaw = TryReadBinanceDecimal(root, "prevClosePrice");
            var pctRaw = TryReadBinanceDecimalOrSigned(root, "priceChangePercent");

            var price = RoundPrice(lastRaw.Value * fxMultiplier);
            decimal? prevClose = prevRaw is > 0m ? RoundPrice(prevRaw.Value * fxMultiplier) : null;
            decimal? dailyPct = pctRaw.HasValue
                ? decimal.Round(pctRaw.Value, 2)
                : prevClose is > 0m
                    ? decimal.Round(((price - prevClose.Value) / prevClose.Value) * 100m, 2)
                    : null;

            var history = !string.IsNullOrWhiteSpace(klinesJson)
                ? ParseKlines(klinesJson, fxMultiplier, isIntraday)
                : [];

            var quote = new MarketPriceQuote(
                logicalSymbol,
                targetCurrency,
                price,
                "Binance",
                timestampUtc,
                prevClose,
                dailyPct,
                "Canlı");

            return new MarketAssetSnapshot(quote, history, HasOhlc: true, IsIntraday: isIntraday);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<MarketPricePoint> ParseKlines(string klinesJson, decimal fxMultiplier, bool isIntraday)
    {
        using var doc = JsonDocument.Parse(klinesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        var byDate = new SortedDictionary<DateTime, MarketPricePoint>();
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 5)
                continue;

            if (entry[0].ValueKind != JsonValueKind.Number || !entry[0].TryGetInt64(out var openMs))
                continue;

            var open = TryReadElementDecimal(entry[1]);
            var high = TryReadElementDecimal(entry[2]);
            var low = TryReadElementDecimal(entry[3]);
            var close = TryReadElementDecimal(entry[4]);
            var volume = entry.GetArrayLength() > 5 ? TryReadNonNegativeElementDecimal(entry[5]) : null;
            if (close is not > 0m)
                continue;

            var dtUtc = DateTimeOffset.FromUnixTimeMilliseconds(openMs).UtcDateTime;
            var keyDate = isIntraday ? dtUtc.ToLocalTime() : dtUtc.Date;
            byDate[keyDate] = new MarketPricePoint(
                keyDate,
                RoundPrice(close.Value * fxMultiplier),
                open is > 0m ? RoundPrice(open.Value * fxMultiplier) : null,
                high is > 0m ? RoundPrice(high.Value * fxMultiplier) : null,
                low is > 0m ? RoundPrice(low.Value * fxMultiplier) : null,
                volume.HasValue ? decimal.Round(volume.Value, 2) : null);
        }

        return byDate.Values.ToList();
    }

    private static decimal? TryReadNonNegativeElementDecimal(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl) && dbl >= 0d)
            return dbl <= (double)decimal.MaxValue ? (decimal)dbl : null;

        if (el.ValueKind == JsonValueKind.String
            && decimal.TryParse(el.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= 0m)
            return parsed;

        return null;
    }

    private static List<(string Pair, decimal FxMultiplier)> BuildCandidatePairs(
        string baseTicker,
        string targetCurrency,
        IReadOnlyList<ExchangeRateQuote> knownRates)
    {
        var result = new List<(string Pair, decimal FxMultiplier)>(2);
        if (string.Equals(targetCurrency, "USD", StringComparison.OrdinalIgnoreCase))
        {
            result.Add(($"{baseTicker}USDT", 1m));
            return result;
        }

        if (string.Equals(targetCurrency, "TRY", StringComparison.OrdinalIgnoreCase))
        {
            result.Add(($"{baseTicker}TRY", 1m));
            if (CurrencyConversionService.TryConvert(1m, "USD", "TRY", knownRates, out var usdTry, out _) && usdTry > 0m)
                result.Add(($"{baseTicker}USDT", usdTry));
            return result;
        }

        result.Add(($"{baseTicker}{targetCurrency}", 1m));
        if (CurrencyConversionService.TryConvert(1m, "USD", targetCurrency, knownRates, out var usdToCur, out _) && usdToCur > 0m)
            result.Add(($"{baseTicker}USDT", usdToCur));
        return result;
    }

    private static decimal RoundPrice(decimal value) => value switch
    {
        >= 100m => decimal.Round(value, 2),
        >= 1m => decimal.Round(value, 4),
        _ => decimal.Round(value, 6)
    };

    private static decimal? TryReadBinanceDecimal(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) ? TryReadElementDecimal(el) : null;

    private static decimal? TryReadBinanceDecimalOrSigned(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el))
            return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var num))
            return num;
        if (el.ValueKind == JsonValueKind.String
            && decimal.TryParse(el.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    private static decimal? TryReadElementDecimal(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl) && dbl > 0d)
            return dbl <= (double)decimal.MaxValue ? (decimal)dbl : null;

        if (el.ValueKind == JsonValueKind.String
            && decimal.TryParse(el.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0m)
            return parsed;

        return null;
    }
}
