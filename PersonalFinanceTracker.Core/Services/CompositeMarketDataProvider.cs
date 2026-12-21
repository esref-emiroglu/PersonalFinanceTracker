using System.Net.Http;

namespace PersonalFinanceTracker.Core;

internal sealed class CompositeMarketDataProvider : IMarketDataProvider
{
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly YahooFinanceMarketProvider _yahoo;
    private readonly BinanceMarketProvider _binance;
    private readonly TefasMarketProvider _tefas;
    private readonly TcmbAndMetalsProvider _tcmbAndMetals;

    public CompositeMarketDataProvider()
        : this(httpClient: null) { }

    internal CompositeMarketDataProvider(
        HttpClient? httpClient,
        int maxRetries = 2,
        TimeSpan? requestTimeout = null,
        TimeSpan? retryBaseDelay = null,
        int maxConcurrency = 4,
        Func<DateTime>? utcNow = null)
    {
        var http = new MarketHttpExecutor(httpClient, maxRetries, requestTimeout, retryBaseDelay);
        _concurrencyGate = new SemaphoreSlim(Math.Clamp(maxConcurrency, 1, 16));
        _yahoo = new YahooFinanceMarketProvider(http, utcNow);
        _binance = new BinanceMarketProvider(http, utcNow);
        _tefas = new TefasMarketProvider(http, utcNow);
        _tcmbAndMetals = new TcmbAndMetalsProvider(http, _yahoo, utcNow);
    }

