using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace PersonalFinanceTracker.Core;

internal interface IMarketDiscoveryService
{
    IReadOnlyList<MarketSearchResult> SearchLocal(string? query, int limit = 25);

    Task<IReadOnlyList<MarketSearchResult>> SearchAsync(
        string? query,
        CancellationToken cancellationToken = default,
        int limit = 25);

    Task<IReadOnlyList<MarketPulseItem>> GetMarketPulseAsync(
        CancellationToken cancellationToken = default,
        bool forceRefresh = false);

    Task<CryptoTopMoversSnapshot> GetCryptoTopMoversAsync(
        int count = 8,
        CancellationToken cancellationToken = default,
        bool forceRefresh = false);

    Task<AssetRichMetadata> GetAssetSnapshotMetadataAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<MarketPricePoint>? fallbackHistory = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, MarketPriceQuote>> GetCategoryQuickQuotesAsync(
        MarketCatalogCategory? category,
        int maxLiveFetchCount = 12,
        CancellationToken cancellationToken = default);
}

internal sealed class MarketDiscoveryService : IMarketDiscoveryService
{
    private const decimal MinRealCryptoVolumeUsd = 5_000_000m;
    private static readonly TimeSpan BinanceBulkCacheTtl = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan PulseCacheTtl = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MetadataCacheTtl = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan QuickQuoteCacheTtl = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan FxDailyChangeCacheTtl = TimeSpan.FromMinutes(15);

    private static readonly HashSet<string> ExcludedStableCoins = new(StringComparer.OrdinalIgnoreCase)
    {
        "USDC", "FDUSD", "TUSD", "USDP", "DAI", "BUSD", "EUR", "AEUR", "USDE", "USD1", "BFUSD", "USDT", "PYUSD", "USTC", "RLUSD", "XUSD"
    };

    private static readonly (string Symbol, string ShortLabel, string DisplayName, InvestmentAssetType AssetType, string Currency, bool IsIndex)[] PulseTargets =
    [
        ("XU100.IS", "BIST 100", "BIST 100 Endeksi", InvestmentAssetType.Stock, "TRY", true),
        ("^GSPC", "S&P 500", "S&P 500 Endeksi", InvestmentAssetType.Stock, "USD", true),
        ("USD", "USD/TRY", "Amerikan Doları", InvestmentAssetType.Currency, "TRY", false),
        ("EUR", "EUR/TRY", "Euro", InvestmentAssetType.Currency, "TRY", false),
        ("GAU", "Gram Altın", "Gram Altın (TRY)", InvestmentAssetType.GoldCommodity, "TRY", false),
        ("GC=F", "Ons Altın", "Ons Altın (USD)", InvestmentAssetType.GoldCommodity, "USD", false),
        ("BTC", "BTC", "Bitcoin", InvestmentAssetType.Crypto, "USD", false),
        ("ETH", "ETH", "Ethereum", InvestmentAssetType.Crypto, "USD", false)
    ];

    private readonly IMarketDataProvider _marketProvider;
    private readonly MarketHttpExecutor _http;
    private readonly Func<DateTime> _utcNow;

    private readonly SemaphoreSlim _binanceGate = new(1, 1);
    private IReadOnlyList<Binance24hEntry> _binanceCache = [];
    private DateTime _binanceCacheUtc = DateTime.MinValue;

    private readonly SemaphoreSlim _pulseGate = new(1, 1);
    private IReadOnlyList<MarketPulseItem> _pulseCache = [];
    private DateTime _pulseCacheUtc = DateTime.MinValue;

    private readonly ConcurrentDictionary<string, (AssetRichMetadata Meta, DateTime StoredUtc)> _metadataCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (MarketPriceQuote Quote, DateTime StoredUtc)> _quickQuoteCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _fxChangeGate = new(1, 1);
    private IReadOnlyDictionary<string, FxDailyChangeEntry> _fxChangeCache = new Dictionary<string, FxDailyChangeEntry>(StringComparer.OrdinalIgnoreCase);
    private DateTime _fxChangeCacheUtc = DateTime.MinValue;

