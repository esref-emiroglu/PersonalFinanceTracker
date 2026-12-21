namespace PersonalFinanceTracker.Core;

internal sealed record ExchangeRateQuote(
    string BaseCurrency,
    string TargetCurrency,
    decimal Rate,
    string Source,
    DateTime UpdatedAtUtc);

internal sealed record MarketPriceQuote(
    string Symbol,
    string CurrencyCode,
    decimal Price,
    string Source,
    DateTime UpdatedAtUtc,
    decimal? PreviousClose = null,
    decimal? DailyChangePercent = null,
    string DelayBadge = "Canlı",
    string? ResolvedName = null);

internal sealed record MarketPricePoint(
    DateTime Date,
    decimal ClosePrice,
    decimal? OpenPrice = null,
    decimal? HighPrice = null,
    decimal? LowPrice = null,
    decimal? Volume = null)
{
    public decimal EffectiveOpen => OpenPrice is > 0m ? OpenPrice.Value : ClosePrice;
    public decimal EffectiveHigh => HighPrice is > 0m ? Math.Max(HighPrice.Value, Math.Max(EffectiveOpen, ClosePrice)) : Math.Max(EffectiveOpen, ClosePrice);
    public decimal EffectiveLow => LowPrice is > 0m ? Math.Min(LowPrice.Value, Math.Min(EffectiveOpen, ClosePrice)) : Math.Min(EffectiveOpen, ClosePrice);
}

internal sealed record MarketAssetSnapshot(
    MarketPriceQuote Quote,
    IReadOnlyList<MarketPricePoint> History,
    bool HasOhlc = true,
    bool IsIntraday = false);

internal sealed record WatchlistItem(
    int Id,
    int WorkspaceId,
    string Symbol,
    string Name,
    InvestmentAssetType AssetType,
    string CurrencyCode,
    DateTime CreatedAtUtc);

internal sealed record WatchlistItemInput(
    string Symbol,
    string Name,
    InvestmentAssetType AssetType,
    string CurrencyCode);

internal sealed record MarketQuoteMetadata(
    string Symbol,
    InvestmentAssetType AssetType,
    string CurrencyCode,
    decimal Price,
    decimal? PreviousClose,
    decimal? DailyChangePercent,
    string SourceName,
    string DelayBadge,
    DateTime LastUpdatedUtc,
    string? ResolvedName = null);

internal sealed record MarketRefreshResult(
    int UpdatedHoldingsCount,
    int SkippedHoldingsCount,
    int UpdatedRatesCount,
    IReadOnlyList<string> Warnings,
    DateTime RefreshedAtUtc,
    bool UsedOfflineFallback,
    IReadOnlyList<string>? FailedSymbols = null);

internal sealed record ConsolidatedNetWorthSummary(
    string BaseCurrency,
    decimal ConsolidatedAmount,
    int ConvertedCurrencyCount,
    IReadOnlyList<string> MissingRateCurrencies,
    DateTime? OldestRateTimestampUtc);

internal sealed record PortfolioBaseValuation(
    string BaseCurrency,
    decimal TotalMarketValue,
    decimal TotalCost,
    decimal UnrealizedProfitLoss,
    decimal RealizedProfitLoss,
    decimal TotalDividends,
    decimal TotalNetReturn,
    decimal UnrealizedReturnPercent,
    decimal TotalReturnPercent,
    int HoldingCount,
    int ConvertedCurrencyCount,
    IReadOnlyList<string> MissingRateCurrencies,
    DateTime? OldestRateTimestampUtc);

internal sealed record MarketSearchResult(
    string Symbol,
    string DisplayName,
    InvestmentAssetType AssetType,
    string CurrencyCode,
    string MarketGroup,
    string SourceBadge,
    decimal? LivePrice = null,
    decimal? DailyChangePercent = null,
    decimal? Volume24h = null,
    bool IsIndex = false)
{
    public string DisplayLabel => $"{Symbol} — {DisplayName}";
}

internal sealed record MarketPulseItem(
    string Symbol,
    string ShortLabel,
    string DisplayName,
    InvestmentAssetType AssetType,
    string CurrencyCode,
    decimal? Price,
    decimal? DailyChangePercent,
    bool IsIndex = false);

internal sealed record CryptoMoverItem(
    string Symbol,
    string DisplayName,
    decimal PriceUsd,
    decimal ChangePercent24h,
    decimal QuoteVolume24hUsd);

internal sealed record CryptoTopMoversSnapshot(
    IReadOnlyList<CryptoMoverItem> Gainers,
    IReadOnlyList<CryptoMoverItem> Losers,
    IReadOnlyList<CryptoMoverItem> VolumeLeaders,
    DateTime UpdatedAtUtc,
    bool FromCache);

