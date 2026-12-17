using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Xml;

namespace PersonalFinanceTracker.Core;

internal sealed class MarketDataService
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly IMarketDataProvider _provider;
    private readonly InvestmentStore _investmentStore;
    private readonly InvestmentTransactionStore _investmentTransactionStore;
    private readonly ExchangeRateStore _exchangeRateStore;
    private readonly AppPreferenceStore _preferenceStore;
    private readonly PortfolioSnapshotStore _snapshotStore;
    private readonly MarketPriceHistoryStore _historyStore;

    internal MarketDataService(FinanceDatabase database, int workspaceId, IMarketDataProvider? provider = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _provider = provider ?? new CompositeMarketDataProvider();
        _investmentStore = new InvestmentStore(database, workspaceId);
        _investmentTransactionStore = new InvestmentTransactionStore(database, workspaceId);
        _exchangeRateStore = new ExchangeRateStore(database);
        _preferenceStore = new AppPreferenceStore(database);
        _snapshotStore = new PortfolioSnapshotStore(database, workspaceId);
        _historyStore = new MarketPriceHistoryStore(database);
    }

    internal static TimeSpan GetCacheTtl(InvestmentAssetType assetType) => assetType switch
    {
        InvestmentAssetType.Crypto => TimeSpan.FromMinutes(2),
        InvestmentAssetType.Stock => TimeSpan.FromMinutes(10),
        InvestmentAssetType.GoldCommodity => TimeSpan.FromMinutes(10),
        InvestmentAssetType.Currency => TimeSpan.FromMinutes(10),
        InvestmentAssetType.Fund => TimeSpan.FromHours(6),
        _ => TimeSpan.FromHours(24)
    };

    internal Task<MarketRefreshResult> RefreshPortfolioAndRatesAsync(CancellationToken cancellationToken = default)
        => RefreshPortfolioAndRatesAsync(cancellationToken, forceRefresh: true);

    internal async Task<MarketRefreshResult> RefreshPortfolioAndRatesAsync(
        CancellationToken cancellationToken,
        bool forceRefresh)
    {
        var holdings = _investmentStore.Load().ToList();
        var accounts = _database.SupportsAccountsSchema()
            ? new FinancialAccountStore(_database, _workspaceId).Load(includeArchived: false)
            : [];
        var baseCurrency = NormalizeCurrencyCode(_preferenceStore.Load().BaseCurrency);

        var currencies = new HashSet<string>(["USD", "EUR", "GBP"], StringComparer.OrdinalIgnoreCase);
        if (baseCurrency.Length == 3)
            currencies.Add(baseCurrency);

        foreach (var h in holdings)
        {
            currencies.Add(h.CurrencyCode);
            if (h.AssetType == InvestmentAssetType.Currency
                && h.Symbol.Trim().Length == 3
                && h.Symbol.Trim().All(char.IsAsciiLetter))
                currencies.Add(h.Symbol.Trim().ToUpperInvariant());
            if (h.AssetType == InvestmentAssetType.GoldCommodity || h.AssetType == InvestmentAssetType.Crypto)
                currencies.Add("USD");
        }
        foreach (var account in accounts)
        {
            currencies.Add(account.CurrencyCode);
        }

        currencies.Remove("TRY");

        var warnings = new List<string>();
        var usedOfflineFallback = false;
        var updatedRatesCount = 0;

        if (currencies.Count > 0)
        {
            try
            {
                var fetchedRates = await _provider.FetchExchangeRatesAsync(currencies, "TRY", cancellationToken).ConfigureAwait(false);
                if (fetchedRates.Count > 0)
                {
                    updatedRatesCount = _exchangeRateStore.UpsertRates(fetchedRates);
                }
                else
                {
                    usedOfflineFallback = true;
                    warnings.Add("Döviz kurları alınamadı; önbellekteki kurlar kullanılıyor.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or XmlException)
            {
                usedOfflineFallback = true;
                warnings.Add($"Kur servisine ulaşılamadı ({ex.Message}); önbellekteki kurlar kullanılıyor.");
            }
        }

        var effectiveRates = _exchangeRateStore.LoadAll();
        var cachedMetadata = _historyStore.LoadAllQuoteMetadata();
        var priceUpdates = new Dictionary<int, decimal>();
        var snapshotUpdates = new List<(InvestmentAssetType AssetType, MarketAssetSnapshot Snapshot)>();
        var failedSymbols = new List<string>();
        var skippedCount = 0;
        var utcNow = DateTime.UtcNow;

        if (holdings.Count > 0)
        {
            using var gate = new SemaphoreSlim(4);
            var tasks = holdings.Select(async holding =>
            {
                if (!forceRefresh)
                {
                    var cacheKey = MarketPriceHistoryStore.BuildAssetKey(holding.Symbol, holding.AssetType, holding.CurrencyCode);
                    if (cachedMetadata.TryGetValue(cacheKey, out var cached)
                        && (utcNow - cached.LastUpdatedUtc) < GetCacheTtl(holding.AssetType))
                    {
                        return (holding, (MarketAssetSnapshot?)null, SkippedByTtl: true, Failed: false);
                    }
                }

                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var snapshot = await _provider.FetchAssetSnapshotAsync(holding, effectiveRates, historyDays: 365, cancellationToken).ConfigureAwait(false);
                    if (snapshot is null || snapshot.Quote.Price <= 0m)
                        return (holding, (MarketAssetSnapshot?)null, SkippedByTtl: false, Failed: holding.AssetType != InvestmentAssetType.FixedIncome);

                    return (holding, snapshot, SkippedByTtl: false, Failed: false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or XmlException)
                {
                    return (holding, (MarketAssetSnapshot?)null, SkippedByTtl: false, Failed: true);
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            foreach (var (holding, snapshot, skippedByTtl, failed) in results)
            {
                if (snapshot is not null && snapshot.Quote.Price > 0m)
                {
                    priceUpdates[holding.Id] = snapshot.Quote.Price;
                    snapshotUpdates.Add((holding.AssetType, snapshot));
                }
                else
                {
                    skippedCount++;
                    if (failed && !skippedByTtl && !failedSymbols.Contains(holding.Symbol, StringComparer.OrdinalIgnoreCase))
                        failedSymbols.Add(holding.Symbol);
                }
            }
        }

        // Zero data loss: only overwrite DB prices/cache when valid (> 0) snapshots returned
        var updatedHoldingsCount = priceUpdates.Count > 0
            ? _investmentStore.UpdateCurrentPricesBatch(priceUpdates)
            : 0;

        if (snapshotUpdates.Count > 0)
            _historyStore.UpsertSnapshotBatch(snapshotUpdates);

        if (failedSymbols.Count > 0)
            warnings.Add($"Güncellenemeyen varlıklar (mevcut fiyat korundu): {string.Join(", ", failedSymbols)}");

        if (holdings.Count > 0 && updatedHoldingsCount == 0 && failedSymbols.Count > 0)
            usedOfflineFallback = true;

        if (holdings.Count > 0)
            RecordDailyPortfolioSnapshot(DateTime.Today, baseCurrency);

        return new MarketRefreshResult(
            updatedHoldingsCount,
            skippedCount,
            updatedRatesCount,
            warnings,
            DateTime.UtcNow,
            usedOfflineFallback,
            failedSymbols);
    }

    internal async Task<MarketAssetSnapshot?> RefreshSingleHoldingAsync(
        int holdingId,
        CancellationToken cancellationToken = default)
    {
        var holding = _investmentStore.Load().FirstOrDefault(h => h.Id == holdingId);
        if (holding is null)
            return null;

        var rates = _exchangeRateStore.LoadAll();
        if (rates.Count == 0
            || holding.AssetType is InvestmentAssetType.GoldCommodity or InvestmentAssetType.Currency or InvestmentAssetType.Crypto)
        {
            try
            {
                var fetchedRates = await _provider.FetchExchangeRatesAsync(["USD", "EUR", "GBP"], "TRY", cancellationToken).ConfigureAwait(false);
                if (fetchedRates.Count > 0)
                {
                    _exchangeRateStore.UpsertRates(fetchedRates);
                    rates = _exchangeRateStore.LoadAll();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Preserve cached FX rates
            }
        }

        try
        {
            var snapshot = await _provider.FetchAssetSnapshotAsync(holding, rates, historyDays: 365, cancellationToken).ConfigureAwait(false);
            if (snapshot is null || snapshot.Quote.Price <= 0m)
                return null;

            _investmentStore.UpdateCurrentPrice(holding.Id, snapshot.Quote.Price);
            _historyStore.UpsertSnapshotBatch([(holding.AssetType, snapshot)]);
            RecordDailyPortfolioSnapshot(DateTime.Today);
            return snapshot;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or XmlException)
        {
            return null;
        }
    }

    internal async Task<MarketAssetSnapshot?> LookupSymbolAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        CancellationToken cancellationToken = default)
    {
        var rates = _exchangeRateStore.LoadAll();
        if (rates.Count == 0
            || assetType is InvestmentAssetType.GoldCommodity or InvestmentAssetType.Currency or InvestmentAssetType.Crypto)
        {
            try
            {
                var fetchedRates = await _provider.FetchExchangeRatesAsync(["USD", "EUR", "GBP"], "TRY", cancellationToken).ConfigureAwait(false);
                if (fetchedRates.Count > 0)
                {
                    _exchangeRateStore.UpsertRates(fetchedRates);
                    rates = _exchangeRateStore.LoadAll();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Keep cached rates if offline
            }
        }

        try
        {
            return await _provider.LookupSymbolAsync(symbol, assetType, currencyCode, rates, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or XmlException)
        {
            return null;
        }
    }

    internal async Task<MarketAssetSnapshot?> FetchIntradayHistoryAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        CancellationToken cancellationToken = default)
    {
        var rates = _exchangeRateStore.LoadAll();
        if (rates.Count == 0
            || assetType is InvestmentAssetType.GoldCommodity or InvestmentAssetType.Currency or InvestmentAssetType.Crypto)
        {
            try
            {
                var fetchedRates = await _provider.FetchExchangeRatesAsync(["USD", "EUR", "GBP"], "TRY", cancellationToken).ConfigureAwait(false);
                if (fetchedRates.Count > 0)
                {
                    _exchangeRateStore.UpsertRates(fetchedRates);
                    rates = _exchangeRateStore.LoadAll();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Preserve cached FX rates
            }
        }

        try
        {
            var snap = await _provider.FetchIntradaySnapshotAsync(symbol, assetType, currencyCode, rates, cancellationToken).ConfigureAwait(false);
            if (snap is { Quote.Price: > 0m })
                return snap;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or XmlException)
        {
            // Fall back to cached daily history below
        }

        var cachedHistory = _historyStore.LoadHistory(symbol, assetType, currencyCode, days: 30);
        var quoteMeta = _historyStore.LoadAllQuoteMetadata()
            .TryGetValue(MarketPriceHistoryStore.BuildAssetKey(symbol, assetType, currencyCode), out var cachedMeta)
            ? cachedMeta
            : null;
        if (cachedHistory.Count > 0)
        {
            var latestClose = cachedHistory[^1].ClosePrice;
            var fallbackQuote = new MarketPriceQuote(
                symbol.Trim().ToUpperInvariant(),
                currencyCode,
                quoteMeta?.Price ?? latestClose,
                quoteMeta?.SourceName ?? "Önbellek",
                quoteMeta?.LastUpdatedUtc ?? DateTime.UtcNow,
                quoteMeta?.PreviousClose,
                quoteMeta?.DailyChangePercent,
                quoteMeta?.DelayBadge ?? "Önbellek",
                quoteMeta?.ResolvedName);
            return new MarketAssetSnapshot(fallbackQuote, cachedHistory, HasOhlc: assetType != InvestmentAssetType.Fund, IsIntraday: false);
        }

        return null;
    }

    internal async Task<MarketRefreshResult> RefreshWatchlistAsync(
        CancellationToken cancellationToken = default,
        bool forceRefresh = true)
    {
        var baseResult = await RefreshPortfolioAndRatesAsync(cancellationToken, forceRefresh).ConfigureAwait(false);
        var watchlist = new WatchlistStore(_database, _workspaceId).Load();
        if (watchlist.Count == 0)
            return baseResult;

        var existingHoldings = _investmentStore.Load();
        var alreadyRefreshedKeys = new HashSet<string>(
            existingHoldings.Select(h => MarketPriceHistoryStore.BuildAssetKey(h.Symbol, h.AssetType, h.CurrencyCode)),
            StringComparer.OrdinalIgnoreCase);

        var extraWatchlist = watchlist
            .Where(w => !alreadyRefreshedKeys.Contains(MarketPriceHistoryStore.BuildAssetKey(w.Symbol, w.AssetType, w.CurrencyCode)))
            .ToList();

        if (!forceRefresh && extraWatchlist.Count > 0)
        {
            var cachedMetadata = _historyStore.LoadAllQuoteMetadata();
            var sparklines = _historyStore.LoadRecentSparklines(
                extraWatchlist.Select(w => (w.Symbol, w.AssetType, w.CurrencyCode)),
                days: 30);
            var utcNow = DateTime.UtcNow;

            extraWatchlist = extraWatchlist
                .Where(w =>
                {
                    var cacheKey = MarketPriceHistoryStore.BuildAssetKey(w.Symbol, w.AssetType, w.CurrencyCode);
                    var hasFreshQuote = cachedMetadata.TryGetValue(cacheKey, out var cached)
                        && cached.Price > 0m
                        && (utcNow - cached.LastUpdatedUtc) < GetCacheTtl(w.AssetType);
                    var hasSparkline = sparklines.TryGetValue(cacheKey, out var sp) && sp.Count >= 2;
                    return !(hasFreshQuote && hasSparkline);
                })
                .ToList();
        }

        if (extraWatchlist.Count == 0)
            return baseResult;

        var effectiveRates = _exchangeRateStore.LoadAll();
        var snapshots = new List<(InvestmentAssetType AssetType, MarketAssetSnapshot Snapshot)>();
        var failed = new List<string>(baseResult.FailedSymbols ?? []);
        var updatedExtra = 0;

        using var gate = new SemaphoreSlim(4);
        var tasks = extraWatchlist.Select(async item =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var snap = await _provider.LookupSymbolAsync(item.Symbol, item.AssetType, item.CurrencyCode, effectiveRates, cancellationToken).ConfigureAwait(false);
                if (snap is { Quote.Price: > 0m })
                {
                    var fullSnap = snap.History.Count <= 35
                        ? await _provider.FetchAssetSnapshotAsync(
                            new InvestmentHolding(0, _workspaceId, item.Symbol, item.Name, item.AssetType, 1m, 0m, 0m, item.CurrencyCode, DateTime.Today, "", DateTime.UtcNow),
                            effectiveRates,
                            historyDays: 365,
                            cancellationToken).ConfigureAwait(false) ?? snap
                        : snap;
                    return (item, Snapshot: (MarketAssetSnapshot?)fullSnap);
                }
                return (item, Snapshot: (MarketAssetSnapshot?)null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return (item, Snapshot: (MarketAssetSnapshot?)null);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var (item, snap) in results)
        {
            if (snap is { Quote.Price: > 0m })
            {
                snapshots.Add((item.AssetType, snap));
                updatedExtra++;
            }
            else if (item.AssetType != InvestmentAssetType.FixedIncome && !failed.Contains(item.Symbol, StringComparer.OrdinalIgnoreCase))
            {
                failed.Add(item.Symbol);
            }
        }

        if (snapshots.Count > 0)
            _historyStore.UpsertSnapshotBatch(snapshots);

        return baseResult with
        {
            UpdatedHoldingsCount = baseResult.UpdatedHoldingsCount + updatedExtra,
            FailedSymbols = failed,
            RefreshedAtUtc = DateTime.UtcNow
        };
    }

    internal PortfolioBaseValuation EvaluatePortfolioInBaseCurrency(
        IReadOnlyList<InvestmentHolding> holdings,
        IReadOnlyList<InvestmentTransaction> transactions,
        IReadOnlyList<ExchangeRateQuote> rates,
        string? baseCurrencyOverride = null)
    {
        ArgumentNullException.ThrowIfNull(holdings);
        ArgumentNullException.ThrowIfNull(transactions);
        ArgumentNullException.ThrowIfNull(rates);

        var target = NormalizeCurrencyCode(baseCurrencyOverride ?? _preferenceStore.Load().BaseCurrency);
        var convertedCurrencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingCurrencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime? oldestRate = null;

        var totalMarketValue = 0m;
        var totalCost = 0m;
        foreach (var holding in holdings)
        {
            var code = NormalizeCurrencyCode(holding.CurrencyCode);
            if (CurrencyConversionService.TryConvert(holding.MarketValue, code, target, rates, out var convertedValue, out var valueTs)
                && CurrencyConversionService.TryConvert(holding.TotalCost, code, target, rates, out var convertedCost, out _))
            {
                totalMarketValue += convertedValue;
                totalCost += convertedCost;
                convertedCurrencies.Add(code);
                TrackOldest(valueTs, ref oldestRate);
            }
            else if (code.Length == 3)
            {
                missingCurrencies.Add(code);
            }
        }

        var realizedProfitLoss = 0m;
        var totalDividends = 0m;
        foreach (var tx in transactions.Where(t => t.IsActive))
        {
            var code = NormalizeCurrencyCode(tx.CurrencyCode);
            if (tx.TransactionType == InvestmentTransactionType.Sell)
            {
                if (CurrencyConversionService.TryConvert(tx.RealizedProfitLoss, code, target, rates, out var convertedPl, out var ts))
                {
                    realizedProfitLoss += convertedPl;
                    convertedCurrencies.Add(code);
                    TrackOldest(ts, ref oldestRate);
                }
                else if (code.Length == 3)
                {
                    missingCurrencies.Add(code);
                }
            }
            else if (tx.TransactionType == InvestmentTransactionType.Dividend)
            {
                if (CurrencyConversionService.TryConvert(tx.TotalAmount, code, target, rates, out var convertedDiv, out var ts))
                {
                    totalDividends += convertedDiv;
                    convertedCurrencies.Add(code);
                    TrackOldest(ts, ref oldestRate);
                }
                else if (code.Length == 3)
                {
                    missingCurrencies.Add(code);
                }
            }
        }

        var unrealizedPl = totalMarketValue - totalCost;
        var totalNetReturn = unrealizedPl + realizedProfitLoss + totalDividends;
        var unrealizedReturnPct = totalCost > 0m ? (unrealizedPl / totalCost) * 100m : 0m;
        var totalReturnPct = totalCost > 0m ? (totalNetReturn / totalCost) * 100m : 0m;

        return new PortfolioBaseValuation(
            target,
            decimal.Round(totalMarketValue, 2),
            decimal.Round(totalCost, 2),
            decimal.Round(unrealizedPl, 2),
            decimal.Round(realizedProfitLoss, 2),
            decimal.Round(totalDividends, 2),
            decimal.Round(totalNetReturn, 2),
            decimal.Round(unrealizedReturnPct, 2),
            decimal.Round(totalReturnPct, 2),
            holdings.Count,
            convertedCurrencies.Count,
            missingCurrencies.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
            oldestRate);
    }

    internal PortfolioSnapshot RecordDailyPortfolioSnapshot(DateTime? snapshotDate = null, string? baseCurrencyOverride = null)
    {
        var holdings = _investmentStore.Load();
        var transactions = _investmentTransactionStore.Load();
        var rates = _exchangeRateStore.LoadAll();
        var valuation = EvaluatePortfolioInBaseCurrency(holdings, transactions, rates, baseCurrencyOverride);

        var snapshot = new PortfolioSnapshot(
            _workspaceId,
            (snapshotDate ?? DateTime.Today).Date,
            valuation.BaseCurrency,
            valuation.TotalMarketValue,
            valuation.TotalCost,
            valuation.UnrealizedProfitLoss,
            valuation.RealizedProfitLoss,
            valuation.TotalDividends,
            DateTime.UtcNow);

        _snapshotStore.UpsertSnapshot(snapshot);
        return snapshot;
    }

    private static string NormalizeCurrencyCode(string? code)
    {
        var normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        return normalized.Length == 3 && normalized.All(char.IsAsciiLetter) ? normalized : "TRY";
    }

    private static void TrackOldest(DateTime? candidate, ref DateTime? oldest)
    {
        if (candidate.HasValue && (oldest is null || candidate.Value < oldest.Value))
            oldest = candidate.Value;
    }
}
