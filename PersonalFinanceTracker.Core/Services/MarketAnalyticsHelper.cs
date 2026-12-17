using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal sealed record SuggestedAssetTypeHint(
    InvestmentAssetType SuggestedType,
    string PreferredCurrency,
    string ProviderLabel,
    string ActionText);

internal sealed record ChartRangeMetrics(
    decimal PeriodHigh,
    decimal PeriodLow,
    decimal PeriodChangePercent,
    decimal FirstClose,
    decimal LastClose);

internal static class MarketAnalyticsHelper
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly HashSet<string> KnownCryptoSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "BTC", "ETH", "SOL", "XRP", "AVAX", "BNB", "DOGE", "ADA", "DOT", "LINK",
        "LTC", "MATIC", "POL", "ARB", "OP", "SUI", "TON", "TRX", "UNI", "ATOM",
        "NEAR", "PEPE", "SHIB", "USDT", "USDC", "XLM", "ALGO", "AAVE"
    };

    private static readonly HashSet<string> KnownMetalSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "GAU", "GAUTRY", "XAU", "XAU_TRY", "XAUTRY", "ALTIN", "GRAM",
        "XAG", "XAG_TRY", "XAGTRY", "GUMUS", "GÜMÜŞ", "GAG"
    };

    private static readonly HashSet<string> KnownCurrencySymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "USD", "EUR", "GBP", "CHF", "JPY", "CAD", "AUD"
    };

    /// <summary>
    /// Computes O(N) simple moving average across points; indices below <paramref name="period"/> - 1 yield null.
    /// </summary>
    internal static IReadOnlyList<decimal?> CalculateSimpleMovingAverage(
        IReadOnlyList<MarketPricePoint> points,
        int period)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (period <= 0) throw new ArgumentOutOfRangeException(nameof(period));

        var result = new decimal?[points.Count];
        if (points.Count == 0 || period > points.Count)
            return result;

        decimal rollingSum = 0m;
        for (var i = 0; i < points.Count; i++)
        {
            rollingSum += points[i].ClosePrice;
            if (i >= period)
                rollingSum -= points[i - period].ClosePrice;

            if (i >= period - 1)
                result[i] = decimal.Round(rollingSum / period, 6);
        }

        return result;
    }

    /// <summary>
    /// Computes exponential moving average (EMA) seeded by the initial SMA at index <paramref name="period"/> - 1.
    /// Indices below <paramref name="period"/> - 1 yield null.
    /// </summary>
    internal static IReadOnlyList<decimal?> CalculateExponentialMovingAverage(
        IReadOnlyList<MarketPricePoint> points,
        int period)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (period <= 0) throw new ArgumentOutOfRangeException(nameof(period));

        var result = new decimal?[points.Count];
        if (points.Count == 0 || period > points.Count)
            return result;

        decimal seedSum = 0m;
        for (var i = 0; i < period; i++)
            seedSum += points[i].ClosePrice;

        var ema = seedSum / period;
        result[period - 1] = decimal.Round(ema, 6);

        var k = 2m / (period + 1m);
        for (var i = period; i < points.Count; i++)
        {
            ema = (points[i].ClosePrice - ema) * k + ema;
            result[i] = decimal.Round(ema, 6);
        }

        return result;
    }

    internal static ChartRangeMetrics? CalculateRangeMetrics(IReadOnlyList<MarketPricePoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0)
            return null;

        var periodHigh = points[0].EffectiveHigh;
        var periodLow = points[0].EffectiveLow;
        for (var i = 1; i < points.Count; i++)
        {
            if (points[i].EffectiveHigh > periodHigh) periodHigh = points[i].EffectiveHigh;
            if (points[i].EffectiveLow < periodLow) periodLow = points[i].EffectiveLow;
        }

        var firstClose = points[0].ClosePrice;
        var lastClose = points[^1].ClosePrice;
        var changePct = firstClose > 0m
            ? decimal.Round(((lastClose - firstClose) / firstClose) * 100m, 2)
            : 0m;

        return new ChartRangeMetrics(periodHigh, periodLow, changePct, firstClose, lastClose);
    }

    internal static SuggestedAssetTypeHint? DetectSuggestedAssetType(
        string? rawSymbol,
        InvestmentAssetType currentSelection)
    {
        var symbol = (rawSymbol ?? string.Empty).Trim().ToUpperInvariant();
        if (symbol.Length == 0)
            return null;

        var cryptoBase = BinanceMarketProvider.NormalizeBaseTicker(symbol);
        if (KnownCryptoSymbols.Contains(cryptoBase) && currentSelection != InvestmentAssetType.Crypto)
        {
            return new SuggestedAssetTypeHint(
                InvestmentAssetType.Crypto,
                "USD",
                "Binance",
                "Kripto olarak ara (Binance)");
        }

        if (KnownMetalSymbols.Contains(symbol) && currentSelection != InvestmentAssetType.GoldCommodity)
        {
            return new SuggestedAssetTypeHint(
                InvestmentAssetType.GoldCommodity,
                "TRY",
                "TCMB+Yahoo",
                "Altın / Emtia olarak ara (TCMB+Yahoo)");
        }

        if (KnownCurrencySymbols.Contains(symbol) && currentSelection != InvestmentAssetType.Currency)
        {
            return new SuggestedAssetTypeHint(
                InvestmentAssetType.Currency,
                "TRY",
                "TCMB",
                "Döviz olarak ara (TCMB)");
        }

        return null;
    }

    internal static string FormatBenchmarkSummary(
        BenchmarkComparisonSummary? bench,
        int openHoldingCount)
    {
        if (openHoldingCount <= 0 || bench is null)
            return "Açık yatırım pozisyonu bulunmuyor.";

        return $"Portföy: %{bench.PortfolioReturnPercent.ToString("0.##", Turkish)} · Enflasyon: %{bench.AnnualInflationPercent.ToString("0.#", Turkish)} · Reel Net Getiri: %{bench.RealPortfolioReturnPercent.ToString("0.##", Turkish)}";
    }
}