    internal MarketDiscoveryService(
        IMarketDataProvider marketProvider,
        HttpClient? httpClient = null,
        Func<DateTime>? utcNow = null)
    {
        _marketProvider = marketProvider ?? throw new ArgumentNullException(nameof(marketProvider));
        _http = new MarketHttpExecutor(httpClient, maxRetries: 1, requestTimeout: TimeSpan.FromSeconds(5), retryBaseDelay: TimeSpan.FromMilliseconds(120));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public IReadOnlyList<MarketSearchResult> SearchLocal(string? query, int limit = 25)
    {
        var matches = MarketSymbolCatalog.Search(query, limit);
        return matches.Select(e => new MarketSearchResult(
            e.Symbol,
            e.DisplayName,
            e.AssetType,
            e.DefaultCurrency,
            e.MarketGroup,
            e.IsIndex ? "Endeks" : "Katalog",
            IsIndex: e.IsIndex)).ToList();
    }

    public async Task<IReadOnlyList<MarketSearchResult>> SearchAsync(
        string? query,
        CancellationToken cancellationToken = default,
        int limit = 25)
    {
        var max = Math.Clamp(limit, 1, 50);
        var clean = (query ?? string.Empty).Trim();
        var merged = new List<MarketSearchResult>(max);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(MarketSearchResult item)
        {
            var key = $"{item.Symbol.Trim().ToUpperInvariant()}|{(int)item.AssetType}";
            if (seen.Add(key))
                merged.Add(item);
        }

        // 1. 0ms Local 195+ catalog search
        foreach (var local in SearchLocal(clean, max))
            TryAdd(local);

        if (clean.Length < 2)
            return merged.Take(max).ToList();

        // 2. Concurrent Yahoo Search + cached Binance 24h scan (per-source fault isolation)
        var yahooTask = FetchYahooSearchSafeAsync(clean, cancellationToken);
        var binanceTask = GetBinance24hEntriesSafeAsync(forceRefresh: false, cancellationToken);
        await Task.WhenAll(yahooTask, binanceTask).ConfigureAwait(false);

        var binanceEntries = await binanceTask.ConfigureAwait(false);
        var binanceByBase = binanceEntries
            .GroupBy(e => e.BaseSymbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.QuoteVolumeUsd).First(), StringComparer.OrdinalIgnoreCase);

        // Enrich local crypto matches with live Binance 24h stats when available
        for (var i = 0; i < merged.Count; i++)
        {
            var cur = merged[i];
            if (cur.AssetType == InvestmentAssetType.Crypto
                && binanceByBase.TryGetValue(cur.Symbol, out var b))
            {
                merged[i] = cur with
                {
                    LivePrice = b.LastPrice,
                    DailyChangePercent = b.ChangePercent,
                    Volume24h = b.QuoteVolumeUsd,
                    SourceBadge = "Binance"
                };
            }
        }

        // Append matching Binance USDT pairs not already in local catalog
        foreach (var b in binanceEntries
                     .Where(e => e.BaseSymbol.Contains(clean, StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(e => e.BaseSymbol.Equals(clean, StringComparison.OrdinalIgnoreCase))
                     .ThenByDescending(e => e.QuoteVolumeUsd)
                     .Take(8))
        {
            if (ExcludedStableCoins.Contains(b.BaseSymbol))
                continue;
            var known = MarketSymbolCatalog.Find(b.BaseSymbol, InvestmentAssetType.Crypto);
            TryAdd(new MarketSearchResult(
                b.BaseSymbol,
                known?.DisplayName ?? $"{b.BaseSymbol} / USDT",
                InvestmentAssetType.Crypto,
                "USD",
                "Kripto",
                "Binance",
                b.LastPrice,
                b.ChangePercent,
                b.QuoteVolumeUsd));
        }

        // Append Yahoo Finance live search results
        foreach (var y in await yahooTask.ConfigureAwait(false))
            TryAdd(y);

        // 3. 3-char uppercase TEFAS candidate when no TEFAS Fund with that code is listed yet
        if (clean.Length == 3 && clean.All(char.IsAsciiLetterOrDigit))
        {
            var tefasCode = clean.ToUpperInvariant();
            if (!seen.Contains($"{tefasCode}|{(int)InvestmentAssetType.Fund}"))
            {
                TryAdd(new MarketSearchResult(
                    tefasCode,
                    $"TEFAS Fonu ({tefasCode})",
                    InvestmentAssetType.Fund,
                    "TRY",
                    "TEFAS",
                    "TEFAS"));
            }
        }

        return merged.Take(max).ToList();
    }

    public async Task<IReadOnlyList<MarketPulseItem>> GetMarketPulseAsync(
        CancellationToken cancellationToken = default,
        bool forceRefresh = false)
    {
        if (!forceRefresh && _pulseCache.Count > 0 && (_utcNow() - _pulseCacheUtc) < PulseCacheTtl)
            return _pulseCache;

        await _pulseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _pulseCache.Count > 0 && (_utcNow() - _pulseCacheUtc) < PulseCacheTtl)
                return _pulseCache;

            IReadOnlyList<ExchangeRateQuote> fxRates = [];
            try
            {
                fxRates = await _marketProvider.FetchExchangeRatesAsync(["USD", "EUR", "GBP"], "TRY", cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Partial failure tolerant
            }

            var results = new MarketPulseItem[PulseTargets.Length];
            using var gate = new SemaphoreSlim(4);
            var tasks = PulseTargets.Select(async (target, idx) =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var snap = await _marketProvider.LookupSymbolAsync(target.Symbol, target.AssetType, target.Currency, fxRates, cancellationToken).ConfigureAwait(false);
                    results[idx] = new MarketPulseItem(
                        target.Symbol,
                        target.ShortLabel,
                        snap?.Quote.ResolvedName ?? target.DisplayName,
                        target.AssetType,
                        target.Currency,
                        snap?.Quote.Price is > 0m ? snap.Quote.Price : null,
                        snap?.Quote.DailyChangePercent,
                        target.IsIndex);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    results[idx] = new MarketPulseItem(
                        target.Symbol,
                        target.ShortLabel,
                        target.DisplayName,
                        target.AssetType,
                        target.Currency,
                        null,
                        null,
                        target.IsIndex);
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks).ConfigureAwait(false);
            var pulseNow = _utcNow();
            foreach (var p in results)
            {
                if (p is { Price: > 0m })
                {
                    var key = MarketPriceHistoryStore.BuildAssetKey(p.Symbol, p.AssetType, p.CurrencyCode);
                    _quickQuoteCache[key] = (
                        new MarketPriceQuote(p.Symbol, p.CurrencyCode, p.Price.Value, "Pulse", pulseNow, null, p.DailyChangePercent, "Canlı", p.DisplayName),
                        pulseNow);
                }
            }
            _pulseCache = results.ToList();
            _pulseCacheUtc = pulseNow;
            return _pulseCache;
        }
        finally
        {
            _pulseGate.Release();
        }
    }

    public async Task<CryptoTopMoversSnapshot> GetCryptoTopMoversAsync(
        int count = 8,
        CancellationToken cancellationToken = default,
        bool forceRefresh = false)
    {
        var take = Math.Clamp(count, 1, 25);
        var fromCache = !forceRefresh && _binanceCache.Count > 0 && (_utcNow() - _binanceCacheUtc) < BinanceBulkCacheTtl;
        var entries = await GetBinance24hEntriesSafeAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0)
            return new CryptoTopMoversSnapshot([], [], [], _utcNow(), fromCache);

        var eligible = entries
            .Where(e =>
                e.QuoteVolumeUsd >= MinRealCryptoVolumeUsd
                && e.LastPrice > 0m
                && !ExcludedStableCoins.Contains(e.BaseSymbol)
                && !IsLeveragedToken(e.BaseSymbol))
            .Select(e =>
            {
                var known = MarketSymbolCatalog.Find(e.BaseSymbol, InvestmentAssetType.Crypto);
                return new CryptoMoverItem(
                    e.BaseSymbol,
                    known?.DisplayName ?? e.BaseSymbol,
                    e.LastPrice,
                    e.ChangePercent,
                    e.QuoteVolumeUsd);
            })
            .ToList();

        var gainers = eligible
            .OrderByDescending(x => x.ChangePercent24h)
            .ThenByDescending(x => x.QuoteVolume24hUsd)
            .Take(take)
            .ToList();

        var losers = eligible
            .OrderBy(x => x.ChangePercent24h)
            .ThenByDescending(x => x.QuoteVolume24hUsd)
            .Take(take)
            .ToList();

        var volumeLeaders = eligible
            .OrderByDescending(x => x.QuoteVolume24hUsd)
            .Take(take)
            .ToList();

        return new CryptoTopMoversSnapshot(gainers, losers, volumeLeaders, _binanceCacheUtc == DateTime.MinValue ? _utcNow() : _binanceCacheUtc, fromCache);
    }