internal sealed record AssetRichMetadata(
    string Symbol,
    string CurrencyCode,
    decimal? CurrentPrice,
    decimal? PreviousClose,
    decimal? DayHigh,
    decimal? DayLow,
    decimal? FiftyTwoWeekHigh,
    decimal? FiftyTwoWeekLow,
    decimal? Volume,
    decimal? MarketCap,
    string SourceName)
{
    public double? FiftyTwoWeekPositionPercent
    {
        get
        {
            if (FiftyTwoWeekHigh is not { } hi || FiftyTwoWeekLow is not { } lo || CurrentPrice is not { } cur)
                return null;
            if (hi <= lo || cur <= 0m)
                return null;
            return Math.Clamp((double)((cur - lo) / (hi - lo)) * 100d, 0d, 100d);
        }
    }
}

internal static class CurrencyConversionService
{
    internal static bool TryConvert(
        decimal amount,
        string fromCurrency,
        string toCurrency,
        IReadOnlyList<ExchangeRateQuote> rates,
        out decimal converted,
        out DateTime? rateTimestampUtc)
    {
        ArgumentNullException.ThrowIfNull(rates);
        var from = NormalizeCode(fromCurrency);
        var to = NormalizeCode(toCurrency);

        if (from.Length != 3 || to.Length != 3)
        {
            converted = 0m;
            rateTimestampUtc = null;
            return false;
        }

        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            converted = amount;
            rateTimestampUtc = null;
            return true;
        }

        if (TryFindRate(from, to, rates, out var directMul, out var directDiv, out var directTimestamp))
        {
            converted = amount * directMul / directDiv;
            rateTimestampUtc = directTimestamp;
            return true;
        }

        foreach (var pivot in new[] { "TRY", "USD" })
        {
            if (string.Equals(from, pivot, StringComparison.OrdinalIgnoreCase)
                || string.Equals(to, pivot, StringComparison.OrdinalIgnoreCase))
                continue;

            if (TryFindRate(from, pivot, rates, out var m1, out var d1, out var firstTimestamp)
                && TryFindRate(pivot, to, rates, out var m2, out var d2, out var secondTimestamp))
            {
                converted = (amount * m1 / d1) * m2 / d2;
                rateTimestampUtc = firstTimestamp <= secondTimestamp ? firstTimestamp : secondTimestamp;
                return true;
            }
        }

        converted = 0m;
        rateTimestampUtc = null;
        return false;
    }

    internal static ConsolidatedNetWorthSummary Consolidate(
        IReadOnlyDictionary<string, decimal> amountsByCurrency,
        IReadOnlyList<ExchangeRateQuote> rates,
        string baseCurrency = "TRY")
    {
        ArgumentNullException.ThrowIfNull(amountsByCurrency);
        ArgumentNullException.ThrowIfNull(rates);

        var target = NormalizeCode(baseCurrency);
        if (target.Length != 3) target = "TRY";

        var ordered = amountsByCurrency
            .OrderByDescending(kvp => kvp.Key.Trim().Equals(target, StringComparison.OrdinalIgnoreCase))
            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var total = 0m;
        var convertedCount = 0;
        var missing = new List<string>();
        DateTime? oldestTimestamp = null;

        foreach (var (rawCurrency, amount) in ordered)
        {
            var code = NormalizeCode(rawCurrency);
            if (TryConvert(amount, code, target, rates, out var converted, out var timestamp))
            {
                total += converted;
                convertedCount++;
                if (timestamp.HasValue && (oldestTimestamp is null || timestamp.Value < oldestTimestamp.Value))
                    oldestTimestamp = timestamp.Value;
            }
            else if (code.Length == 3)
            {
                missing.Add(code);
            }
        }

        return new ConsolidatedNetWorthSummary(target, total, convertedCount, missing, oldestTimestamp);
    }

    private static bool TryFindRate(
        string from,
        string to,
        IReadOnlyList<ExchangeRateQuote> rates,
        out decimal multiplier,
        out decimal divisor,
        out DateTime timestampUtc)
    {
        foreach (var quote in rates)
        {
            if (quote.Rate <= 0m) continue;
            if (string.Equals(quote.BaseCurrency, from, StringComparison.OrdinalIgnoreCase)
                && string.Equals(quote.TargetCurrency, to, StringComparison.OrdinalIgnoreCase))
            {
                multiplier = quote.Rate;
                divisor = 1m;
                timestampUtc = quote.UpdatedAtUtc;
                return true;
            }
        }

        foreach (var quote in rates)
        {
            if (quote.Rate <= 0m) continue;
            if (string.Equals(quote.BaseCurrency, to, StringComparison.OrdinalIgnoreCase)
                && string.Equals(quote.TargetCurrency, from, StringComparison.OrdinalIgnoreCase))
            {
                multiplier = 1m;
                divisor = quote.Rate;
                timestampUtc = quote.UpdatedAtUtc;
                return true;
            }
        }

        multiplier = 0m;
        divisor = 1m;
        timestampUtc = default;
        return false;
    }

    private static string NormalizeCode(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();
}
