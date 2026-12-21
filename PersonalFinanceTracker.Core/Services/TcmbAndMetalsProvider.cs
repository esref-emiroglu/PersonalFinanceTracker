using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Xml;

namespace PersonalFinanceTracker.Core;

internal sealed class TcmbAndMetalsProvider
{
    internal const decimal GramsPerTroyOunce = 31.1034768m;

    private static readonly HashSet<string> GoldSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "GAU", "GAUTRY", "XAU_TRY", "XAUTRY", "ALTIN", "GRAM", "XAU",
        "CEYREK_ALTIN", "YARIM_ALTIN", "TAM_ALTIN", "CUMHURIYET_ALTINI"
    };

    private static readonly Dictionary<string, (decimal GramMultiplier, string Label)> TurkishGoldCoins = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CEYREK_ALTIN"] = (1.6065m, "Çeyrek Altın"),
        ["YARIM_ALTIN"] = (3.2130m, "Yarım Altın"),
        ["TAM_ALTIN"] = (6.4260m, "Tam Altın"),
        ["CUMHURIYET_ALTINI"] = (6.6140m, "Cumhuriyet Altını")
    };

    private static readonly Dictionary<string, string> DirectUsdCommodities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GC=F"] = "Ons Altın (USD)",
        ["SI=F"] = "Ons Gümüş (USD)",
        ["PL=F"] = "Platin (USD)",
        ["PA=F"] = "Paladyum (USD)",
        ["BZ=F"] = "Brent Petrol (USD)",
        ["CL=F"] = "WTI Petrol (USD)",
        ["NG=F"] = "Doğalgaz (USD)",
        ["HG=F"] = "Bakır (USD)"
    };

    private static readonly HashSet<string> SilverSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "XAG_TRY", "XAGTRY", "GUMUS", "GÜMÜŞ", "GAG", "XAG"
    };

    private readonly MarketHttpExecutor _http;
    private readonly YahooFinanceMarketProvider _yahoo;
    private readonly Func<DateTime> _utcNow;

    internal TcmbAndMetalsProvider(
        MarketHttpExecutor http,
        YahooFinanceMarketProvider yahoo,
        Func<DateTime>? utcNow = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _yahoo = yahoo ?? throw new ArgumentNullException(nameof(yahoo));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    internal async Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
        IReadOnlyCollection<string> currencies,
        string targetCurrency = "TRY",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currencies);
        var target = (targetCurrency ?? "TRY").Trim().ToUpperInvariant();
        if (target.Length != 3 || !target.All(char.IsAsciiLetter))
            throw new ArgumentException("Hedef para birimi 3 harfli kod olmalıdır.", nameof(targetCurrency));

        var requested = currencies
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToUpperInvariant())
            .Where(c => c.Length == 3 && c.All(char.IsAsciiLetter) && !string.Equals(c, target, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (requested.Count == 0)
            return [];

        var now = _utcNow();
        var collected = new Dictionary<string, ExchangeRateQuote>(StringComparer.OrdinalIgnoreCase);

        if (string.Equals(target, "TRY", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var xml = await _http.TryGetStringAsync("https://www.tcmb.gov.tr/kurlar/today.xml", null, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(xml))
                {
                    foreach (var q in LiveMarketDataProvider.ParseTcmbXml(xml, requested, now))
                        collected[q.BaseCurrency] = q;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (XmlException)
            {
                // Continue to Yahoo FX / Frankfurter fallbacks
            }
        }

        // Fill any missing rates from Yahoo FX
        var remaining = requested.Where(c => !collected.ContainsKey(c)).ToList();
        foreach (var cur in remaining)
        {
            var yahooFx = await _yahoo.FetchRawChartSnapshotAsync(
                $"{cur}{target}=X",
                $"{cur}{target}",
                historyDays: 5,
                cancellationToken,
                sourceName: "Yahoo FX",
                delayBadge: "15 dk gecikmeli").ConfigureAwait(false);

            if (yahooFx is { Quote.Price: > 0m })
            {
                collected[cur] = new ExchangeRateQuote(cur, target, yahooFx.Quote.Price, "Yahoo FX", now);
            }
        }

        // Fill any still-missing rates from Frankfurter
        remaining = requested.Where(c => !collected.ContainsKey(c)).ToList();
        if (remaining.Count > 0)
        {
            try
            {
                var frankfurterJson = await _http.GetStringOrThrowAsync(
                    $"https://api.frankfurter.app/latest?from={Uri.EscapeDataString(target)}",
                    cancellationToken).ConfigureAwait(false);
                foreach (var q in LiveMarketDataProvider.ParseFrankfurterJson(frankfurterJson, remaining, target, now))
                    collected[q.BaseCurrency] = q;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
            {
                if (collected.Count == 0)
                    throw;
            }
        }

        return requested
            .Where(collected.ContainsKey)
            .Select(c => collected[c])
            .ToList();
    }

    internal Task<MarketAssetSnapshot?> FetchCurrencySnapshotAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
        => FetchCurrencyCoreAsync(symbol, currencyCode, knownRates, historyDays, isIntraday: false, cancellationToken);

    internal Task<MarketAssetSnapshot?> FetchIntradayCurrencySnapshotAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
        => FetchCurrencyCoreAsync(symbol, currencyCode, knownRates, historyDays: 1, isIntraday: true, cancellationToken);

    private async Task<MarketAssetSnapshot?> FetchCurrencyCoreAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays,
        bool isIntraday,
        CancellationToken cancellationToken)
    {
        var sym = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        var cur = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();

        // Special support for DXY (US Dollar Index) & FX cross pairs (e.g., EUR/USD, GBP/USD)
        if (sym is "DXY" or "DX-Y.NYB")
        {
            var dxySnap = isIntraday
                ? await _yahoo.FetchIntradayRawChartAsync("DX-Y.NYB", "DXY", cancellationToken).ConfigureAwait(false)
                : await _yahoo.FetchRawChartSnapshotAsync("DX-Y.NYB", "DXY", historyDays, cancellationToken).ConfigureAwait(false);
            return dxySnap is { Quote.Price: > 0m }
                ? dxySnap with { Quote = dxySnap.Quote with { CurrencyCode = "USD", ResolvedName = "ABD Dolar Endeksi (DXY)" } }
                : null;
        }

        if (sym.Contains('/', StringComparison.Ordinal) || (sym.Length == 6 && sym.All(char.IsAsciiLetter)))
        {
            var parts = sym.Contains('/', StringComparison.Ordinal)
                ? sym.Split('/', 2, StringSplitOptions.TrimEntries)
                : [sym[..3], sym[3..]];
            if (parts.Length == 2 && parts[0].Length == 3 && parts[1].Length == 3)
            {
                var baseFx = parts[0].ToUpperInvariant();
                var quoteFx = parts[1].ToUpperInvariant();
                var logical = $"{baseFx}/{quoteFx}";
                var pairSnap = isIntraday
                    ? await _yahoo.FetchIntradayRawChartAsync($"{baseFx}{quoteFx}=X", logical, cancellationToken).ConfigureAwait(false)
                    : await _yahoo.FetchRawChartSnapshotAsync($"{baseFx}{quoteFx}=X", logical, historyDays, cancellationToken).ConfigureAwait(false);
                if (pairSnap is { Quote.Price: > 0m })
                {
                    return pairSnap with { Quote = pairSnap.Quote with { CurrencyCode = quoteFx, ResolvedName = $"{baseFx} / {quoteFx}" } };
                }

                // Fallback to Frankfurter ECB cross-rate
                try
                {
                    var fxRates = await FetchExchangeRatesAsync([baseFx], quoteFx, cancellationToken).ConfigureAwait(false);
                    var hit = fxRates.FirstOrDefault();
                    if (hit is { Rate: > 0m })
                    {
                        var pairQuote = new MarketPriceQuote(logical, quoteFx, decimal.Round(hit.Rate, 4), hit.Source, _utcNow(), null, null, "Günlük", $"{baseFx} / {quoteFx}");
                        return new MarketAssetSnapshot(pairQuote, [], HasOhlc: false, IsIntraday: false);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    return null;
                }
            }
        }

        if (sym.Length != 3 || !sym.All(char.IsAsciiLetter))
            return null;

        var now = _utcNow();
        ExchangeRateQuote? directQuote = knownRates.FirstOrDefault(r =>
            string.Equals(r.BaseCurrency, sym, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.TargetCurrency, cur, StringComparison.OrdinalIgnoreCase)
            && r.Rate > 0m);

        var hasSpot = CurrencyConversionService.TryConvert(1m, sym, cur, knownRates, out var spotRate, out var spotTs) && spotRate > 0m;
        if (!hasSpot)
        {
            try
            {
                var fetched = await FetchExchangeRatesAsync([sym], cur, cancellationToken).ConfigureAwait(false);
                directQuote = fetched.FirstOrDefault();
                if (directQuote is { Rate: > 0m })
                {
                    spotRate = directQuote.Rate;
                    spotTs = directQuote.UpdatedAtUtc;
                    hasSpot = true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or XmlException)
            {
                // Try Yahoo chart below
            }
        }

        var yahooFx = isIntraday
            ? await _yahoo.FetchIntradayRawChartAsync(
                $"{sym}{cur}=X",
                sym,
                cancellationToken,
                sourceName: directQuote?.Source ?? "TCMB+Yahoo",
                delayBadge: "Canlı").ConfigureAwait(false)
            : await _yahoo.FetchRawChartSnapshotAsync(
                $"{sym}{cur}=X",
                sym,
                historyDays,
                cancellationToken,
                sourceName: directQuote?.Source ?? "TCMB+Yahoo",
                delayBadge: "Canlı").ConfigureAwait(false);

        if (hasSpot)
        {
            var history = yahooFx?.History ?? [];
            var previousClose = yahooFx?.Quote.PreviousClose;
            if (!previousClose.HasValue && history.Count >= 2 && !isIntraday)
                previousClose = history[^2].ClosePrice;

            decimal? dailyPct = previousClose is > 0m
                ? decimal.Round(((spotRate - previousClose.Value) / previousClose.Value) * 100m, 2)
                : yahooFx?.Quote.DailyChangePercent;

            var quote = new MarketPriceQuote(
                sym,
                cur,
                decimal.Round(spotRate, 4),
                directQuote?.Source ?? "TCMB",
                spotTs ?? now,
                previousClose.HasValue ? decimal.Round(previousClose.Value, 4) : null,
                dailyPct,
                directQuote?.Source?.Contains("Yahoo", StringComparison.OrdinalIgnoreCase) == true ? "15 dk gecikmeli" : "Canlı",
                $"{sym}/{cur}");

            return new MarketAssetSnapshot(quote, history, HasOhlc: yahooFx is { HasOhlc: true } && history.Count >= 2, IsIntraday: isIntraday);
        }

        return yahooFx is { Quote.Price: > 0m }
            ? yahooFx with { Quote = yahooFx.Quote with { Symbol = sym, CurrencyCode = cur } }
            : null;
    }

    internal Task<MarketAssetSnapshot?> FetchMetalSnapshotAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
        => FetchMetalCoreAsync(symbol, currencyCode, knownRates, historyDays, isIntraday: false, cancellationToken);

    internal Task<MarketAssetSnapshot?> FetchIntradayMetalSnapshotAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
        => FetchMetalCoreAsync(symbol, currencyCode, knownRates, historyDays: 1, isIntraday: true, cancellationToken);

    private async Task<MarketAssetSnapshot?> FetchMetalCoreAsync(
        string symbol,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays,
        bool isIntraday,
        CancellationToken cancellationToken)
    {
        var sym = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        var cur = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();

        if (DirectUsdCommodities.TryGetValue(sym, out var commodityLabel))
        {
            var directOz = isIntraday
                ? await _yahoo.FetchIntradayRawChartAsync(sym, sym, cancellationToken).ConfigureAwait(false)
                : await _yahoo.FetchRawChartSnapshotAsync(sym, sym, historyDays, cancellationToken).ConfigureAwait(false);
            if (directOz is null || directOz.Quote.Price <= 0m)
                return null;

            return directOz with
            {
                Quote = directOz.Quote with
                {
                    CurrencyCode = "USD",
                    ResolvedName = commodityLabel
                }
            };
        }

        string yahooMetalTicker;
        string displayName;
        var gramMultiplier = 1m;
        if (TurkishGoldCoins.TryGetValue(sym, out var coin))
        {
            yahooMetalTicker = "GC=F";
            gramMultiplier = coin.GramMultiplier;
            displayName = coin.Label;
        }
        else if (GoldSymbols.Contains(sym))
        {
            yahooMetalTicker = "GC=F";
            displayName = cur == "TRY" ? "Gram Altın" : $"Altın ({cur}/gr)";
        }
        else if (SilverSymbols.Contains(sym))
        {
            yahooMetalTicker = "SI=F";
            displayName = cur == "TRY" ? "Gram Gümüş" : $"Gümüş ({cur}/gr)";
        }
        else
        {
            return null;
        }

        var ozSnapshot = isIntraday
            ? await _yahoo.FetchIntradayRawChartAsync(
                yahooMetalTicker,
                sym,
                cancellationToken).ConfigureAwait(false)
            : await _yahoo.FetchRawChartSnapshotAsync(
                yahooMetalTicker,
                sym,
                historyDays,
                cancellationToken).ConfigureAwait(false);

        if (ozSnapshot is null || ozSnapshot.Quote.Price <= 0m)
            return null;

        // Resolve USD -> target rate (spot) + source flag
        var hasUsdSpot = CurrencyConversionService.TryConvert(1m, "USD", cur, knownRates, out var usdToCur, out _);
        var fxSource = knownRates.FirstOrDefault(r =>
            string.Equals(r.BaseCurrency, "USD", StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.TargetCurrency, cur, StringComparison.OrdinalIgnoreCase)
            && r.Rate > 0m)?.Source;

        if (!hasUsdSpot || usdToCur <= 0m)
        {
            try
            {
                var fetchedRates = await FetchExchangeRatesAsync(["USD"], cur, cancellationToken).ConfigureAwait(false);
                if (CurrencyConversionService.TryConvert(1m, "USD", cur, fetchedRates, out var liveUsd, out _) && liveUsd > 0m)
                {
                    usdToCur = liveUsd;
                    fxSource = fetchedRates.FirstOrDefault()?.Source;
                    hasUsdSpot = true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or XmlException)
            {
                // Cannot convert USD/oz without USD rate
            }
        }

        if (!hasUsdSpot || usdToCur <= 0m)
            return null;

        // Optional historical FX series so historical Gram Gold tracks both Ounce and USD/TRY movement
        Dictionary<DateTime, decimal>? historicalFxByDate = null;
        if (!string.Equals(cur, "USD", StringComparison.OrdinalIgnoreCase))
        {
            var fxSnap = isIntraday
                ? await _yahoo.FetchIntradayRawChartAsync($"USD{cur}=X", $"USD{cur}", cancellationToken).ConfigureAwait(false)
                : await _yahoo.FetchRawChartSnapshotAsync($"USD{cur}=X", $"USD{cur}", historyDays, cancellationToken).ConfigureAwait(false);
            if (fxSnap is { History.Count: > 0 })
                historicalFxByDate = fxSnap.History.ToDictionary(p => isIntraday ? p.Date : p.Date.Date, p => p.ClosePrice);
        }

        var convertedHistory = new List<MarketPricePoint>(ozSnapshot.History.Count);
        decimal lastKnownFx = usdToCur;
        foreach (var point in ozSnapshot.History)
        {
            var pointFx = ResolveFxForDate(historicalFxByDate, isIntraday ? point.Date : point.Date.Date, lastKnownFx, usdToCur);
            lastKnownFx = pointFx;
            var gramClose = RoundMetalPrice(((point.ClosePrice * pointFx) / GramsPerTroyOunce) * gramMultiplier);
            if (gramClose > 0m)
            {
                convertedHistory.Add(new MarketPricePoint(
                    isIntraday ? point.Date : point.Date.Date,
                    gramClose,
                    point.OpenPrice.HasValue ? RoundMetalPrice(((point.OpenPrice.Value * pointFx) / GramsPerTroyOunce) * gramMultiplier) : null,
                    point.HighPrice.HasValue ? RoundMetalPrice(((point.HighPrice.Value * pointFx) / GramsPerTroyOunce) * gramMultiplier) : null,
                    point.LowPrice.HasValue ? RoundMetalPrice(((point.LowPrice.Value * pointFx) / GramsPerTroyOunce) * gramMultiplier) : null,
                    point.Volume));
            }
        }

        var spotGramPrice = RoundMetalPrice(((ozSnapshot.Quote.Price * usdToCur) / GramsPerTroyOunce) * gramMultiplier);
        decimal? previousClose = null;
        if (ozSnapshot.Quote.PreviousClose is > 0m)
        {
            var prevFx = historicalFxByDate is not null && convertedHistory.Count >= 2
                ? ResolveFxForDate(historicalFxByDate, isIntraday ? convertedHistory[^2].Date : convertedHistory[^2].Date.Date, usdToCur, usdToCur)
                : usdToCur;
            previousClose = RoundMetalPrice(((ozSnapshot.Quote.PreviousClose.Value * prevFx) / GramsPerTroyOunce) * gramMultiplier);
        }
        else if (convertedHistory.Count >= 2 && !isIntraday)
        {
            previousClose = convertedHistory[^2].ClosePrice;
        }

        decimal? dailyPct = previousClose is > 0m
            ? decimal.Round(((spotGramPrice - previousClose.Value) / previousClose.Value) * 100m, 2)
            : null;

        var sourceName = string.Equals(fxSource, "TCMB", StringComparison.OrdinalIgnoreCase)
            ? "TCMB+Yahoo"
            : "Yahoo";

        var quote = new MarketPriceQuote(
            sym,
            cur,
            spotGramPrice,
            sourceName,
            _utcNow(),
            previousClose,
            dailyPct,
            "15 dk gecikmeli",
            displayName);

        return new MarketAssetSnapshot(quote, convertedHistory, HasOhlc: true, IsIntraday: isIntraday);
    }

    private static decimal ResolveFxForDate(
        Dictionary<DateTime, decimal>? historicalFx,
        DateTime date,
        decimal fallbackPrevious,
        decimal fallbackSpot)
    {
        if (historicalFx is null || historicalFx.Count == 0)
            return fallbackSpot;

        if (historicalFx.TryGetValue(date, out var exact) && exact > 0m)
            return exact;

        for (var offset = 1; offset <= 4; offset++)
        {
            if (historicalFx.TryGetValue(date.AddDays(-offset), out var nearby) && nearby > 0m)
                return nearby;
        }

        return fallbackPrevious > 0m ? fallbackPrevious : fallbackSpot;
    }

    private static decimal RoundMetalPrice(decimal value) =>
        value < 10m ? decimal.Round(value, 4) : decimal.Round(value, 2);
}
