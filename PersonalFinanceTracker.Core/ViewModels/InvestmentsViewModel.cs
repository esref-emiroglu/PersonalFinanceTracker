using System.Globalization;
using System.IO;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed class InvestmentsViewModel : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;

    private IReadOnlyList<InvestmentHolding> _allHoldings = [];
    private IReadOnlyList<InvestmentHolding> _filteredHoldings = [];
    private IReadOnlyList<InvestmentTransaction> _transactions = [];
    private IReadOnlyList<ExchangeRateQuote> _exchangeRates = [];
    private IReadOnlyList<string> _availableCurrencies = [];
    private IReadOnlyList<CurrencyRealizedSummary> _realizedProfitByCurrency = [];
    private IReadOnlyList<PortfolioSnapshot> _portfolioHistory = [];
    private IReadOnlyList<TargetAllocationEntry> _targetAllocations = PortfolioStrategyClasses.DefaultTargets;
    private IReadOnlyList<FinancialAccount> _accounts = [];
    private IReadOnlyList<WatchlistItem> _watchlistItems = [];
    private IReadOnlyDictionary<string, MarketQuoteMetadata> _quoteMetadataByKey = new Dictionary<string, MarketQuoteMetadata>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, IReadOnlyList<MarketPricePoint>> _sparklinesByKey = new Dictionary<string, IReadOnlyList<MarketPricePoint>>(StringComparer.OrdinalIgnoreCase);
    private InvestmentHolding? _selectedHolding;
    private int _selectedChartDays = 90;
    private IReadOnlyList<MarketPricePoint> _selectedHoldingHistory = [];
    private MarketQuoteMetadata? _selectedHoldingQuote;
    private DateTime? _lastMarketRefreshUtc;
    private IReadOnlyList<string> _lastFailedSymbols = [];
    private int _marketAutoRefreshMinutes;
    private RebalancePlan? _rebalancePlan;
    private FxAttributionSummary? _fxAttribution;
    private BenchmarkComparisonSummary? _benchmarkSummary;
    private decimal _additionalCashAmount;
    private decimal _benchmarkInflationPercent = 25m;
    private decimal _usdTryBenchmarkPercent = 12m;
    private decimal _goldBenchmarkPercent = 22m;
    private PortfolioSummary _activePortfolioSummary = PortfolioAnalyticsService.Calculate([]);
    private PortfolioBaseValuation _baseValuation = new("TRY", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0, [], null);

    private InvestmentAssetType? _selectedAssetType;
    private string? _selectedCurrency;
    private string _searchText = string.Empty;
    private string _sortKey = "value";
    private bool _isRefreshingPrices;
    private string _statusMessage = string.Empty;
    private string? _loadErrorMessage;

    internal InvestmentsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        RefreshCommand = new RelayCommand(Refresh);
        RefreshMarketDataCommand = new AsyncRelayCommand(() => RefreshMarketDataAsync());
        RecalculateStrategyCommand = new RelayCommand(RecalculateStrategy);
        SaveTargetAllocationsCommand = new RelayCommand<IReadOnlyList<TargetAllocationEntry>>(targets =>
        {
            if (targets is not null)
                SaveTargetAllocations(targets);
        });
    }

    public event Action? RecordsChanged;

    public IReadOnlyList<InvestmentHolding> AllHoldings => _allHoldings;
    public IReadOnlyList<InvestmentHolding> FilteredHoldings => _filteredHoldings;
    public IReadOnlyList<InvestmentTransaction> Transactions => _transactions;
    public IReadOnlyList<ExchangeRateQuote> ExchangeRates => _exchangeRates;
    public IReadOnlyList<string> AvailableCurrencies => _availableCurrencies;
    public IReadOnlyList<CurrencyRealizedSummary> RealizedProfitByCurrency => _realizedProfitByCurrency;
    public IReadOnlyList<PortfolioSnapshot> PortfolioHistory => _portfolioHistory;
    public IReadOnlyList<TargetAllocationEntry> TargetAllocations => _targetAllocations;
    public RebalancePlan? RebalancePlan => _rebalancePlan;
    public FxAttributionSummary? FxAttribution => _fxAttribution;
    public BenchmarkComparisonSummary? BenchmarkSummary => _benchmarkSummary;
    public PortfolioSummary ActivePortfolioSummary => _activePortfolioSummary;
    public PortfolioBaseValuation BaseValuation => _baseValuation;
    public string BaseCurrency => _baseValuation.BaseCurrency;
    public IReadOnlyDictionary<string, MarketQuoteMetadata> QuoteMetadataByKey => _quoteMetadataByKey;
    public IReadOnlyDictionary<string, IReadOnlyList<MarketPricePoint>> SparklinesByKey => _sparklinesByKey;
    public IReadOnlyList<WatchlistItem> WatchlistItems => _watchlistItems;
    public InvestmentHolding? SelectedHolding => _selectedHolding;
    public int SelectedChartDays => _selectedChartDays;
    public IReadOnlyList<MarketPricePoint> SelectedHoldingHistory => _selectedHoldingHistory;
    public MarketQuoteMetadata? SelectedHoldingQuote => _selectedHoldingQuote;
    public DateTime? LastMarketRefreshUtc => _lastMarketRefreshUtc;
    public IReadOnlyList<string> LastFailedSymbols => _lastFailedSymbols;
    public int MarketAutoRefreshMinutes => _marketAutoRefreshMinutes;

    public decimal AdditionalCashAmount
    {
        get => _additionalCashAmount;
        set
        {
            var clamped = Math.Max(0m, value);
            if (SetProperty(ref _additionalCashAmount, clamped))
                RecalculateStrategy();
        }
    }

    public decimal BenchmarkInflationPercent
    {
        get => _benchmarkInflationPercent;
        set
        {
            if (SetProperty(ref _benchmarkInflationPercent, value))
                RecalculateStrategy();
        }
    }

    public decimal UsdTryBenchmarkPercent
    {
        get => _usdTryBenchmarkPercent;
        set
        {
            if (SetProperty(ref _usdTryBenchmarkPercent, value))
                RecalculateStrategy();
        }
    }

    public decimal GoldBenchmarkPercent
    {
        get => _goldBenchmarkPercent;
        set
        {
            if (SetProperty(ref _goldBenchmarkPercent, value))
                RecalculateStrategy();
        }
    }

    public InvestmentAssetType? SelectedAssetType
    {
        get => _selectedAssetType;
        set
        {
            if (SetProperty(ref _selectedAssetType, value))
                ApplyFilters();
        }
    }

    public string? SelectedCurrency
    {
        get => _selectedCurrency;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
            if (SetProperty(ref _selectedCurrency, normalized))
            {
                RecomputeSummary();
                ApplyFilters();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _searchText, normalized))
                ApplyFilters();
        }
    }

    public string SortKey
    {
        get => _sortKey;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? "value" : value;
            if (SetProperty(ref _sortKey, normalized))
                ApplyFilters();
        }
    }

    public bool IsRefreshingPrices
    {
        get => _isRefreshingPrices;
        private set
        {
            if (SetProperty(ref _isRefreshingPrices, value))
                RefreshMarketDataCommand.RaiseCanExecuteChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string? LoadErrorMessage
    {
        get => _loadErrorMessage;
        private set => SetProperty(ref _loadErrorMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public AsyncRelayCommand RefreshMarketDataCommand { get; }
    public ICommand RecalculateStrategyCommand { get; }
    public RelayCommand<IReadOnlyList<TargetAllocationEntry>> SaveTargetAllocationsCommand { get; }

    public void Refresh()
    {
        LoadErrorMessage = null;
        try
        {
            _allHoldings = _services.CreateInvestmentStore().Load();
            _transactions = _services.CreateInvestmentTransactionStore().Load();
            _exchangeRates = _services.CreateExchangeRateStore().LoadAll();
            _portfolioHistory = _services.CreatePortfolioSnapshotStore().LoadHistory(60);
            _accounts = _services.Database.SupportsAccountsSchema()
                ? _services.CreateAccountStore().Load(includeArchived: false)
                : [];
            _targetAllocations = _services.CreateTargetAllocationStore().LoadTargets();
            _watchlistItems = File.Exists(_services.Database.PathName)
                ? _services.CreateWatchlistStore().EnsureDefaultsIfEmpty()
                : [];

            var historyStore = _services.CreateMarketPriceHistoryStore();
            _quoteMetadataByKey = historyStore.LoadAllQuoteMetadata();
            var sparkKeys = _allHoldings
                .Select(h => (h.Symbol, h.AssetType, h.CurrencyCode))
                .Concat(_watchlistItems.Select(w => (w.Symbol, w.AssetType, w.CurrencyCode)));
            _sparklinesByKey = historyStore.LoadRecentSparklines(sparkKeys, days: 30);
            _marketAutoRefreshMinutes = _services.AppPreferenceStore.Load().MarketAutoRefreshMinutes;
            if (_quoteMetadataByKey.Count > 0)
                _lastMarketRefreshUtc = _quoteMetadataByKey.Values.Max(q => q.LastUpdatedUtc);

            _availableCurrencies = PortfolioAnalyticsService.Calculate(_allHoldings).Currencies;
            if (_selectedCurrency is not null && !_availableCurrencies.Contains(_selectedCurrency, StringComparer.OrdinalIgnoreCase))
                _selectedCurrency = null;

            if (_selectedHolding is not null)
            {
                var refreshedSelected = _allHoldings.FirstOrDefault(h => h.Id == _selectedHolding.Id);
                SelectHolding(refreshedSelected);
            }

            RecomputeSummary();
            RecalculateStrategy();
            ApplyFilters();

            StatusMessage = _allHoldings.Count == 0
                ? "Seçili çalışma alanında yatırım kaydı bulunmuyor."
                : "Portföy değerlemeleri kayıtlı güncel birim fiyatlara göre hesaplanır.";

            OnPropertyChanged(nameof(AllHoldings));
            OnPropertyChanged(nameof(WatchlistItems));
            OnPropertyChanged(nameof(Transactions));
            OnPropertyChanged(nameof(ExchangeRates));
            OnPropertyChanged(nameof(PortfolioHistory));
            OnPropertyChanged(nameof(TargetAllocations));
            OnPropertyChanged(nameof(AvailableCurrencies));
            OnPropertyChanged(nameof(SelectedCurrency));
            OnPropertyChanged(nameof(QuoteMetadataByKey));
            OnPropertyChanged(nameof(SparklinesByKey));
            OnPropertyChanged(nameof(LastMarketRefreshUtc));
            OnPropertyChanged(nameof(MarketAutoRefreshMinutes));
        }
        catch (Exception ex)
        {
            _allHoldings = [];
            _filteredHoldings = [];
            _transactions = [];
            _exchangeRates = [];
            _portfolioHistory = [];
            _accounts = [];
            _watchlistItems = [];
            _quoteMetadataByKey = new Dictionary<string, MarketQuoteMetadata>(StringComparer.OrdinalIgnoreCase);
            _sparklinesByKey = new Dictionary<string, IReadOnlyList<MarketPricePoint>>(StringComparer.OrdinalIgnoreCase);
            _selectedHolding = null;
            _selectedHoldingHistory = [];
            _selectedHoldingQuote = null;
            _rebalancePlan = null;
            _fxAttribution = null;
            _benchmarkSummary = null;
            _availableCurrencies = [];
            _realizedProfitByCurrency = [];
            _activePortfolioSummary = PortfolioAnalyticsService.Calculate([]);
            _baseValuation = new("TRY", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0, [], null);
            LoadErrorMessage = ex is FileNotFoundException
                ? ex.Message
                : $"Veriler okunurken hata oluştu: {ex.Message}";
            StatusMessage = LoadErrorMessage;

            OnPropertyChanged(nameof(AllHoldings));
            OnPropertyChanged(nameof(FilteredHoldings));
            OnPropertyChanged(nameof(Transactions));
            OnPropertyChanged(nameof(ExchangeRates));
            OnPropertyChanged(nameof(PortfolioHistory));
            OnPropertyChanged(nameof(TargetAllocations));
            OnPropertyChanged(nameof(RebalancePlan));
            OnPropertyChanged(nameof(FxAttribution));
            OnPropertyChanged(nameof(BenchmarkSummary));
            OnPropertyChanged(nameof(AvailableCurrencies));
            OnPropertyChanged(nameof(RealizedProfitByCurrency));
            OnPropertyChanged(nameof(ActivePortfolioSummary));
            OnPropertyChanged(nameof(BaseValuation));
            OnPropertyChanged(nameof(BaseCurrency));
        }
    }

    public void SaveTargetAllocations(IReadOnlyList<TargetAllocationEntry> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _services.CreateTargetAllocationStore().SaveTargets(targets);
        _targetAllocations = _services.CreateTargetAllocationStore().LoadTargets();
        RecalculateStrategy();
        OnPropertyChanged(nameof(TargetAllocations));
        StatusMessage = "Hedef varlık dağılımı stratejisi kaydedildi ve dengeleme yeniden hesaplandı.";
        RecordsChanged?.Invoke();
    }

    public void RecalculateStrategy()
    {
        var baseCurrency = _baseValuation.BaseCurrency;
        var strategyService = _services.PortfolioStrategyService;
        _rebalancePlan = strategyService.BuildRebalancePlan(
            _allHoldings,
            _accounts,
            _exchangeRates,
            _targetAllocations,
            baseCurrency,
            _additionalCashAmount);
        _fxAttribution = strategyService.CalculateFxAttribution(_allHoldings, _exchangeRates, baseCurrency);
        _benchmarkSummary = strategyService.CompareBenchmarks(
            baseCurrency,
            _baseValuation.TotalReturnPercent,
            _usdTryBenchmarkPercent,
            _goldBenchmarkPercent,
            _benchmarkInflationPercent);

        OnPropertyChanged(nameof(RebalancePlan));
        OnPropertyChanged(nameof(FxAttribution));
        OnPropertyChanged(nameof(BenchmarkSummary));
    }

    public void ApplyFilters()
    {
        var query = _searchText.Trim();
        var items = _allHoldings.Where(holding =>
            (_selectedAssetType is null || holding.AssetType == _selectedAssetType.Value)
            && (_selectedCurrency is null || holding.CurrencyCode.Equals(_selectedCurrency, StringComparison.OrdinalIgnoreCase))
            && (query.Length == 0
                || holding.Symbol.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || holding.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)));

        items = _sortKey switch
        {
            "profit" => items.OrderByDescending(h => h.ProfitLoss),
            "return" => items.OrderByDescending(h => h.ReturnPercent),
            "symbol" => items.OrderBy(h => h.Symbol, StringComparer.CurrentCultureIgnoreCase),
            _ => items.OrderByDescending(h => h.MarketValue)
        };

        _filteredHoldings = items.ToList();
        OnPropertyChanged(nameof(FilteredHoldings));
    }

    public int RecordInvestmentTransaction(InvestmentTransactionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = _services.CreateInvestmentTransactionStore().Record(input);
        _services.CreateMarketDataService().RecordDailyPortfolioSnapshot();
        Refresh();
        RecordsChanged?.Invoke();
        return id;
    }

    public PortfolioSnapshot? RecordPortfolioSnapshot()
    {
        var snapshot = _services.CreateMarketDataService().RecordDailyPortfolioSnapshot();
        _portfolioHistory = _services.CreatePortfolioSnapshotStore().LoadHistory(60);
        OnPropertyChanged(nameof(PortfolioHistory));
        return snapshot;
    }

    public MarketQuoteMetadata? TryGetQuoteMetadata(InvestmentHolding holding)
    {
        ArgumentNullException.ThrowIfNull(holding);
        return TryGetQuoteMetadata(holding.Symbol, holding.AssetType, holding.CurrencyCode);
    }

    public MarketQuoteMetadata? TryGetQuoteMetadata(string symbol, InvestmentAssetType assetType, string currencyCode)
    {
        var key = MarketPriceHistoryStore.BuildAssetKey(symbol, assetType, currencyCode);
        return _quoteMetadataByKey.TryGetValue(key, out var quote) ? quote : null;
    }

    public IReadOnlyList<MarketPricePoint> TryGetSparkline(InvestmentHolding holding)
    {
        ArgumentNullException.ThrowIfNull(holding);
        return TryGetSparkline(holding.Symbol, holding.AssetType, holding.CurrencyCode);
    }

    public IReadOnlyList<MarketPricePoint> TryGetSparkline(string symbol, InvestmentAssetType assetType, string currencyCode)
    {
        var key = MarketPriceHistoryStore.BuildAssetKey(symbol, assetType, currencyCode);
        return _sparklinesByKey.TryGetValue(key, out var points) ? points : [];
    }

    public int AddWatchlistItem(WatchlistItemInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = _services.CreateWatchlistStore().Add(input);
        ReloadWatchlistOnly(refreshSparklines: true);
        StatusMessage = $"{input.Symbol.Trim().ToUpperInvariant()} takip listesine eklendi.";
        return id;
    }

    public bool RemoveWatchlistItem(int id)
    {
        var removed = _services.CreateWatchlistStore().Remove(id);
        if (removed)
        {
            ReloadWatchlistOnly(refreshSparklines: false);
            StatusMessage = "Sembol takip listesinden çıkarıldı.";
        }
        return removed;
    }

    public bool RemoveWatchlistSymbol(string symbol, InvestmentAssetType assetType)
    {
        var removed = _services.CreateWatchlistStore().RemoveBySymbol(symbol, assetType) > 0;
        if (removed)
        {
            ReloadWatchlistOnly(refreshSparklines: false);
            StatusMessage = $"{symbol.Trim().ToUpperInvariant()} takip listesinden çıkarıldı.";
        }
        return removed;
    }

    private void ReloadWatchlistOnly(bool refreshSparklines)
    {
        _watchlistItems = File.Exists(_services.Database.PathName)
            ? _services.CreateWatchlistStore().Load()
            : [];
        if (refreshSparklines && File.Exists(_services.Database.PathName))
        {
            var historyStore = _services.CreateMarketPriceHistoryStore();
            var sparkKeys = _allHoldings
                .Select(h => (h.Symbol, h.AssetType, h.CurrencyCode))
                .Concat(_watchlistItems.Select(w => (w.Symbol, w.AssetType, w.CurrencyCode)));
            _sparklinesByKey = historyStore.LoadRecentSparklines(sparkKeys, days: 30);
            OnPropertyChanged(nameof(SparklinesByKey));
        }
        OnPropertyChanged(nameof(WatchlistItems));
    }

    public bool TryGetCachedChartSeries(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        string rangeKey,
        out MarketAssetSnapshot? snapshot)
    {
        var cleanSymbol = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        var cleanRange = (rangeKey ?? "3A").Trim().ToUpperInvariant();
        return _services.ChartSeriesCache.TryGet(cleanSymbol, assetType, currencyCode, cleanRange, out snapshot);
    }

    public Task<MarketAssetSnapshot?> LoadChartSeriesAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        string rangeKey,
        CancellationToken cancellationToken = default)
        => LoadChartSeriesAsync(symbol, assetType, currencyCode, rangeKey, bypassCache: false, cancellationToken);

    public async Task<MarketAssetSnapshot?> LoadChartSeriesAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        string rangeKey,
        bool bypassCache,
        CancellationToken cancellationToken = default)
    {
        var normalizedKey = (rangeKey ?? "3A").Trim().ToUpperInvariant();
        var cleanSymbol = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        if (cleanSymbol.Length == 0)
            return null;

        if (!bypassCache && _services.ChartSeriesCache.TryGet(cleanSymbol, assetType, currencyCode, normalizedKey, out var memCached))
            return memCached;

        // TEFAS funds are priced once daily — widen 1G/1H to 30-day daily history and skip intraday endpoints
        if (normalizedKey == "1G" && assetType != InvestmentAssetType.Fund)
        {
            var intraday = await _services.CreateMarketDataService()
                .FetchIntradayHistoryAsync(cleanSymbol, assetType, currencyCode, cancellationToken);
            if (intraday is not null)
            {
                if (intraday.Quote.Price > 0m)
                    CacheSnapshotInMemory(assetType, intraday);
                _services.ChartSeriesCache.Set(cleanSymbol, assetType, currencyCode, normalizedKey, intraday);
                return intraday;
            }
        }

        var days = normalizedKey switch
        {
            "1G" => assetType == InvestmentAssetType.Fund ? 30 : 7,
            "1H" => assetType == InvestmentAssetType.Fund ? 30 : 7,
            "1A" => 30,
            "3A" => 90,
            _ => 365
        };

        if (!bypassCache)
        {
            var cached = _services.CreateMarketPriceHistoryStore().LoadHistory(cleanSymbol, assetType, currencyCode, days);
            var quoteMeta = TryGetQuoteMetadata(cleanSymbol, assetType, currencyCode);
            if (cached.Count >= 2)
            {
                var quote = new MarketPriceQuote(
                    cleanSymbol,
                    currencyCode,
                    quoteMeta?.Price ?? cached[^1].ClosePrice,
                    quoteMeta?.SourceName ?? "Önbellek",
                    quoteMeta?.LastUpdatedUtc ?? DateTime.UtcNow,
                    quoteMeta?.PreviousClose,
                    quoteMeta?.DailyChangePercent,
                    quoteMeta?.DelayBadge ?? "Kayıtlı",
                    quoteMeta?.ResolvedName);
                var dbSnap = new MarketAssetSnapshot(quote, cached, HasOhlc: assetType != InvestmentAssetType.Fund, IsIntraday: false);
                _services.ChartSeriesCache.Set(cleanSymbol, assetType, currencyCode, normalizedKey, dbSnap);
                return dbSnap;
            }
        }

        // Cache miss or forced refresh -> query live provider once and persist
        var live = await _services.CreateMarketDataService().LookupSymbolAsync(cleanSymbol, assetType, currencyCode, cancellationToken);
        if (live is { Quote.Price: > 0m })
        {
            _services.CreateMarketPriceHistoryStore().UpsertSnapshotBatch([(assetType, live)]);
            CacheSnapshotInMemory(assetType, live);

            var cutoff = DateTime.Today.AddDays(-days);
            var sliced = live.History.Where(p => p.Date.Date >= cutoff).ToList();
            var rangedHistory = sliced.Count >= 2 ? sliced : live.History;
            var rangedSnap = new MarketAssetSnapshot(live.Quote, rangedHistory, live.HasOhlc, live.IsIntraday);
            _services.ChartSeriesCache.Set(cleanSymbol, assetType, currencyCode, normalizedKey, rangedSnap);
            return rangedSnap;
        }

        return null;
    }

    private void CacheSnapshotInMemory(InvestmentAssetType assetType, MarketAssetSnapshot snapshot)
    {
        var q = snapshot.Quote;
        var key = MarketPriceHistoryStore.BuildAssetKey(q.Symbol, assetType, q.CurrencyCode);

        var updatedQuotes = new Dictionary<string, MarketQuoteMetadata>(_quoteMetadataByKey, StringComparer.OrdinalIgnoreCase)
        {
            [key] = new MarketQuoteMetadata(
                q.Symbol,
                assetType,
                q.CurrencyCode,
                q.Price,
                q.PreviousClose,
                q.DailyChangePercent,
                q.Source,
                q.DelayBadge,
                q.UpdatedAtUtc,
                q.ResolvedName)
        };
        _quoteMetadataByKey = updatedQuotes;
        OnPropertyChanged(nameof(QuoteMetadataByKey));

        if (!snapshot.IsIntraday && snapshot.History.Count >= 2)
        {
            var updatedSparks = new Dictionary<string, IReadOnlyList<MarketPricePoint>>(_sparklinesByKey, StringComparer.OrdinalIgnoreCase)
            {
                [key] = snapshot.History.Count > 30 ? snapshot.History.Skip(snapshot.History.Count - 30).ToList() : snapshot.History
            };
            _sparklinesByKey = updatedSparks;
            OnPropertyChanged(nameof(SparklinesByKey));
        }
    }

    public Task RefreshWatchlistAsync(CancellationToken cancellationToken = default)
        => RefreshWatchlistAsync(cancellationToken, forceRefresh: true);

    public async Task RefreshWatchlistAsync(CancellationToken cancellationToken, bool forceRefresh)
    {
        if (IsRefreshingPrices)
            return;

        IsRefreshingPrices = true;
        StatusMessage = "Portföy ve takip listesi güncelleniyor...";
        try
        {
            var result = await _services.CreateMarketDataService()
                .RefreshWatchlistAsync(cancellationToken, forceRefresh);
            if (forceRefresh)
                _services.ChartSeriesCache.Clear();
            _lastMarketRefreshUtc = result.RefreshedAtUtc;
            _lastFailedSymbols = result.FailedSymbols ?? [];
            Refresh();
            RecordsChanged?.Invoke();
            OnPropertyChanged(nameof(LastFailedSymbols));

            var localTime = result.RefreshedAtUtc.ToLocalTime().ToString("HH:mm", Turkish);
            StatusMessage = $"{result.UpdatedHoldingsCount} varlık fiyatı, {result.UpdatedRatesCount} döviz kuru güncellendi ({localTime}).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Takip listesi güncellenemedi (önbellek korundu): {ex.Message}";
        }
        finally
        {
            IsRefreshingPrices = false;
        }
    }

    public void SelectHolding(InvestmentHolding? holding)
    {
        _selectedHolding = holding;
        if (holding is null)
        {
            _selectedHoldingHistory = [];
            _selectedHoldingQuote = null;
        }
        else
        {
            _selectedHoldingQuote = TryGetQuoteMetadata(holding);
            _selectedHoldingHistory = _services.CreateMarketPriceHistoryStore()
                .LoadHistory(holding.Symbol, holding.AssetType, holding.CurrencyCode, _selectedChartDays);
        }

        OnPropertyChanged(nameof(SelectedHolding));
        OnPropertyChanged(nameof(SelectedHoldingQuote));
        OnPropertyChanged(nameof(SelectedHoldingHistory));
    }

    public void SetChartRangeDays(int days)
    {
        var normalized = days switch
        {
            <= 7 => 7,
            <= 30 => 30,
            <= 90 => 90,
            _ => 365
        };

        _selectedChartDays = normalized;
        if (_selectedHolding is not null)
        {
            _selectedHoldingHistory = _services.CreateMarketPriceHistoryStore()
                .LoadHistory(_selectedHolding.Symbol, _selectedHolding.AssetType, _selectedHolding.CurrencyCode, normalized);
        }
        else
        {
            _selectedHoldingHistory = [];
        }

        OnPropertyChanged(nameof(SelectedChartDays));
        OnPropertyChanged(nameof(SelectedHoldingHistory));
    }

    public void SetAutoRefreshMinutes(int minutes)
    {
        var normalized = minutes is 5 or 15 ? minutes : 0;
        var current = _services.AppPreferenceStore.Load();
        if (current.MarketAutoRefreshMinutes != normalized)
            _services.AppPreferenceStore.Save(current with { MarketAutoRefreshMinutes = normalized });

        _marketAutoRefreshMinutes = normalized;
        OnPropertyChanged(nameof(MarketAutoRefreshMinutes));
    }

    public Task<MarketAssetSnapshot?> LookupSymbolAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        CancellationToken cancellationToken = default)
        => _services.CreateMarketDataService().LookupSymbolAsync(symbol, assetType, currencyCode, cancellationToken);

    public async Task<MarketAssetSnapshot?> RefreshSingleHoldingAsync(int holdingId, CancellationToken cancellationToken = default)
    {
        if (IsRefreshingPrices)
            return null;

        IsRefreshingPrices = true;
        StatusMessage = "Seçili varlık fiyatı güncelleniyor...";
        try
        {
            var snapshot = await _services.CreateMarketDataService().RefreshSingleHoldingAsync(holdingId, cancellationToken);
            Refresh();
            RecordsChanged?.Invoke();

            if (snapshot is not null)
            {
                _services.ChartSeriesCache.InvalidateSymbol(snapshot.Quote.Symbol, _allHoldings.FirstOrDefault(h => h.Id == holdingId)?.AssetType ?? InvestmentAssetType.Stock, snapshot.Quote.CurrencyCode);
                _lastMarketRefreshUtc = snapshot.Quote.UpdatedAtUtc;
                OnPropertyChanged(nameof(LastMarketRefreshUtc));
                StatusMessage = $"{snapshot.Quote.Symbol} güncellendi ({snapshot.Quote.Source} · {snapshot.Quote.DelayBadge}).";
            }
            else
            {
                StatusMessage = "Varlık için canlı fiyat alınamadı; mevcut önbellek korundu.";
            }

            return snapshot;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Fiyat güncellenemedi (önbellek korundu): {ex.Message}";
            return null;
        }
        finally
        {
            IsRefreshingPrices = false;
        }
    }

    public Task RefreshMarketDataAsync(CancellationToken cancellationToken = default)
        => RefreshMarketDataAsync(cancellationToken, forceRefresh: true);

    public async Task RefreshMarketDataAsync(CancellationToken cancellationToken, bool forceRefresh)
    {
        if (IsRefreshingPrices)
            return;

        IsRefreshingPrices = true;
        StatusMessage = "Piyasa fiyatları ve döviz kurları güncelleniyor...";

        try
        {
            var result = await _services.CreateMarketDataService()
                .RefreshPortfolioAndRatesAsync(cancellationToken, forceRefresh);

            if (forceRefresh)
                _services.ChartSeriesCache.Clear();
            _lastMarketRefreshUtc = result.RefreshedAtUtc;
            _lastFailedSymbols = result.FailedSymbols ?? [];
            Refresh();
            RecordsChanged?.Invoke();
            OnPropertyChanged(nameof(LastFailedSymbols));

            var localTime = result.RefreshedAtUtc.ToLocalTime().ToString("HH:mm", Turkish);
            var summaryText = $"{result.UpdatedHoldingsCount} varlık fiyatı, {result.UpdatedRatesCount} döviz kuru güncellendi ({localTime})";
            if (result.SkippedHoldingsCount > 0)
                summaryText += $" · {result.SkippedHoldingsCount} varlık atlandı";
            if (result.Warnings.Count > 0)
                summaryText += $" · {result.Warnings[0]}";
            StatusMessage = summaryText;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Piyasa verisi güncellenemedi (önbellek korundu): {ex.Message}";
        }
        finally
        {
            IsRefreshingPrices = false;
        }
    }

    private void RecomputeSummary()
    {
        _activePortfolioSummary = PortfolioAnalyticsService.Calculate(_allHoldings, _selectedCurrency);
        _realizedProfitByCurrency = InvestmentTransactionAnalytics.SummarizeByCurrency(_transactions);
        _baseValuation = _services.CreateMarketDataService()
            .EvaluatePortfolioInBaseCurrency(_allHoldings, _transactions, _exchangeRates);
        OnPropertyChanged(nameof(ActivePortfolioSummary));
        OnPropertyChanged(nameof(RealizedProfitByCurrency));
        OnPropertyChanged(nameof(BaseValuation));
        OnPropertyChanged(nameof(BaseCurrency));
    }
}