    public Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
        IReadOnlyCollection<string> currencies,
        string targetCurrency = "TRY",
        CancellationToken cancellationToken = default)
        => _tcmbAndMetals.FetchExchangeRatesAsync(currencies, targetCurrency, cancellationToken);

    public async Task<MarketPriceQuote?> FetchAssetPriceAsync(
        InvestmentHolding holding,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await FetchAssetSnapshotAsync(holding, knownRates, historyDays: 30, cancellationToken).ConfigureAwait(false);
        return snapshot?.Quote;
    }

    public Task<MarketAssetSnapshot?> FetchAssetSnapshotAsync(
        InvestmentHolding holding,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holding);
        ArgumentNullException.ThrowIfNull(knownRates);
        return FetchCoreAsync(holding.Symbol, holding.AssetType, holding.CurrencyCode, knownRates, historyDays, cancellationToken);
    }

    public Task<MarketAssetSnapshot?> LookupSymbolAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(knownRates);
        return FetchCoreAsync(symbol, assetType, currencyCode, knownRates, historyDays: 30, isIntraday: false, cancellationToken);
    }

    public Task<MarketAssetSnapshot?> FetchIntradaySnapshotAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(knownRates);
        return FetchCoreAsync(symbol, assetType, currencyCode, knownRates, historyDays: 1, isIntraday: true, cancellationToken);
    }

    public Task<IReadOnlyDictionary<string, MarketPriceQuote>> FetchTefasBulkQuotesAsync(
        CancellationToken cancellationToken = default)
        => _tefas.FetchAllFundQuotesBulkAsync(cancellationToken);

    private Task<MarketAssetSnapshot?> FetchCoreAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays,
        CancellationToken cancellationToken)
        => FetchCoreAsync(symbol, assetType, currencyCode, knownRates, historyDays, isIntraday: false, cancellationToken);

    private async Task<MarketAssetSnapshot?> FetchCoreAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays,
        bool isIntraday,
        CancellationToken cancellationToken)
    {
        var cleanSymbol = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        if (cleanSymbol.Length == 0)
            return null;

        var currency = string.IsNullOrWhiteSpace(currencyCode)
            ? "TRY"
            : currencyCode.Trim().ToUpperInvariant();

        await _concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            switch (assetType)
            {
                case InvestmentAssetType.Stock:
                    return isIntraday
                        ? await _yahoo.FetchIntradayEquityOrEtfAsync(cleanSymbol, InvestmentAssetType.Stock, currency, cancellationToken).ConfigureAwait(false)
                        : await _yahoo.FetchEquityOrEtfAsync(cleanSymbol, InvestmentAssetType.Stock, currency, historyDays, cancellationToken).ConfigureAwait(false);

                case InvestmentAssetType.Fund:
                {
                    if (string.Equals(currency, "TRY", StringComparison.OrdinalIgnoreCase))
                    {
                        var fundWindowDays = isIntraday ? 90 : Math.Max(historyDays, 30);
                        var tefas = await _tefas.FetchFundSnapshotAsync(cleanSymbol, fundWindowDays, cancellationToken).ConfigureAwait(false);
                        if (tefas is not null && tefas.Quote.Price > 0m)
                            return tefas;
                    }

                    return isIntraday
                        ? await _yahoo.FetchIntradayEquityOrEtfAsync(cleanSymbol, InvestmentAssetType.Fund, currency, cancellationToken).ConfigureAwait(false)
                        : await _yahoo.FetchEquityOrEtfAsync(cleanSymbol, InvestmentAssetType.Fund, currency, historyDays, cancellationToken).ConfigureAwait(false);
                }

                case InvestmentAssetType.Crypto:
                {
                    var binance = isIntraday
                        ? await _binance.FetchIntradayCryptoSnapshotAsync(cleanSymbol, currency, knownRates, cancellationToken).ConfigureAwait(false)
                        : await _binance.FetchCryptoSnapshotAsync(cleanSymbol, currency, knownRates, historyDays, cancellationToken).ConfigureAwait(false);
                    if (binance is not null && binance.Quote.Price > 0m)
                        return binance;

                    return await FetchCryptoYahooFallbackAsync(cleanSymbol, currency, knownRates, historyDays, isIntraday, cancellationToken).ConfigureAwait(false);
                }

                case InvestmentAssetType.GoldCommodity:
                    return isIntraday
                        ? await _tcmbAndMetals.FetchIntradayMetalSnapshotAsync(cleanSymbol, currency, knownRates, cancellationToken).ConfigureAwait(false)
                        : await _tcmbAndMetals.FetchMetalSnapshotAsync(cleanSymbol, currency, knownRates, historyDays, cancellationToken).ConfigureAwait(false);

                case InvestmentAssetType.Currency:
                    return isIntraday
                        ? await _tcmbAndMetals.FetchIntradayCurrencySnapshotAsync(cleanSymbol, currency, knownRates, cancellationToken).ConfigureAwait(false)
                        : await _tcmbAndMetals.FetchCurrencySnapshotAsync(cleanSymbol, currency, knownRates, historyDays, cancellationToken).ConfigureAwait(false);

                default:
                    return null;
            }
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    private async Task<MarketAssetSnapshot?> FetchCryptoYahooFallbackAsync(
        string symbol,
        string targetCurrency,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays,
        bool isIntraday,
        CancellationToken cancellationToken)
    {
        var baseTicker = BinanceMarketProvider.NormalizeBaseTicker(symbol);
        if (baseTicker.Length == 0)
            return null;

        var yahooSnap = isIntraday
            ? await _yahoo.FetchIntradayRawChartAsync(
                $"{baseTicker}-USD",
                symbol,
                cancellationToken,
                sourceName: "Yahoo",
                delayBadge: "15 dk gecikmeli").ConfigureAwait(false)
            : await _yahoo.FetchRawChartSnapshotAsync(
                $"{baseTicker}-USD",
                symbol,
                historyDays,
                cancellationToken,
                sourceName: "Yahoo",
                delayBadge: "15 dk gecikmeli").ConfigureAwait(false);

        if (yahooSnap is null || yahooSnap.Quote.Price <= 0m)
            return null;

        if (string.Equals(targetCurrency, "USD", StringComparison.OrdinalIgnoreCase))
            return yahooSnap with { Quote = yahooSnap.Quote with { CurrencyCode = "USD" } };

        if (!CurrencyConversionService.TryConvert(1m, "USD", targetCurrency, knownRates, out var fxRate, out _) || fxRate <= 0m)
            return null;

        var convertedHistory = yahooSnap.History
            .Select(p => new MarketPricePoint(
                p.Date,
                RoundCrypto(p.ClosePrice * fxRate),
                p.OpenPrice.HasValue ? RoundCrypto(p.OpenPrice.Value * fxRate) : null,
                p.HighPrice.HasValue ? RoundCrypto(p.HighPrice.Value * fxRate) : null,
                p.LowPrice.HasValue ? RoundCrypto(p.LowPrice.Value * fxRate) : null,
                p.Volume))
            .ToList();

        var convertedPrice = RoundCrypto(yahooSnap.Quote.Price * fxRate);
        var convertedPrev = yahooSnap.Quote.PreviousClose.HasValue
            ? RoundCrypto(yahooSnap.Quote.PreviousClose.Value * fxRate)
            : (decimal?)null;

        var convertedQuote = yahooSnap.Quote with
        {
            CurrencyCode = targetCurrency,
            Price = convertedPrice,
            PreviousClose = convertedPrev
        };

        return new MarketAssetSnapshot(convertedQuote, convertedHistory, yahooSnap.HasOhlc, isIntraday);
    }

    private static decimal RoundCrypto(decimal value) => value >= 100m
        ? decimal.Round(value, 2)
        : decimal.Round(value, 4);
}