    public async Task<AssetRichMetadata> GetAssetSnapshotMetadataAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<MarketPricePoint>? fallbackHistory = null,
        CancellationToken cancellationToken = default)
    {
        var cleanSymbol = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        var cleanCurrency = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();
        var cacheKey = $"{cleanSymbol}|{(int)assetType}|{cleanCurrency}";

        if (_metadataCache.TryGetValue(cacheKey, out var cached) && (_utcNow() - cached.StoredUtc) < MetadataCacheTtl)
            return MergeWithFallbackHistory(cached.Meta, fallbackHistory);

        AssetRichMetadata? fetched = null;

        try
        {
            if (assetType == InvestmentAssetType.Crypto)
            {
                var baseTicker = BinanceMarketProvider.NormalizeBaseTicker(cleanSymbol);
                var entries = await GetBinance24hEntriesSafeAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
                var match = entries.FirstOrDefault(e => e.BaseSymbol.Equals(baseTicker, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    fetched = new AssetRichMetadata(
                        cleanSymbol,
                        "USD",
                        match.LastPrice,
                        match.PrevClose > 0m ? match.PrevClose : null,
                        match.High24h > 0m ? match.High24h : null,
                        match.Low24h > 0m ? match.Low24h : null,
                        null,
                        null,
                        match.QuoteVolumeUsd > 0m ? match.QuoteVolumeUsd : null,
                        null,
                        "Binance");
                }
            }
            else if (assetType is InvestmentAssetType.Stock or InvestmentAssetType.GoldCommodity or InvestmentAssetType.Currency)
            {
                var yahooTicker = ResolveYahooMetaTicker(cleanSymbol, assetType, cleanCurrency);
                if (yahooTicker is not null)
                    fetched = await FetchYahooMetaSafeAsync(cleanSymbol, yahooTicker, cleanCurrency, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fall through to history fallback
        }

        var effective = MergeWithFallbackHistory(
            fetched ?? new AssetRichMetadata(cleanSymbol, cleanCurrency, null, null, null, null, null, null, null, null, "Önbellek"),
            fallbackHistory);

        _metadataCache[cacheKey] = (effective, _utcNow());
        return effective;
    }

    public async Task<IReadOnlyDictionary<string, MarketPriceQuote>> GetCategoryQuickQuotesAsync(
        MarketCatalogCategory? category,
        int maxLiveFetchCount = 12,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, MarketPriceQuote>(StringComparer.OrdinalIgnoreCase);
        var now = _utcNow();
        var liveBudget = Math.Clamp(maxLiveFetchCount, 1, 16);

        void CacheAndStore(InvestmentAssetType assetType, MarketPriceQuote quote)
        {
            if (quote.Price <= 0m)
                return;
            var key = MarketPriceHistoryStore.BuildAssetKey(quote.Symbol, assetType, quote.CurrencyCode);
            _quickQuoteCache[key] = (quote, now);
            result[key] = quote;
        }

        bool TryLoadFresh(MarketCatalogEntry entry)
        {
            var key = MarketPriceHistoryStore.BuildAssetKey(entry.Symbol, entry.AssetType, entry.DefaultCurrency);
            if (_quickQuoteCache.TryGetValue(key, out var cached) && (now - cached.StoredUtc) < QuickQuoteCacheTtl)
            {
                result[key] = cached.Quote;
                return true;
            }
            return false;
        }

        async Task FetchEntriesBoundedAsync(IEnumerable<MarketCatalogEntry> entries, IReadOnlyList<ExchangeRateQuote> knownRates, int maxConcurrency)
        {
            using var gate = new SemaphoreSlim(maxConcurrency);
            var tasks = entries.Select(async entry =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var snap = await _marketProvider.LookupSymbolAsync(entry.Symbol, entry.AssetType, entry.DefaultCurrency, knownRates, cancellationToken).ConfigureAwait(false);
                    if (snap is { Quote.Price: > 0m })
                    {
                        var normalizedQuote = snap.Quote with
                        {
                            Symbol = entry.Symbol,
                            CurrencyCode = entry.DefaultCurrency,
                            ResolvedName = string.IsNullOrWhiteSpace(snap.Quote.ResolvedName) ? entry.DisplayName : snap.Quote.ResolvedName
                        };
                        CacheAndStore(entry.AssetType, normalizedQuote);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Per-symbol fault isolation
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        void PopulateFromWarmBinanceCache(IEnumerable<MarketCatalogEntry> cryptoEntries, IReadOnlyList<Binance24hEntry> binanceEntries)
        {
            if (binanceEntries.Count == 0)
                return;

            var byBase = binanceEntries
                .GroupBy(e => e.BaseSymbol, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.QuoteVolumeUsd).First(), StringComparer.OrdinalIgnoreCase);

            foreach (var entry in cryptoEntries)
            {
                var baseTicker = BinanceMarketProvider.NormalizeBaseTicker(entry.Symbol);
                if (byBase.TryGetValue(baseTicker, out var b) && b.LastPrice > 0m)
                {
                    CacheAndStore(
                        InvestmentAssetType.Crypto,
                        new MarketPriceQuote(
                            entry.Symbol,
                            entry.DefaultCurrency,
                            b.LastPrice,
                            "Binance",
                            now,
                            b.PrevClose > 0m ? b.PrevClose : null,
                            b.ChangePercent,
                            "Canlı",
                            entry.DisplayName));
                }
            }
        }

        if (category == MarketCatalogCategory.Crypto)
        {
            var entries = MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.Crypto);
            var binanceEntries = await GetBinance24hEntriesSafeAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
            PopulateFromWarmBinanceCache(entries, binanceEntries);
            return result;
        }

        if (category == MarketCatalogCategory.CurrencyAndPair)
        {
            var entries = MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.CurrencyAndPair);
            var missing = entries.Where(e => !TryLoadFresh(e) || !result.TryGetValue(MarketPriceHistoryStore.BuildAssetKey(e.Symbol, e.AssetType, e.DefaultCurrency), out var cq) || !cq.DailyChangePercent.HasValue).ToList();
            if (missing.Count == 0)
                return result;

            var tryCurrencies = missing
                .Where(e => e.DefaultCurrency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
                    && e.Symbol.Length == 3
                    && e.Symbol.All(char.IsAsciiLetter)
                    && !e.Symbol.Equals("DXY", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Symbol)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var fxChangeTask = FetchFrankfurterDailyChangesSafeAsync(cancellationToken);
            Task<IReadOnlyList<ExchangeRateQuote>> spotTask = tryCurrencies.Count > 0
                ? FetchSpotRatesSafeAsync(tryCurrencies, "TRY", cancellationToken)
                : Task.FromResult<IReadOnlyList<ExchangeRateQuote>>([]);

            await Task.WhenAll(fxChangeTask, spotTask).ConfigureAwait(false);
            var fxChanges = await fxChangeTask.ConfigureAwait(false);
            var fxRates = await spotTask.ConfigureAwait(false);
            var spotByBase = fxRates
                .Where(r => r.Rate > 0m)
                .GroupBy(r => r.BaseCurrency, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var yahooFallbackCurrencies = new List<MarketCatalogEntry>();
            foreach (var entry in missing.Where(e => e.DefaultCurrency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
                         && e.Symbol.Length == 3
                         && e.Symbol.All(char.IsAsciiLetter)
                         && !e.Symbol.Equals("DXY", StringComparison.OrdinalIgnoreCase)))
            {
                spotByBase.TryGetValue(entry.Symbol, out var spotRate);
                fxChanges.TryGetValue(entry.Symbol, out var rangeEntry);
                var pulseHit = _pulseCache.FirstOrDefault(p =>
                    p.Symbol.Equals(entry.Symbol, StringComparison.OrdinalIgnoreCase)
                    && p.AssetType == InvestmentAssetType.Currency
                    && p.CurrencyCode.Equals("TRY", StringComparison.OrdinalIgnoreCase));

                decimal? price = spotRate?.Rate ?? rangeEntry?.LatestTryRate ?? pulseHit?.Price;
                decimal? dailyPct = rangeEntry?.DailyChangePercent ?? pulseHit?.DailyChangePercent;
                decimal? prevClose = null;
                if (price is > 0m && dailyPct is { } dp && dp != -100m)
                    prevClose = decimal.Round(price.Value / (1m + dp / 100m), 4);
                else if (rangeEntry is { PreviousTryRate: > 0m })
                    prevClose = rangeEntry.PreviousTryRate;

                if (price is > 0m)
                {
                    CacheAndStore(
                        InvestmentAssetType.Currency,
                        new MarketPriceQuote(
                            entry.Symbol,
                            "TRY",
                            decimal.Round(price.Value, 4),
                            spotRate?.Source ?? (rangeEntry is not null ? "Frankfurter" : "Pulse"),
                            spotRate?.UpdatedAtUtc ?? now,
                            prevClose,
                            dailyPct,
                            "Canlı",
                            entry.DisplayName));
                }

                // Currencies missing DailyChangePercent (e.g. SAR, AED not in ECB) -> Yahoo FX fallback
                if (!dailyPct.HasValue)
                    yahooFallbackCurrencies.Add(entry);
            }

            var pairsAndFallbacks = missing
                .Where(e => e.Symbol.Contains('/', StringComparison.Ordinal) || e.Symbol.Equals("DXY", StringComparison.OrdinalIgnoreCase))
                .Concat(yahooFallbackCurrencies)
                .DistinctBy(e => e.Symbol, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (pairsAndFallbacks.Count > 0)
                await FetchEntriesBoundedAsync(pairsAndFallbacks, fxRates, maxConcurrency: 3).ConfigureAwait(false);

            return result;
        }

        if (category == MarketCatalogCategory.GoldAndCommodity)
        {
            var entries = MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.GoldAndCommodity);
            var missing = entries.Where(e => !TryLoadFresh(e) || !result.TryGetValue(MarketPriceHistoryStore.BuildAssetKey(e.Symbol, e.AssetType, e.DefaultCurrency), out var gq) || !gq.DailyChangePercent.HasValue).ToList();
            if (missing.Count == 0)
                return result;

            var fxRatesTask = FetchSpotRatesSafeAsync(["USD"], "TRY", cancellationToken);
            var fxChangeTask = FetchFrankfurterDailyChangesSafeAsync(cancellationToken);
            await Task.WhenAll(fxRatesTask, fxChangeTask).ConfigureAwait(false);
            var fxRates = await fxRatesTask.ConfigureAwait(false);
            var fxChanges = await fxChangeTask.ConfigureAwait(false);

            var usdTry = fxRates.FirstOrDefault(r => r.BaseCurrency.Equals("USD", StringComparison.OrdinalIgnoreCase))?.Rate
                ?? (fxChanges.TryGetValue("USD", out var usdRange) ? usdRange.LatestTryRate : 0m);

            decimal? usdTryDailyPct = null;
            if (fxChanges.TryGetValue("USD", out var usdChange))
                usdTryDailyPct = usdChange.DailyChangePercent;
            else if (_pulseCache.FirstOrDefault(p => p.Symbol.Equals("USD", StringComparison.OrdinalIgnoreCase) && p.AssetType == InvestmentAssetType.Currency)?.DailyChangePercent is { } pulseUsdPct)
                usdTryDailyPct = pulseUsdPct;
            else if (_quickQuoteCache.TryGetValue(MarketPriceHistoryStore.BuildAssetKey("USD", InvestmentAssetType.Currency, "TRY"), out var cachedUsd) && cachedUsd.Quote.DailyChangePercent.HasValue)
                usdTryDailyPct = cachedUsd.Quote.DailyChangePercent;

            var metalAnchors = new List<MarketCatalogEntry>();
            foreach (var anchorSym in new[] { "GC=F", "SI=F" })
            {
                var anchor = entries.FirstOrDefault(e => e.Symbol.Equals(anchorSym, StringComparison.OrdinalIgnoreCase));
                if (anchor is not null && (!TryLoadFresh(anchor) || !result.TryGetValue(MarketPriceHistoryStore.BuildAssetKey(anchor.Symbol, anchor.AssetType, anchor.DefaultCurrency), out var aq) || !aq.DailyChangePercent.HasValue))
                    metalAnchors.Add(anchor);
            }
            if (metalAnchors.Count > 0)
                await FetchEntriesBoundedAsync(metalAnchors, fxRates, maxConcurrency: 2).ConfigureAwait(false);

            MarketPriceQuote? TryGetLoaded(string sym, string cur)
            {
                var k = MarketPriceHistoryStore.BuildAssetKey(sym, InvestmentAssetType.GoldCommodity, cur);
                return result.TryGetValue(k, out var q) ? q : null;
            }

            if (usdTry > 0m)
            {
                var onsGold = TryGetLoaded("GC=F", "USD");
                if (onsGold is { Price: > 0m })
                {
                    var gauDailyPct = CombineDailyPercent(onsGold.DailyChangePercent, usdTryDailyPct);
                    var gramTry = decimal.Round((onsGold.Price * usdTry) / TcmbAndMetalsProvider.GramsPerTroyOunce, 2);
                    var derived = new (string Symbol, decimal Multiplier, string Name)[]
                    {
                        ("GAU", 1m, "Gram Altın (TRY)"),
                        ("CEYREK_ALTIN", 1.6065m, "Çeyrek Altın"),
                        ("YARIM_ALTIN", 3.2130m, "Yarım Altın"),
                        ("TAM_ALTIN", 6.4260m, "Tam Altın"),
                        ("CUMHURIYET_ALTINI", 6.6140m, "Cumhuriyet Altını")
                    };
                    foreach (var d in derived)
                    {
                        var price = d.Multiplier == 1m ? gramTry : decimal.Round(gramTry * d.Multiplier, 2);
                        decimal? prevClose = gauDailyPct is { } pct && pct != -100m
                            ? decimal.Round(price / (1m + pct / 100m), 2)
                            : null;
                        var entry = entries.FirstOrDefault(e => e.Symbol.Equals(d.Symbol, StringComparison.OrdinalIgnoreCase));
                        CacheAndStore(
                            InvestmentAssetType.GoldCommodity,
                            new MarketPriceQuote(
                                entry?.Symbol ?? d.Symbol,
                                "TRY",
                                price,
                                onsGold.Source,
                                now,
                                prevClose,
                                gauDailyPct,
                                onsGold.DelayBadge,
                                entry?.DisplayName ?? d.Name));
                    }
                }

                var onsSilver = TryGetLoaded("SI=F", "USD");
                if (onsSilver is { Price: > 0m })
                {
                    var xagDailyPct = CombineDailyPercent(onsSilver.DailyChangePercent, usdTryDailyPct);
                    var gramSilverTry = decimal.Round((onsSilver.Price * usdTry) / TcmbAndMetalsProvider.GramsPerTroyOunce, 2);
                    decimal? prevSilver = xagDailyPct is { } pct && pct != -100m
                        ? decimal.Round(gramSilverTry / (1m + pct / 100m), 2)
                        : null;
                    var entry = entries.FirstOrDefault(e => e.Symbol.Equals("XAG_TRY", StringComparison.OrdinalIgnoreCase));
                    CacheAndStore(
                        InvestmentAssetType.GoldCommodity,
                        new MarketPriceQuote(
                            entry?.Symbol ?? "XAG_TRY",
                            "TRY",
                            gramSilverTry,
                            onsSilver.Source,
                            now,
                            prevSilver,
                            xagDailyPct,
                            onsSilver.DelayBadge,
                            entry?.DisplayName ?? "Gram Gümüş (TRY)"));
                }
            }

            var directCommodities = entries
                .Where(e => e.DefaultCurrency.Equals("USD", StringComparison.OrdinalIgnoreCase)
                    && e.Symbol is not "GC=F" and not "SI=F"
                    && !result.ContainsKey(MarketPriceHistoryStore.BuildAssetKey(e.Symbol, e.AssetType, e.DefaultCurrency)))
                .Take(liveBudget)
                .ToList();
            if (directCommodities.Count > 0)
                await FetchEntriesBoundedAsync(directCommodities, fxRates, maxConcurrency: 4).ConfigureAwait(false);

            return result;
        }

        if (category == MarketCatalogCategory.TefasFund)
        {
            var entries = MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.TefasFund);
            foreach (var entry in entries)
                TryLoadFresh(entry);

            if (entries.All(e => result.ContainsKey(MarketPriceHistoryStore.BuildAssetKey(e.Symbol, e.AssetType, e.DefaultCurrency))))
                return result;

            // 1. Single cached bulk TEFAS request for all 32 catalog funds
            try
            {
                var bulkQuotes = await _marketProvider.FetchTefasBulkQuotesAsync(cancellationToken).ConfigureAwait(false);
                foreach (var entry in entries)
                {
                    if (bulkQuotes.TryGetValue(entry.Symbol, out var bq) && bq.Price > 0m)
                    {
                        CacheAndStore(
                            InvestmentAssetType.Fund,
                            bq with
                            {
                                Symbol = entry.Symbol,
                                CurrencyCode = entry.DefaultCurrency,
                                ResolvedName = string.IsNullOrWhiteSpace(bq.ResolvedName) ? entry.DisplayName : bq.ResolvedName
                            });
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Fall back to gentle serialized queue below
            }

            // 2. If bulk returned empty or left funds missing, fetch up to 6 sequentially with polite spacing
            var missingFunds = entries
                .Where(e => !result.ContainsKey(MarketPriceHistoryStore.BuildAssetKey(e.Symbol, e.AssetType, e.DefaultCurrency)))
                .Take(Math.Min(liveBudget, 6))
                .ToList();

            for (var i = 0; i < missingFunds.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (i > 0)
                    await Task.Delay(150, cancellationToken).ConfigureAwait(false);

                var entry = missingFunds[i];
                try
                {
                    var snap = await _marketProvider.LookupSymbolAsync(entry.Symbol, entry.AssetType, entry.DefaultCurrency, [], cancellationToken).ConfigureAwait(false);
                    if (snap is { Quote.Price: > 0m })
                    {
                        CacheAndStore(
                            InvestmentAssetType.Fund,
                            snap.Quote with
                            {
                                Symbol = entry.Symbol,
                                CurrencyCode = entry.DefaultCurrency,
                                ResolvedName = string.IsNullOrWhiteSpace(snap.Quote.ResolvedName) ? entry.DisplayName : snap.Quote.ResolvedName
                            });
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Per-fund fault isolation
                }
            }

            return result;
        }

        if (category is { } specificCategory)
        {
            var entries = MarketSymbolCatalog.GetByCategory(specificCategory);
            var uncached = new List<MarketCatalogEntry>();
            foreach (var entry in entries)
            {
                if (!TryLoadFresh(entry) && specificCategory != MarketCatalogCategory.FixedIncome)
                    uncached.Add(entry);
            }

            var batch = uncached.Take(liveBudget).ToList();
            if (batch.Count > 0)
                await FetchEntriesBoundedAsync(batch, [], maxConcurrency: 4).ConfigureAwait(false);

            return result;
        }

        // category == null ("Tümü"): serve all fresh cached entries + warm Binance cache + top popular slice
        foreach (var entry in MarketSymbolCatalog.All)
            TryLoadFresh(entry);

        if (_binanceCache.Count > 0)
            PopulateFromWarmBinanceCache(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.Crypto), _binanceCache);

        var topBudget = Math.Clamp(maxLiveFetchCount, 1, 12);
        var topSymbols = new List<(string Symbol, MarketCatalogCategory Cat)>
        {
            ("THYAO", MarketCatalogCategory.BistStock),
            ("ASELS", MarketCatalogCategory.BistStock),
            ("TUPRS", MarketCatalogCategory.BistStock),
            ("GARAN", MarketCatalogCategory.BistStock),
            ("AAPL", MarketCatalogCategory.UsStockAndEtf),
            ("MSFT", MarketCatalogCategory.UsStockAndEtf),
            ("NVDA", MarketCatalogCategory.UsStockAndEtf),
            ("XU100.IS", MarketCatalogCategory.GlobalIndex),
            ("^GSPC", MarketCatalogCategory.GlobalIndex),
            ("USD", MarketCatalogCategory.CurrencyAndPair),
            ("EUR", MarketCatalogCategory.CurrencyAndPair),
            ("GAU", MarketCatalogCategory.GoldAndCommodity)
        };

        var toFetch = new List<MarketCatalogEntry>();
        foreach (var (sym, cat) in topSymbols)
        {
            if (toFetch.Count >= topBudget)
                break;
            var entry = MarketSymbolCatalog.GetByCategory(cat).FirstOrDefault(e => e.Symbol.Equals(sym, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                continue;
            var key = MarketPriceHistoryStore.BuildAssetKey(entry.Symbol, entry.AssetType, entry.DefaultCurrency);
            if (!result.ContainsKey(key))
                toFetch.Add(entry);
        }

        if (toFetch.Count > 0)
        {
            IReadOnlyList<ExchangeRateQuote> fxRates = [];
            try
            {
                fxRates = await _marketProvider.FetchExchangeRatesAsync(["USD", "EUR"], "TRY", cancellationToken).ConfigureAwait(false);
                foreach (var rate in fxRates)
                {
                    if (rate.Rate <= 0m) continue;
                    var entry = MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.CurrencyAndPair)
                        .FirstOrDefault(e => e.Symbol.Equals(rate.BaseCurrency, StringComparison.OrdinalIgnoreCase));
                    if (entry is not null)
                    {
                        CacheAndStore(
                            InvestmentAssetType.Currency,
                            new MarketPriceQuote(entry.Symbol, "TRY", rate.Rate, rate.Source, rate.UpdatedAtUtc, null, null, "Canlı", entry.DisplayName));
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Ignore partial FX failure
            }

            var remainingFetch = toFetch
                .Where(e => !result.ContainsKey(MarketPriceHistoryStore.BuildAssetKey(e.Symbol, e.AssetType, e.DefaultCurrency)))
                .ToList();
            if (remainingFetch.Count > 0)
                await FetchEntriesBoundedAsync(remainingFetch, fxRates, maxConcurrency: 4).ConfigureAwait(false);
        }

        if (_binanceCache.Count == 0)
        {
            var binanceEntries = await GetBinance24hEntriesSafeAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
            PopulateFromWarmBinanceCache(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.Crypto), binanceEntries);
        }

        return result;
    }

    private static AssetRichMetadata MergeWithFallbackHistory(AssetRichMetadata meta, IReadOnlyList<MarketPricePoint>? history)
    {
        if (history is null || history.Count == 0)
            return meta;

        var last = history[^1];
        var prev = history.Count >= 2 ? history[^2].ClosePrice : (decimal?)null;
        var histHigh = history.Max(p => p.EffectiveHigh);
        var histLow = history.Min(p => p.EffectiveLow);
        var histVol = last.Volume is > 0m ? last.Volume : history.LastOrDefault(p => p.Volume is > 0m)?.Volume;

        return meta with
        {
            CurrentPrice = meta.CurrentPrice is > 0m ? meta.CurrentPrice : last.ClosePrice,
            PreviousClose = meta.PreviousClose is > 0m ? meta.PreviousClose : prev,
            DayHigh = meta.DayHigh is > 0m ? meta.DayHigh : last.EffectiveHigh,
            DayLow = meta.DayLow is > 0m ? meta.DayLow : last.EffectiveLow,
            FiftyTwoWeekHigh = meta.FiftyTwoWeekHigh is > 0m ? meta.FiftyTwoWeekHigh : histHigh,
            FiftyTwoWeekLow = meta.FiftyTwoWeekLow is > 0m ? meta.FiftyTwoWeekLow : histLow,
            Volume = meta.Volume is > 0m ? meta.Volume : histVol
        };
    }

    private static string? ResolveYahooMetaTicker(string symbol, InvestmentAssetType assetType, string currency)
    {
        if (symbol.StartsWith('^') || symbol.Contains('=', StringComparison.Ordinal) || symbol.Contains('.', StringComparison.Ordinal))
            return symbol;

        if (assetType == InvestmentAssetType.Stock && currency.Equals("TRY", StringComparison.OrdinalIgnoreCase))
            return $"{symbol}.IS";
        if (assetType == InvestmentAssetType.Stock)
            return symbol;
        if (assetType == InvestmentAssetType.Currency)
        {
            if (symbol == "DXY") return "DX-Y.NYB";
            if (symbol.Contains('/', StringComparison.Ordinal)) return $"{symbol.Replace("/", string.Empty, StringComparison.Ordinal)}=X";
            if (symbol.Length == 3) return $"{symbol}{currency}=X";
        }
        return null;
    }

    private async Task<AssetRichMetadata?> FetchYahooMetaSafeAsync(
        string logicalSymbol,
        string yahooTicker,
        string fallbackCurrency,
        CancellationToken cancellationToken)
    {
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(yahooTicker)}?interval=1d&range=5d";
        var json = await _http.TryGetStringAsync(url, null, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("chart", out var chart)
                || !chart.TryGetProperty("result", out var results)
                || results.ValueKind != JsonValueKind.Array
                || results.GetArrayLength() == 0)
                return null;

            if (!results[0].TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
                return null;

            var currency = meta.TryGetProperty("currency", out var cEl) && cEl.ValueKind == JsonValueKind.String
                ? cEl.GetString()?.Trim().ToUpperInvariant() ?? fallbackCurrency
                : fallbackCurrency;

            return new AssetRichMetadata(
                logicalSymbol,
                currency,
                TryReadPositiveDecimal(meta, "regularMarketPrice"),
                TryReadPositiveDecimal(meta, "regularMarketPreviousClose") ?? TryReadPositiveDecimal(meta, "previousClose") ?? TryReadPositiveDecimal(meta, "chartPreviousClose"),
                TryReadPositiveDecimal(meta, "regularMarketDayHigh"),
                TryReadPositiveDecimal(meta, "regularMarketDayLow"),
                TryReadPositiveDecimal(meta, "fiftyTwoWeekHigh"),
                TryReadPositiveDecimal(meta, "fiftyTwoWeekLow"),
                TryReadPositiveDecimal(meta, "regularMarketVolume"),
                TryReadPositiveDecimal(meta, "marketCap"),
                "Yahoo");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<MarketSearchResult>> FetchYahooSearchSafeAsync(
        string query,
        CancellationToken cancellationToken)
    {
        try
        {
            var url = $"https://query1.finance.yahoo.com/v1/finance/search?q={Uri.EscapeDataString(query)}&quotesCount=12&newsCount=0";
            var json = await _http.TryGetStringAsync(url, null, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            return ParseYahooSearchJson(json);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    internal static IReadOnlyList<MarketSearchResult> ParseYahooSearchJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("quotes", out var quotes) || quotes.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<MarketSearchResult>();
            foreach (var q in quotes.EnumerateArray())
            {
                if (q.ValueKind != JsonValueKind.Object)
                    continue;

                var rawSym = q.TryGetProperty("symbol", out var sEl) && sEl.ValueKind == JsonValueKind.String
                    ? sEl.GetString()?.Trim().ToUpperInvariant()
                    : null;
                if (string.IsNullOrWhiteSpace(rawSym))
                    continue;

                var quoteType = q.TryGetProperty("quoteType", out var qtEl) && qtEl.ValueKind == JsonValueKind.String
                    ? qtEl.GetString()?.Trim().ToUpperInvariant() ?? string.Empty
                    : string.Empty;
                var exchange = q.TryGetProperty("exchange", out var exEl) && exEl.ValueKind == JsonValueKind.String
                    ? exEl.GetString()?.Trim().ToUpperInvariant() ?? string.Empty
                    : string.Empty;
                var name = (q.TryGetProperty("shortname", out var snEl) && snEl.ValueKind == JsonValueKind.String ? snEl.GetString() : null)
                    ?? (q.TryGetProperty("longname", out var lnEl) && lnEl.ValueKind == JsonValueKind.String ? lnEl.GetString() : null)
                    ?? rawSym;

                var isIndex = quoteType == "INDEX" || MarketSymbolCatalog.IsIndexSymbol(rawSym);
                var logicalSymbol = rawSym;
                var assetType = InvestmentAssetType.Stock;
                var currency = "USD";
                var group = "Yahoo";

                if (quoteType == "CRYPTOCURRENCY")
                {
                    assetType = InvestmentAssetType.Crypto;
                    logicalSymbol = BinanceMarketProvider.NormalizeBaseTicker(rawSym);
                    currency = "USD";
                    group = "Kripto";
                }
                else if (quoteType == "FUTURE")
                {
                    assetType = InvestmentAssetType.GoldCommodity;
                    currency = "USD";
                    group = "Emtia";
                }
                else if (quoteType == "CURRENCY")
                {
                    assetType = InvestmentAssetType.Currency;
                    logicalSymbol = rawSym.EndsWith("=X", StringComparison.Ordinal) && rawSym.Length == 8
                        ? $"{rawSym[..3]}/{rawSym[3..6]}"
                        : rawSym;
                    currency = rawSym.EndsWith("TRY=X", StringComparison.Ordinal) ? "TRY" : "USD";
                    group = "Döviz";
                }
                else if (isIndex)
                {
                    assetType = InvestmentAssetType.Stock;
                    currency = rawSym.EndsWith(".IS", StringComparison.Ordinal) ? "TRY" : rawSym == "^GDAXI" ? "EUR" : rawSym == "^FTSE" ? "GBP" : rawSym == "^N225" ? "JPY" : "USD";
                    group = "Endeks";
                }
                else if (rawSym.EndsWith(".IS", StringComparison.Ordinal) || exchange == "IST")
                {
                    logicalSymbol = rawSym.EndsWith(".IS", StringComparison.Ordinal) ? rawSym[..^3] : rawSym;
                    currency = "TRY";
                    group = "BIST";
                }
                else if (quoteType == "ETF")
                {
                    group = "ETF";
                }

                list.Add(new MarketSearchResult(logicalSymbol, name.Trim(), assetType, currency, group, "Yahoo", IsIndex: isIndex));
            }
            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<Binance24hEntry>> GetBinance24hEntriesSafeAsync(
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        if (!forceRefresh && _binanceCache.Count > 0 && (_utcNow() - _binanceCacheUtc) < BinanceBulkCacheTtl)
            return _binanceCache;

        await _binanceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _binanceCache.Count > 0 && (_utcNow() - _binanceCacheUtc) < BinanceBulkCacheTtl)
                return _binanceCache;

            var json = await _http.TryGetStringAsync("https://api.binance.com/api/v3/ticker/24hr", null, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return _binanceCache;

            var parsed = ParseBinance24hList(json);
            if (parsed.Count > 0)
            {
                _binanceCache = parsed;
                _binanceCacheUtc = _utcNow();
            }
            return _binanceCache;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return _binanceCache;
        }
        finally
        {
            _binanceGate.Release();
        }
    }

    internal static IReadOnlyList<Binance24hEntry> ParseBinance24hList(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<Binance24hEntry>(256);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object)
                    continue;

                var pair = el.TryGetProperty("symbol", out var symEl) && symEl.ValueKind == JsonValueKind.String
                    ? symEl.GetString()?.Trim().ToUpperInvariant()
                    : null;
                if (string.IsNullOrWhiteSpace(pair) || !pair.EndsWith("USDT", StringComparison.Ordinal) || pair.Length <= 4)
                    continue;

                var baseSym = pair[..^4];
                var last = TryReadPositiveDecimal(el, "lastPrice");
                var vol = TryReadNonNegativeDecimal(el, "quoteVolume") ?? 0m;
                if (last is not > 0m)
                    continue;

                var prev = TryReadPositiveDecimal(el, "prevClosePrice") ?? 0m;
                var high = TryReadPositiveDecimal(el, "highPrice") ?? 0m;
                var low = TryReadPositiveDecimal(el, "lowPrice") ?? 0m;
                var pct = TryReadSignedDecimal(el, "priceChangePercent") ?? 0m;

                list.Add(new Binance24hEntry(baseSym, RoundPrice(last.Value), RoundPrice(prev), RoundPrice(high), RoundPrice(low), decimal.Round(pct, 2), decimal.Round(vol, 2)));
            }
            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool IsLeveragedToken(string baseSymbol) =>
        baseSymbol.EndsWith("UP", StringComparison.Ordinal)
        || baseSymbol.EndsWith("DOWN", StringComparison.Ordinal)
        || baseSymbol.EndsWith("BULL", StringComparison.Ordinal)
        || baseSymbol.EndsWith("BEAR", StringComparison.Ordinal);

    private static decimal RoundPrice(decimal value) => value switch
    {
        >= 100m => decimal.Round(value, 2),
        >= 1m => decimal.Round(value, 4),
        _ => decimal.Round(value, 6)
    };

    private static decimal? TryReadPositiveDecimal(JsonElement obj, string prop)
    {
        var val = TryReadSignedDecimal(obj, prop);
        return val is > 0m ? val : null;
    }

    private static decimal? TryReadNonNegativeDecimal(JsonElement obj, string prop)
    {
        var val = TryReadSignedDecimal(obj, prop);
        return val is >= 0m ? val : null;
    }

    private static decimal? TryReadSignedDecimal(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el))
            return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl) && Math.Abs(dbl) < (double)decimal.MaxValue)
            return (decimal)dbl;
        if (el.ValueKind == JsonValueKind.String && decimal.TryParse(el.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    internal sealed record FxDailyChangeEntry(
        string Currency,
        decimal LatestTryRate,
        decimal PreviousTryRate,
        decimal DailyChangePercent);

    private async Task<IReadOnlyList<ExchangeRateQuote>> FetchSpotRatesSafeAsync(
        IReadOnlyCollection<string> currencies,
        string targetCurrency,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _marketProvider.FetchExchangeRatesAsync(currencies, targetCurrency, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private async Task<IReadOnlyDictionary<string, FxDailyChangeEntry>> FetchFrankfurterDailyChangesSafeAsync(CancellationToken cancellationToken)
    {
        if (_fxChangeCache.Count > 0 && (_utcNow() - _fxChangeCacheUtc) < FxDailyChangeCacheTtl)
            return _fxChangeCache;

        await _fxChangeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_fxChangeCache.Count > 0 && (_utcNow() - _fxChangeCacheUtc) < FxDailyChangeCacheTtl)
                return _fxChangeCache;

            var end = _utcNow().Date;
            var start = end.AddDays(-10);
            var url = $"https://api.frankfurter.app/{start:yyyy-MM-dd}..{end:yyyy-MM-dd}?from=EUR";
            var json = await _http.TryGetStringAsync(url, null, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var parsed = ParseFrankfurterRangeJson(json);
                if (parsed.Count > 0)
                {
                    _fxChangeCache = parsed;
                    _fxChangeCacheUtc = _utcNow();
                }
            }

            return _fxChangeCache;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return _fxChangeCache;
        }
        finally
        {
            _fxChangeGate.Release();
        }
    }

    internal static Dictionary<string, FxDailyChangeEntry> ParseFrankfurterRangeJson(string json)
    {
        var result = new Dictionary<string, FxDailyChangeEntry>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("rates", out var ratesObj) || ratesObj.ValueKind != JsonValueKind.Object)
                return result;

            var baseCode = root.TryGetProperty("base", out var baseEl) && baseEl.ValueKind == JsonValueKind.String
                ? baseEl.GetString()?.Trim().ToUpperInvariant() ?? "EUR"
                : "EUR";

            var dates = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var prop in ratesObj.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                    dates[prop.Name] = prop.Value;
            }

            if (dates.Count < 2)
                return result;

            var allDays = dates.Values.ToList();
            var prevDay = allDays[^2];
            var latestDay = allDays[^1];

            if (string.Equals(baseCode, "EUR", StringComparison.OrdinalIgnoreCase))
            {
                var prevTry = TryReadPositiveDecimal(prevDay, "TRY");
                var latestTry = TryReadPositiveDecimal(latestDay, "TRY");
                if (prevTry is not > 0m || latestTry is not > 0m)
                    return result;

                result["EUR"] = new FxDailyChangeEntry(
                    "EUR",
                    decimal.Round(latestTry.Value, 4),
                    decimal.Round(prevTry.Value, 4),
                    decimal.Round(((latestTry.Value - prevTry.Value) / prevTry.Value) * 100m, 2));

                foreach (var prop in latestDay.EnumerateObject())
                {
                    var cur = prop.Name.Trim().ToUpperInvariant();
                    if (cur.Length != 3 || cur == "TRY" || cur == "EUR")
                        continue;

                    var latestInEur = TryReadPositiveDecimal(latestDay, cur);
                    var prevInEur = TryReadPositiveDecimal(prevDay, cur);
                    if (latestInEur is not > 0m || prevInEur is not > 0m)
                        continue;

                    var latestTryRate = latestTry.Value / latestInEur.Value;
                    var prevTryRate = prevTry.Value / prevInEur.Value;
                    if (prevTryRate <= 0m)
                        continue;

                    result[cur] = new FxDailyChangeEntry(
                        cur,
                        decimal.Round(latestTryRate, 4),
                        decimal.Round(prevTryRate, 4),
                        decimal.Round(((latestTryRate - prevTryRate) / prevTryRate) * 100m, 2));
                }
            }
            else if (string.Equals(baseCode, "TRY", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var prop in latestDay.EnumerateObject())
                {
                    var cur = prop.Name.Trim().ToUpperInvariant();
                    if (cur.Length != 3 || cur == "TRY")
                        continue;

                    var latestFromTry = TryReadPositiveDecimal(latestDay, cur);
                    var prevFromTry = TryReadPositiveDecimal(prevDay, cur);
                    if (latestFromTry is not > 0m || prevFromTry is not > 0m)
                        continue;

                    var latestTryRate = 1m / latestFromTry.Value;
                    var prevTryRate = 1m / prevFromTry.Value;
                    if (prevTryRate <= 0m)
                        continue;

                    result[cur] = new FxDailyChangeEntry(
                        cur,
                        decimal.Round(latestTryRate, 4),
                        decimal.Round(prevTryRate, 4),
                        decimal.Round(((latestTryRate - prevTryRate) / prevTryRate) * 100m, 2));
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return result;
        }
    }

    private static decimal? CombineDailyPercent(decimal? metalPct, decimal? fxPct)
    {
        if (metalPct.HasValue && fxPct.HasValue)
            return decimal.Round((((1m + metalPct.Value / 100m) * (1m + fxPct.Value / 100m)) - 1m) * 100m, 2);

        return metalPct ?? fxPct;
    }

    internal sealed record Binance24hEntry(
        string BaseSymbol,
        decimal LastPrice,
        decimal PrevClose,
        decimal High24h,
        decimal Low24h,
        decimal ChangePercent,
        decimal QuoteVolumeUsd);
}
