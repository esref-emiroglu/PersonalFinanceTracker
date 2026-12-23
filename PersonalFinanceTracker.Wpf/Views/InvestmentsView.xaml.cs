using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PersonalFinanceTracker.Wpf;

public partial class InvestmentsView : UserControl
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;
    private readonly InvestmentsViewModel _viewModel;
    private readonly WorkspaceContext _workspaceContext;
    private readonly FinanceDatabase _database;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly DispatcherTimer _terminalSearchTimer;
    private readonly CancellationTokenSource _viewCts = new();
    private CancellationTokenSource? _drawerChartCts;
    private CancellationTokenSource? _terminalChartCts;
    private CancellationTokenSource? _terminalSearchCts;
    private CancellationTokenSource? _categoryQuotesCts;
    private long _drawerChartRequestSeq;
    private long _terminalChartRequestSeq;
    private long _terminalSearchSeq;
    private long _categoryQuotesSeq;
    private string? _lastRenderedDrawerAssetKey;
    private string? _lastRenderedTerminalAssetKey;
    private bool _isWatchlistTabActive;
    private MarketCatalogCategory? _selectedMarketCategory;
    private InvestmentAssetType? _legacyWatchlistAssetTypeFilter;
    private IReadOnlyList<MarketSearchResult>? _activeSearchResults;
    private readonly Dictionary<string, MarketPriceQuote> _terminalQuickQuotes = new(StringComparer.OrdinalIgnoreCase);
    private MarketCatalogEntry? _pendingTestCatalogEntry;
    private bool _syncingMarketBrowserSelection;
    private string _radarMode = "gainers";
    private CryptoTopMoversSnapshot? _latestMovers;
    private string _drawerRangeKey = "3A";
    private string _terminalRangeKey = "3A";
    private TerminalSelectionTarget? _selectedTerminalTarget;
    private bool _syncingTerminalSelection;
    private InvestmentStore _store;
    private bool _filtersReady;
    private bool _syncingAutoRefresh;

    public event Action? RecordsChanged;

    public InvestmentsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal InvestmentsView(WorkspaceContext workspaceContext, FinanceDatabase? database = null, IMarketDataProvider? marketDataProvider = null)
        : this(FinanceServiceContainer.CreateForDatabase(
            database ?? FinanceDatabase.ForApplication(),
            workspaceContext,
            marketDataProvider)) { }

    internal InvestmentsView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _database = _services.Database;
        _workspaceContext = _services.WorkspaceContext;
        _store = _services.CreateInvestmentStore();
        _viewModel = new InvestmentsViewModel(_services);
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        DataContext = _viewModel;
        InitializeComponent();

        AssetTypeFilter.Items.Add(new AssetFilterOption(null, "Tüm varlık türleri"));
        foreach (var type in InvestmentAssetTypes.All)
        {
            AssetTypeFilter.Items.Add(new AssetFilterOption(type, InvestmentAssetTypes.ToLabel(type)));
        }
        AssetTypeFilter.SelectedIndex = 0;
        CurrencyFilter.Items.Add(new CurrencyFilterOption(null, "Tüm para birimleri"));
        CurrencyFilter.SelectedIndex = 0;

        _autoRefreshTimer = new DispatcherTimer();
        _autoRefreshTimer.Tick += OnAutoRefreshTick;
        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchDebounceTimer.Tick += OnSearchDebounceTick;
        _terminalSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _terminalSearchTimer.Tick += OnTerminalSearchTimerTick;
        AutoRefreshCombo.Items.Add(new AutoRefreshChoice(0, "Kapalı"));
        AutoRefreshCombo.Items.Add(new AutoRefreshChoice(5, "5 dk"));
        AutoRefreshCombo.Items.Add(new AutoRefreshChoice(15, "15 dk"));

        DrawerProChart.TimeframeRequested += DrawerProChart_TimeframeRequested;
        TerminalProChart.TimeframeRequested += TerminalProChart_TimeframeRequested;
        ThemeManager.ThemeChanged += OnThemeOrLanguageChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        PreviewKeyDown += InvestmentsView_PreviewKeyDown;

        _filtersReady = true;

        Refresh();
    }

    private void InvestmentsView_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && TryCloseOpenDrawer())
            e.Handled = true;
    }

    internal bool TryCloseOpenDrawer()
    {
        if (AssetDetailDrawerOverlay?.Visibility == Visibility.Visible)
        {
            CloseAssetDrawer();
            return true;
        }
        return false;
    }

    private void OnViewModelRecordsChanged() => RecordsChanged?.Invoke();

    private void OnThemeOrLanguageChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        SyncFromViewModel();
        if (AssetDetailDrawerOverlay?.Visibility == Visibility.Visible)
            RenderAssetDrawer();
        if (TerminalTabPanel?.Visibility == Visibility.Visible && _selectedTerminalTarget is not null)
            _ = LoadAndBindTerminalChartAsync();
    }

    private void OnLanguageChanged(object? sender, string _) => OnThemeOrLanguageChanged(sender, EventArgs.Empty);

    private async void OnAutoRefreshTick(object? sender, EventArgs e)
    {
        if (_viewCts.IsCancellationRequested || _viewModel.IsRefreshingPrices || _viewModel.AllHoldings.Count == 0)
            return;

        await _viewModel.RefreshMarketDataAsync(_viewCts.Token, forceRefresh: false);
        if (!_viewCts.IsCancellationRequested)
            SyncFromViewModel();
    }

    internal void DetachEvents()
    {
        _viewModel.RecordsChanged -= OnViewModelRecordsChanged;
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Tick -= OnAutoRefreshTick;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Tick -= OnSearchDebounceTick;
        _terminalSearchTimer.Stop();
        _terminalSearchTimer.Tick -= OnTerminalSearchTimerTick;
        _terminalSearchCts?.Cancel();
        _terminalSearchCts?.Dispose();
        _terminalSearchCts = null;
        _categoryQuotesCts?.Cancel();
        _categoryQuotesCts?.Dispose();
        _categoryQuotesCts = null;
        if (!_viewCts.IsCancellationRequested)
            _viewCts.Cancel();
        _viewCts.Dispose();
        _drawerChartCts?.Cancel();
        _drawerChartCts?.Dispose();
        _drawerChartCts = null;
        _terminalChartCts?.Cancel();
        _terminalChartCts?.Dispose();
        _terminalChartCts = null;
        DrawerProChart.TimeframeRequested -= DrawerProChart_TimeframeRequested;
        TerminalProChart.TimeframeRequested -= TerminalProChart_TimeframeRequested;
        DrawerProChart.DetachEvents();
        TerminalProChart.DetachEvents();
        ThemeManager.ThemeChanged -= OnThemeOrLanguageChanged;
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        PreviewKeyDown -= InvestmentsView_PreviewKeyDown;
    }

    public void Refresh()
    {
        _store = _services.CreateInvestmentStore();
        _viewModel.Refresh();
        SyncFromViewModel();
    }

    private void SyncFromViewModel()
    {
        SyncCurrencyFilterOptions();

        if (_viewModel.LoadErrorMessage is not null)
        {
            HoldingsGrid.ItemsSource = null;
            AllocationList.ItemsSource = null;
            PerformanceList.ItemsSource = null;
            AllocationDonutCanvas.Children.Clear();
            EmptyState.Visibility = Visibility.Visible;
            EmptyStateTitle.Text = "Yatırım kayıtları yüklenemedi";
            EmptyStateSubtitle.Text = _viewModel.LoadErrorMessage;
            StatusText.Text = _viewModel.StatusMessage;
            return;
        }

        RenderSummary();
        ApplyFilters();
        SyncAutoRefreshUi();
        SyncRefreshTimestampUi();
        RenderTerminalSidebar();
        if (AssetDetailDrawerOverlay?.Visibility == Visibility.Visible)
            RenderAssetDrawer();
        if (TerminalTabPanel?.Visibility == Visibility.Visible && _selectedTerminalTarget is not null)
            _ = LoadAndBindTerminalChartAsync();
        StatusText.Text = _viewModel.StatusMessage;
    }

    private void SyncAutoRefreshUi()
    {
        if (AutoRefreshCombo is null) return;
        _syncingAutoRefresh = true;
        try
        {
            var minutes = _viewModel.MarketAutoRefreshMinutes;
            AutoRefreshCombo.SelectedItem = AutoRefreshCombo.Items.OfType<AutoRefreshChoice>()
                .FirstOrDefault(x => x.Minutes == minutes)
                ?? AutoRefreshCombo.Items.OfType<AutoRefreshChoice>().FirstOrDefault();

            if (minutes is 5 or 15 && !_database.IsTestDatabase)
            {
                _autoRefreshTimer.Interval = TimeSpan.FromMinutes(minutes);
                if (!_autoRefreshTimer.IsEnabled)
                    _autoRefreshTimer.Start();
            }
            else
            {
                _autoRefreshTimer.Stop();
            }
        }
        finally
        {
            _syncingAutoRefresh = false;
        }
    }

    private void SyncRefreshTimestampUi()
    {
        if (LastRefreshText is null) return;
        if (_viewModel.LastMarketRefreshUtc is { } utc)
        {
            var local = utc.ToLocalTime();
            var failedSuffix = _viewModel.LastFailedSymbols.Count > 0
                ? $" · {_viewModel.LastFailedSymbols.Count} hata"
                : string.Empty;
            LastRefreshText.Text = $"Son: {local:HH:mm}{failedSuffix}";
            LastRefreshText.ToolTip = _viewModel.LastFailedSymbols.Count > 0
                ? $"Güncellenemeyen semboller (önbellek korundu): {string.Join(", ", _viewModel.LastFailedSymbols)}"
                : $"Son piyasa senkronizasyonu: {local:dd.MM.yyyy HH:mm:ss}";
        }
        else
        {
            LastRefreshText.Text = string.Empty;
            LastRefreshText.ToolTip = null;
        }
    }

    private void SyncCurrencyFilterOptions()
    {
        var previousCode = (CurrencyFilter.SelectedItem as CurrencyFilterOption)?.CurrencyCode;
        _filtersReady = false;
        try
        {
            CurrencyFilter.Items.Clear();
            CurrencyFilter.Items.Add(new CurrencyFilterOption(null, "Tüm para birimleri"));
            foreach (var code in _viewModel.AvailableCurrencies)
            {
                CurrencyFilter.Items.Add(new CurrencyFilterOption(code, code));
            }

            var matchIndex = 0;
            if (!string.IsNullOrWhiteSpace(previousCode))
            {
                for (var i = 1; i < CurrencyFilter.Items.Count; i++)
                {
                    if (CurrencyFilter.Items[i] is CurrencyFilterOption option
                        && string.Equals(option.CurrencyCode, previousCode, StringComparison.OrdinalIgnoreCase))
                    {
                        matchIndex = i;
                        break;
                    }
                }
            }

            CurrencyFilter.SelectedIndex = matchIndex;
        }
        finally
        {
            _filtersReady = true;
        }
    }

    private void RenderSummary()
    {
        var selectedCurrency = (CurrencyFilter.SelectedItem as CurrencyFilterOption)?.CurrencyCode;
        _viewModel.SelectedCurrency = selectedCurrency;
        var summary = _viewModel.ActivePortfolioSummary;
        var activeCurrency = summary.ActiveCurrency;

        TotalValueText.Text = FormatMoney(summary.TotalMarketValue, activeCurrency);
        TotalCostText.Text = FormatMoney(summary.TotalCost, activeCurrency);

        var baseCurrency = _viewModel.BaseCurrency;
        var baseVal = _viewModel.BaseValuation;

        if (summary.ByCurrency.Count <= 1 && string.Equals(activeCurrency, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            CurrencySubtitleText.Text = $"{activeCurrency} güncel piyasa değeri";
            CurrencySubtitleText.ToolTip = null;
        }
        else
        {
            var lines = summary.ByCurrency.Select(c =>
            {
                var sign = c.TotalProfitLoss > 0m ? "+" : string.Empty;
                return $"{c.CurrencyCode}: {FormatMoney(c.TotalMarketValue, c.CurrencyCode)} ({sign}{c.TotalReturnPercent:0.#}%) · {c.HoldingCount} varlık";
            }).ToList();

            var consolidated = CurrencyConversionService.Consolidate(
                summary.ByCurrency.ToDictionary(c => c.CurrencyCode, c => c.TotalMarketValue, StringComparer.OrdinalIgnoreCase),
                _viewModel.ExchangeRates,
                baseCurrency);

            if (selectedCurrency is not null)
            {
                CurrencySubtitleText.Text = $"{activeCurrency} filtrelenmiş portföy · {summary.HoldingCount} varlık";
            }
            else
            {
                var otherTexts = summary.ByCurrency
                    .Where(c => !c.CurrencyCode.Equals(activeCurrency, StringComparison.OrdinalIgnoreCase))
                    .Select(c => FormatMoney(c.TotalMarketValue, c.CurrencyCode));
                var consolidatedSuffix = consolidated.ConvertedCurrencyCount > 0 && (summary.ByCurrency.Count > 1 || !string.Equals(activeCurrency, baseCurrency, StringComparison.OrdinalIgnoreCase))
                    ? $" · Konsolide ≈ {FormatMoney(consolidated.ConsolidatedAmount, baseCurrency)}"
                    : string.Empty;
                CurrencySubtitleText.Text = otherTexts.Any()
                    ? $"{activeCurrency} toplamı · Ayrıca: {string.Join(" · ", otherTexts)}{consolidatedSuffix}"
                    : $"{activeCurrency} toplamı{consolidatedSuffix}";
            }

            if (consolidated.ConvertedCurrencyCount > 0)
                lines.Add($"Konsolide Toplam ({baseCurrency}): ≈ {FormatMoney(baseVal.TotalMarketValue, baseCurrency)}");

            CurrencySubtitleText.ToolTip = string.Join(Environment.NewLine, lines);
        }

        AllocationSubtitleText.Text = summary.ByCurrency.Count > 1
            ? $"Sınıflara göre {activeCurrency} portföy ağırlığı"
            : "Sınıflara göre güncel portföy ağırlığı";

        HoldingBreakdownText.Text = $"{summary.ProfitableCount} kârda · {summary.LossCount} zararda";

        var profitSign = summary.TotalProfitLoss > 0m ? "+" : string.Empty;
        TotalProfitLossText.Text = $"{profitSign}{FormatMoney(summary.TotalProfitLoss, activeCurrency)}";
        TotalReturnText.Text = $"{profitSign}{summary.TotalReturnPercent:0.#}%";

        var realizedByCurrency = _viewModel.RealizedProfitByCurrency;
        var activeRealized = realizedByCurrency.FirstOrDefault(r =>
            r.CurrencyCode.Equals(activeCurrency, StringComparison.OrdinalIgnoreCase));
        if (activeRealized is not null && (activeRealized.RealizedTradeProfitLoss != 0m || activeRealized.TotalDividends != 0m))
        {
            var realizedSign = activeRealized.RealizedTradeProfitLoss > 0m ? "+" : string.Empty;
            RealizedSummaryText.Text = $"Gerçekleşen: {realizedSign}{FormatMoney(activeRealized.RealizedTradeProfitLoss, activeCurrency)} · Temettü: {FormatMoney(activeRealized.TotalDividends, activeCurrency)}";
            RealizedSummaryText.ToolTip = realizedByCurrency.Count > 1
                ? string.Join(Environment.NewLine, realizedByCurrency.Select(r =>
                    $"{r.CurrencyCode}: Gerçekleşen {(r.RealizedTradeProfitLoss > 0m ? "+" : string.Empty)}{FormatMoney(r.RealizedTradeProfitLoss, r.CurrencyCode)} · Temettü {FormatMoney(r.TotalDividends, r.CurrencyCode)}"))
                : null;
        }
        else if (realizedByCurrency.Count > 0 && (realizedByCurrency[0].RealizedTradeProfitLoss != 0m || realizedByCurrency[0].TotalDividends != 0m))
        {
            var r = realizedByCurrency[0];
            var realizedSign = r.RealizedTradeProfitLoss > 0m ? "+" : string.Empty;
            RealizedSummaryText.Text = $"{r.CurrencyCode} Gerçekleşen: {realizedSign}{FormatMoney(r.RealizedTradeProfitLoss, r.CurrencyCode)} · Temettü: {FormatMoney(r.TotalDividends, r.CurrencyCode)}";
            RealizedSummaryText.ToolTip = null;
        }
        else
        {
            RealizedSummaryText.Text = "Gerçekleşmemiş net getiri";
            RealizedSummaryText.ToolTip = null;
        }

        if (summary.TotalProfitLoss >= 0m)
        {
            var incomeBrush = (Brush)FindResource("Theme.Income");
            TotalProfitLossText.Foreground = incomeBrush;
            TotalReturnPill.Background = (Brush)FindResource("Theme.IncomeSurface");
            TotalReturnText.Foreground = incomeBrush;
        }
        else
        {
            var expenseBrush = (Brush)FindResource("Theme.Expense");
            TotalProfitLossText.Foreground = expenseBrush;
            TotalReturnPill.Background = (Brush)FindResource("Theme.ExpenseSurface");
            TotalReturnText.Foreground = expenseBrush;
        }

        if (summary.BestPerformer is { } best)
        {
            var bestSign = best.ReturnPercent > 0m ? "+" : string.Empty;
            BestPerformerSymbolText.Text = $"{best.Symbol} · {bestSign}{best.ReturnPercent:0.#}%";
            BestPerformerDetailText.Text = $"{best.Name} · {bestSign}{FormatMoney(best.ProfitLoss, best.CurrencyCode)}";
            BestPerformerDetailText.Foreground = best.ProfitLoss >= 0m
                ? (Brush)FindResource("Theme.Income")
                : (Brush)FindResource("Theme.Expense");
        }
        else
        {
            BestPerformerSymbolText.Text = "—";
            BestPerformerDetailText.Text = "Henüz varlık yok";
            BestPerformerDetailText.Foreground = (Brush)FindResource("Theme.TextMuted");
        }

        DrawAllocation(summary, activeCurrency);
        RenderPerformance(selectedCurrency);
        DrawPortfolioHistory();
        RenderStrategy();
    }

    private void SyncStrategyInputsFromViewModel()
    {
        if (TargetStockBox is null) return;
        foreach (var entry in _viewModel.TargetAllocations)
        {
            var box = entry.AssetClass switch
            {
                PortfolioStrategyClass.Stock => TargetStockBox,
                PortfolioStrategyClass.Fund => TargetFundBox,
                PortfolioStrategyClass.GoldCommodity => TargetGoldBox,
                PortfolioStrategyClass.Cash => TargetCashBox,
                PortfolioStrategyClass.Currency => TargetCurrencyBox,
                PortfolioStrategyClass.Crypto => TargetCryptoBox,
                _ => null
            };
            if (box is not null)
                box.Text = entry.TargetPercent.ToString("0.##", Tr);
        }
    }

    private void RenderStrategy()
    {
        if (StrategyRebalanceGrid is null) return;
        SyncStrategyInputsFromViewModel();

        if (_viewModel.RebalancePlan is { } plan)
        {
            StrategyRebalanceGrid.ItemsSource = plan.Rows.Select(r => new StrategyRowVm(
                r.Label,
                $"%{r.CurrentWeightPercent:0.#}",
                $"%{r.TargetWeightPercent:0.#}",
                $"{(r.DriftPercent > 0m ? "+" : string.Empty)}%{r.DriftPercent:0.#}",
                r.BuySellDelta == 0m
                    ? "Dengeli"
                    : r.BuySellDelta > 0m
                        ? $"Al +{FormatMoney(r.BuySellDelta, plan.BaseCurrency)}"
                        : $"Sat {FormatMoney(Math.Abs(r.BuySellDelta), plan.BaseCurrency)}",
                r.NewCashContribution > 0m ? $"+{FormatMoney(r.NewCashContribution, plan.BaseCurrency)}" : "—")).ToList();
        }
        else
        {
            StrategyRebalanceGrid.ItemsSource = null;
        }

        if (_viewModel.FxAttribution is { } fx)
        {
            var cur = fx.BaseCurrency;
            FxAttributionSummaryText.Text = fx.Items.Count == 0
                ? "Açık yatırım pozisyonu bulunmuyor."
                : $"Toplam Getiri ({cur}): {FormatMoney(fx.TotalReturnInBase, cur)} · Varlık Fiyat Etkisi: {FormatMoney(fx.AssetPerformanceContributionInBase, cur)} · Kur Etkisi: {FormatMoney(fx.FxContributionInBase, cur)}";
        }

        BenchmarkSummaryText.Text = MarketAnalyticsHelper.FormatBenchmarkSummary(
            _viewModel.BenchmarkSummary,
            _viewModel.AllHoldings.Count);
    }

    private void SaveTargets_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var entries = new List<TargetAllocationEntry>
            {
                new(PortfolioStrategyClass.Stock, ParsePercentBox(TargetStockBox, "Hisse")),
                new(PortfolioStrategyClass.Fund, ParsePercentBox(TargetFundBox, "Fon")),
                new(PortfolioStrategyClass.GoldCommodity, ParsePercentBox(TargetGoldBox, "Altın")),
                new(PortfolioStrategyClass.Cash, ParsePercentBox(TargetCashBox, "Nakit")),
                new(PortfolioStrategyClass.Currency, ParsePercentBox(TargetCurrencyBox, "Döviz")),
                new(PortfolioStrategyClass.Crypto, ParsePercentBox(TargetCryptoBox, "Kripto"))
            };
            _viewModel.SaveTargetAllocations(entries);
            SyncFromViewModel();
            StatusText.Text = _viewModel.StatusMessage;
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Hedef Strateji", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RecalculateStrategy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.AdditionalCashAmount = TurkishAmountParser.TryParse(NewCashAmountBox.Text, out var cash) && cash >= 0m ? cash : 0m;
            if (decimal.TryParse(BenchmarkInflationBox.Text.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var inf))
                _viewModel.BenchmarkInflationPercent = inf;
            _viewModel.RecalculateStrategy();
            RenderStrategy();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Dengeleme Hesapla", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static decimal ParsePercentBox(TextBox box, string label)
    {
        if (!decimal.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var pct))
            throw new ArgumentException($"{label} yüzdesi geçerli bir sayı olmalıdır.");
        return pct;
    }

    private void PortfolioGrowthCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawPortfolioHistory();

    private void DrawPortfolioHistory()
    {
        if (PortfolioGrowthCanvas is null) return;
        PortfolioGrowthCanvas.Children.Clear();
        var history = _viewModel.PortfolioHistory;
        if (history.Count == 0)
        {
            PortfolioGrowthDeltaText.Text = "—";
            PortfolioGrowthHost.Height = 46d;
            PortfolioGrowthEmptyText.Text = "Fiyatları güncellediğinizde veya alım/satım işlemi kaydettiğinizde portföy büyüme grafiği burada oluşur.";
            PortfolioGrowthEmptyText.Visibility = Visibility.Visible;
            return;
        }

        var latest = history[^1];
        if (history.Count == 1)
        {
            PortfolioGrowthSubtitleText.Text = $"{latest.BaseCurrency} bazında {latest.SnapshotDate:dd.MM.yyyy} anlık görüntüsü";
            PortfolioGrowthDeltaText.Text = $"{latest.SnapshotDate:dd.MM.yyyy}: {FormatMoney(latest.TotalMarketValue, latest.BaseCurrency)}";
            PortfolioGrowthHost.Height = 42d;
            PortfolioGrowthEmptyText.Text = TryFindResource("Str.Investments.GrowthSingleDayNote")?.ToString()
                ?? "Zaman grafiği en az 2 farklı günde fiyat güncellendikçe çizilir.";
            PortfolioGrowthEmptyText.Visibility = Visibility.Visible;
            return;
        }

        PortfolioGrowthHost.Height = 108d;
        PortfolioGrowthEmptyText.Visibility = Visibility.Collapsed;
        var first = history[0];
        PortfolioGrowthSubtitleText.Text = $"{latest.BaseCurrency} bazında {history.Count} günlük portföy değer & maliyet serisi";

        if (first.TotalMarketValue > 0m)
        {
            var delta = latest.TotalMarketValue - first.TotalMarketValue;
            var pct = (delta / first.TotalMarketValue) * 100m;
            var sign = delta > 0m ? "+" : string.Empty;
            PortfolioGrowthDeltaText.Text = $"{sign}{FormatMoney(delta, latest.BaseCurrency)} ({sign}{pct:0.#}%)";
        }
        else
        {
            PortfolioGrowthDeltaText.Text = $"{latest.SnapshotDate:dd.MM.yyyy}: {FormatMoney(latest.TotalMarketValue, latest.BaseCurrency)}";
        }

        var w = PortfolioGrowthCanvas.ActualWidth > 40 ? PortfolioGrowthCanvas.ActualWidth : 760d;
        var h = PortfolioGrowthCanvas.ActualHeight > 30 ? PortfolioGrowthCanvas.ActualHeight : 118d;
        const double padX = 14d;
        const double padY = 12d;
        var usableW = Math.Max(40d, w - padX * 2d);
        var usableH = Math.Max(20d, h - padY * 2d);

        var maxVal = history.Select(p => Math.Max(p.TotalMarketValue, p.TotalCost)).DefaultIfEmpty(1m).Max();
        var minVal = history.Select(p => Math.Min(p.TotalMarketValue, p.TotalCost)).DefaultIfEmpty(0m).Min();
        if (minVal == maxVal)
        {
            minVal = Math.Max(0m, minVal * 0.9m);
            maxVal = maxVal > 0m ? maxVal * 1.1m : 1m;
        }
        var span = (double)(maxVal - minVal);
        if (span <= 0d) span = 1d;

        var valuePts = new PointCollection();
        var costPts = new PointCollection();
        for (var i = 0; i < history.Count; i++)
        {
            var x = history.Count == 1
                ? padX + usableW / 2d
                : padX + (usableW * i / (history.Count - 1));
            var yVal = padY + usableH - ((double)(history[i].TotalMarketValue - minVal) / span) * usableH;
            var yCost = padY + usableH - ((double)(history[i].TotalCost - minVal) / span) * usableH;
            valuePts.Add(new Point(x, yVal));
            costPts.Add(new Point(x, yCost));
        }

        // Baseline grid
        for (var g = 0; g <= 2; g++)
        {
            var gy = padY + usableH * g / 2d;
            PortfolioGrowthCanvas.Children.Add(new Line
            {
                X1 = padX, X2 = padX + usableW, Y1 = gy, Y2 = gy,
                Stroke = (Brush)FindResource("Theme.ChartGrid"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 }
            });
        }

        var valueBrush = (Brush)FindResource("Theme.ChartPortfolioStroke");
        var areaFill = (Brush)FindResource("Theme.ChartPortfolioFill");
        var costBrush = (Brush)FindResource("Theme.TextMuted");
        if (history.Count >= 2)
        {
            var areaPts = new PointCollection { new Point(valuePts[0].X, padY + usableH) };
            foreach (var pt in valuePts) areaPts.Add(pt);
            areaPts.Add(new Point(valuePts[^1].X, padY + usableH));
            PortfolioGrowthCanvas.Children.Add(new Polygon
            {
                Points = areaPts,
                Fill = areaFill
            });
            PortfolioGrowthCanvas.Children.Add(new Polyline
            {
                Points = costPts,
                Stroke = costBrush,
                StrokeThickness = 1.6,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            });
            PortfolioGrowthCanvas.Children.Add(new Polyline
            {
                Points = valuePts,
                Stroke = valueBrush,
                StrokeThickness = 2.2
            });
        }

        for (var i = 0; i < valuePts.Count; i++)
        {
            var pt = valuePts[i];
            var dot = new Ellipse
            {
                Width = history.Count == 1 ? 8 : 6,
                Height = history.Count == 1 ? 8 : 6,
                Fill = valueBrush,
                ToolTip = $"{history[i].SnapshotDate:dd.MM.yyyy} · Değer: {FormatMoney(history[i].TotalMarketValue, history[i].BaseCurrency)} · Maliyet: {FormatMoney(history[i].TotalCost, history[i].BaseCurrency)}"
            };
            Canvas.SetLeft(dot, pt.X - dot.Width / 2d);
            Canvas.SetTop(dot, pt.Y - dot.Height / 2d);
            PortfolioGrowthCanvas.Children.Add(dot);
        }

        if (history.Count >= 2)
            MotionHelper.AnimateChartReveal(PortfolioGrowthCanvas, durationMs: 120);
    }

    private void DrawAllocation(PortfolioSummary summary, string primaryCurrency)
    {
        AllocationDonutCanvas.Children.Clear();
        if (summary.Allocations.Count == 0 || summary.TotalMarketValue <= 0m)
        {
            AllocationDonutHost.Visibility = Visibility.Collapsed;
            AllocationDonutTotal.Text = "Veri yok";
            AllocationList.ItemsSource = null;
            AllocationEmptyText.Visibility = Visibility.Visible;
            return;
        }

        AllocationDonutHost.Visibility = Visibility.Visible;
        AllocationEmptyText.Visibility = Visibility.Collapsed;
        AllocationDonutTotal.Text = FormatMoney(summary.TotalMarketValue, primaryCurrency);

        var track = new Ellipse
        {
            Width = 112,
            Height = 112,
            Stroke = (Brush)FindResource("Theme.InnerPanelBorder"),
            StrokeThickness = 13
        };
        Canvas.SetLeft(track, 16);
        Canvas.SetTop(track, 16);
        AllocationDonutCanvas.Children.Add(track);

        var angle = -90d;
        var gap = summary.Allocations.Count > 1 ? 3.5d : 0d;
        foreach (var slice in summary.Allocations)
        {
            var fullSweep = (double)(slice.MarketValue / summary.TotalMarketValue * 359.5m);
            var sweep = Math.Max(1.0, fullSweep - gap);
            var arcStart = angle + gap / 2d;
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                var start = PointAt(72, 72, 56, arcStart);
                context.BeginFigure(start, false, false);
                var remaining = sweep;
                var cursor = arcStart;
                while (remaining > 0.01)
                {
                    var segment = Math.Min(remaining, 179.0);
                    var end = PointAt(72, 72, 56, cursor + segment);
                    context.ArcTo(end, new Size(56, 56), 0, segment > 180, SweepDirection.Clockwise, true, false);
                    cursor += segment;
                    remaining -= segment;
                }
            }
            angle += fullSweep;
            geometry.Freeze();

            var brush = (Brush)new BrushConverter().ConvertFromString(slice.AccentHex)!;
            var slicePath = new System.Windows.Shapes.Path
            {
                Data = geometry,
                Stroke = brush,
                StrokeThickness = 13,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                ToolTip = $"{slice.Label}: {FormatMoney(slice.MarketValue, primaryCurrency)} ({slice.Percentage:0.#}%)"
            };
            MotionHelper.SetDonutSliceMeta(slicePath, new DonutSliceAnimationInfo(56d * sweep * Math.PI / 180d, 13d, (arcStart + 90d) / 360d, sweep / 360d));
            AllocationDonutCanvas.Children.Add(slicePath);
        }

        AllocationList.ItemsSource = summary.Allocations.Select(slice => new AllocationRowVm(
            slice.Label,
            FormatMoney(slice.MarketValue, primaryCurrency),
            (double)slice.Percentage,
            $"{slice.Percentage:0.#}%",
            (Brush)new BrushConverter().ConvertFromString(slice.AccentHex)!)).ToList();

        static Point PointAt(double cx, double cy, double radius, double degrees)
        {
            var rad = degrees * Math.PI / 180d;
            return new Point(cx + radius * Math.Cos(rad), cy + radius * Math.Sin(rad));
        }
    }

    private void RenderPerformance(string? selectedCurrency)
    {
        var all = _viewModel.AllHoldings;
        var source = string.IsNullOrWhiteSpace(selectedCurrency)
            ? all
            : all.Where(h => h.CurrencyCode.Equals(selectedCurrency, StringComparison.OrdinalIgnoreCase)).ToList();

        if (source.Count == 0)
        {
            PerformanceList.ItemsSource = null;
            PerformanceEmptyText.Visibility = Visibility.Visible;
            return;
        }

        PerformanceEmptyText.Visibility = Visibility.Collapsed;
        var ordered = source.OrderByDescending(x => Math.Abs(x.ReturnPercent)).Take(5).ToList();
        var maxReturn = ordered.Select(x => Math.Abs((double)x.ReturnPercent)).DefaultIfEmpty(1d).Max();
        if (maxReturn <= 0d) maxReturn = 1d;

        PerformanceList.ItemsSource = ordered.Select(holding =>
        {
            var positive = holding.ProfitLoss >= 0m;
            var sign = holding.ProfitLoss > 0m ? "+" : string.Empty;
            return new PerformanceRowVm(
                holding.Symbol,
                holding.Name,
                $"Değer: {FormatMoney(holding.MarketValue, holding.CurrencyCode)}",
                $"{sign}{holding.ReturnPercent:0.#}%",
                $"{sign}{FormatMoney(holding.ProfitLoss, holding.CurrencyCode)}",
                Math.Clamp(Math.Abs((double)holding.ReturnPercent) / maxReturn * 100d, 6d, 100d),
                positive ? (Brush)FindResource("Theme.IncomeSurface") : (Brush)FindResource("Theme.ExpenseSurface"),
                positive ? (Brush)FindResource("Theme.Income") : (Brush)FindResource("Theme.Expense"),
                positive ? (Brush)FindResource("Theme.Income") : (Brush)FindResource("Theme.Expense"));
        }).ToList();
    }

    private void CurrencyFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_filtersReady) return;
        RenderSummary();
        ApplyFilters();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_filtersReady)
        {
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }
    }

    private void OnSearchDebounceTick(object? sender, EventArgs e)
    {
        _searchDebounceTimer.Stop();
        if (_filtersReady)
            ApplyFilters();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_filtersReady) ApplyFilters();
    }

    private void ApplyFilters()
    {
        if (HoldingsGrid is null) return;

        _viewModel.SearchText = SearchBox.Text ?? string.Empty;
        _viewModel.SelectedAssetType = (AssetTypeFilter.SelectedItem as AssetFilterOption)?.AssetType;
        _viewModel.SelectedCurrency = (CurrencyFilter.SelectedItem as CurrencyFilterOption)?.CurrencyCode;
        _viewModel.SortKey = (SortFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "value";
        _viewModel.ApplyFilters();

        var filtered = _viewModel.FilteredHoldings;
        HoldingsGrid.ItemsSource = filtered.Select(ToGridRow).ToList();
        HoldingCountLabel.Text = $"{filtered.Count:N0} varlık";

        var allCount = _viewModel.AllHoldings.Count;
        var isEmpty = filtered.Count == 0;
        HoldingsGrid.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyNewButton.Visibility = allCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (StrategyRebalanceGrid is not null && StrategyEmptyText is not null)
        {
            StrategyRebalanceGrid.Visibility = allCount == 0 ? Visibility.Collapsed : Visibility.Visible;
            StrategyEmptyText.Visibility = allCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (allCount > 0 && isEmpty)
        {
            EmptyStateTitle.Text = "Eşleşen varlık bulunamadı";
            EmptyStateSubtitle.Text = "Arama veya varlık türü filtresini değiştirerek tekrar deneyin.";
        }
        else if (allCount == 0)
        {
            EmptyStateTitle.Text = "Henüz yatırım varlığı yok";
            EmptyStateSubtitle.Text = "Hisse senedi, altın, yatırım fonu veya döviz pozisyonlarınızı ekleyerek portföyünüzü izlemeye başlayın.";
        }
    }

    private HoldingGridRowVm ToGridRow(InvestmentHolding holding)
    {
        var positive = holding.ProfitLoss >= 0m;
        var sign = holding.ProfitLoss > 0m ? "+" : string.Empty;
        var accent = (Brush)new BrushConverter().ConvertFromString(InvestmentAssetTypes.ToAccentHex(holding.AssetType))!;
        var quote = _viewModel.TryGetQuoteMetadata(holding);
        var sparkline = _viewModel.TryGetSparkline(holding);

        var sourceSubtitle = quote is not null
            ? $"{quote.DelayBadge} · {quote.SourceName} · {quote.LastUpdatedUtc.ToLocalTime():dd.MM HH:mm}"
            : holding.PurchaseDate.ToString("dd MMM yyyy", Tr);

        string dailyChangeDisplay;
        Brush dailyChangeBrush;
        if (quote?.DailyChangePercent is { } dailyPct)
        {
            var dailySign = dailyPct > 0m ? "+" : string.Empty;
            dailyChangeDisplay = $"{dailySign}{dailyPct:0.##}%";
            dailyChangeBrush = dailyPct > 0m
                ? (Brush)FindResource("Theme.Income")
                : dailyPct < 0m
                    ? (Brush)FindResource("Theme.Expense")
                    : (Brush)FindResource("Theme.TextSecondary");
        }
        else
        {
            dailyChangeDisplay = "—";
            dailyChangeBrush = (Brush)FindResource("Theme.TextMuted");
        }

        var incomeBrush = (Brush)FindResource("Theme.Income");
        var expenseBrush = (Brush)FindResource("Theme.Expense");
        var (sparkStroke, sparkArea, sparkBrush, sparkFill, hasSpark) = BuildSparklineVisual(sparkline, incomeBrush, expenseBrush);

        return new HoldingGridRowVm(
            holding,
            holding.Symbol,
            holding.Name,
            sourceSubtitle,
            holding.PurchaseDate.ToString("dd MMM yyyy", Tr),
            holding.AssetTypeLabel,
            holding.Quantity.ToString("0.######", Tr),
            FormatUnitMoney(holding.AverageCost, holding.CurrencyCode),
            FormatUnitMoney(holding.CurrentPrice, holding.CurrencyCode),
            dailyChangeDisplay,
            dailyChangeBrush,
            sparkStroke,
            sparkArea,
            sparkBrush,
            sparkFill,
            hasSpark ? Visibility.Collapsed : Visibility.Visible,
            FormatMoney(holding.MarketValue, holding.CurrencyCode),
            $"{sign}{holding.ReturnPercent:0.#}%",
            $"{sign}{FormatMoney(holding.ProfitLoss, holding.CurrencyCode)}",
            accent,
            positive ? (Brush)FindResource("Theme.IncomeSurface") : (Brush)FindResource("Theme.ExpenseSurface"),
            positive ? incomeBrush : expenseBrush,
            positive ? incomeBrush : expenseBrush);
    }

    private static (Geometry? Stroke, Geometry? Area, Brush StrokeBrush, Brush AreaFill, bool HasSpark) BuildSparklineVisual(
        IReadOnlyList<MarketPricePoint> points,
        Brush incomeBrush,
        Brush expenseBrush,
        double width = 76d,
        double height = 22d)
    {
        if (points.Count < 2)
            return (null, null, incomeBrush, Brushes.Transparent, false);

        const double padY = 2d;

        var first = points[0].ClosePrice;
        var last = points[^1].ClosePrice;
        var isPositive = last >= first;
        var strokeBrush = isPositive ? incomeBrush : expenseBrush;
        var accentColor = (strokeBrush as SolidColorBrush)?.Color ?? Color.FromRgb(52, 211, 153);
        var areaFill = new LinearGradientBrush(
            Color.FromArgb(64, accentColor.R, accentColor.G, accentColor.B),
            Color.FromArgb(0, accentColor.R, accentColor.G, accentColor.B),
            new Point(0, 0),
            new Point(0, 1));
        areaFill.Freeze();

        var min = points.Min(p => p.ClosePrice);
        var max = points.Max(p => p.ClosePrice);
        var span = (double)(max - min);
        if (span <= 0d) span = 1d;

        var coords = new List<Point>(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            var x = width * i / (points.Count - 1);
            var norm = span > 0d && max != min ? (double)(points[i].ClosePrice - min) / span : 0.5d;
            var y = padY + (height - padY * 2d) * (1d - norm);
            coords.Add(new Point(x, y));
        }

        var strokeGeo = new StreamGeometry();
        using (var ctx = strokeGeo.Open())
        {
            ctx.BeginFigure(coords[0], false, false);
            ctx.PolyLineTo(coords.Skip(1).ToList(), true, true);
        }
        strokeGeo.Freeze();

        var areaGeo = new StreamGeometry();
        using (var ctx = areaGeo.Open())
        {
            ctx.BeginFigure(new Point(coords[0].X, height), true, true);
            ctx.LineTo(coords[0], false, false);
            ctx.PolyLineTo(coords.Skip(1).ToList(), false, false);
            ctx.LineTo(new Point(coords[^1].X, height), false, false);
        }
        areaGeo.Freeze();

        return (strokeGeo, areaGeo, strokeBrush, areaFill, true);
    }

    private void AutoRefreshCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingAutoRefresh || AutoRefreshCombo?.SelectedItem is not AutoRefreshChoice choice)
            return;

        try
        {
            _viewModel.SetAutoRefreshMinutes(choice.Minutes);
            SyncAutoRefreshUi();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Otomatik yenileme tercihi kaydedilemedi: {ex.Message}";
        }
    }

    private async void RefreshPrices_Click(object sender, RoutedEventArgs e)
    {
        await RefreshMarketDataAsync(_viewCts.Token);
    }

    internal async Task RefreshMarketDataAsync(CancellationToken cancellationToken = default)
    {
        if (!RefreshPricesButton.IsEnabled) return;

        RefreshPricesButton.IsEnabled = false;
        RefreshPricesButtonText.Text = "Güncelleniyor...";
        if (RefreshProgressBar is not null) RefreshProgressBar.Visibility = Visibility.Visible;
        StatusText.Text = "Piyasa fiyatları ve döviz kurları güncelleniyor...";

        try
        {
            if (TerminalTabPanel?.Visibility == Visibility.Visible)
                await _viewModel.RefreshWatchlistAsync(cancellationToken);
            else
                await _viewModel.RefreshMarketDataAsync(cancellationToken, forceRefresh: true);
            SyncFromViewModel();
        }
        finally
        {
            RefreshPricesButtonText.Text = TryFindResource("Str.Investments.RefreshPricesBtn")?.ToString() ?? "Fiyatları Güncelle";
            if (RefreshProgressBar is not null) RefreshProgressBar.Visibility = Visibility.Collapsed;
            RefreshPricesButton.IsEnabled = true;
        }
    }

    private void NewHolding_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new InvestmentEntryWindow(services: _services) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _store.Create(dialog.Result);
            _viewModel.RecordPortfolioSnapshot();
            Refresh();
            RecordsChanged?.Invoke();
            StatusText.Text = $"{dialog.Result.Symbol} portföye eklendi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yatırım kaydı eklenemedi.\n\n{ex.Message}",
                "Yatırım Ekle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RecordTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HoldingGridRowVm row }) return;
        OpenTradeDialogForHolding(row.Holding);
    }

    private void OpenTradeDialogForHolding(InvestmentHolding holding)
    {
        IReadOnlyList<FinancialAccount> eligibleAccounts = _database.SupportsAccountsSchema()
            ? new FinancialAccountStore(_database, _workspaceContext.WorkspaceId)
                .Load(includeArchived: false)
                .Where(a => a.Type != FinancialAccountType.CreditCard
                    && a.CurrencyCode.Equals(holding.CurrencyCode, StringComparison.OrdinalIgnoreCase))
                .ToList()
            : [];

        var dialog = new InvestmentTransactionEntryWindow(holding, eligibleAccounts) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _viewModel.RecordInvestmentTransaction(dialog.Result);
            SyncFromViewModel();
            StatusText.Text = $"{holding.Symbol} için {InvestmentTransactionTypes.ToLabel(dialog.Result.TransactionType).ToLower(Tr)} işlemi kaydedildi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yatırım işlemi kaydedilemedi.\n\n{ex.Message}",
                "Yatırım İşlemi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        var window = new InvestmentHistoryWindow(_database, _workspaceContext.WorkspaceId)
        {
            Owner = Window.GetWindow(this)
        };
        window.RecordsChanged += () =>
        {
            _viewModel.RecordPortfolioSnapshot();
            Refresh();
            RecordsChanged?.Invoke();
        };
        window.ShowDialog();
    }

    private void QuickPrice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HoldingGridRowVm row }) return;
        var dialog = new InvestmentEntryWindow(row.Holding, focusPriceOnly: true, services: _services) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _store.UpdateCurrentPrice(row.Holding.Id, dialog.Result.CurrentPrice);
            _viewModel.RecordPortfolioSnapshot();
            Refresh();
            RecordsChanged?.Invoke();
            StatusText.Text = $"{row.Holding.Symbol} güncel fiyatı güncellendi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Fiyat güncellenemedi.\n\n{ex.Message}",
                "Fiyat Güncelle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void EditHolding_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HoldingGridRowVm row }) return;
        var dialog = new InvestmentEntryWindow(row.Holding, services: _services) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _store.Update(row.Holding.Id, dialog.Result);
            _viewModel.RecordPortfolioSnapshot();
            Refresh();
            RecordsChanged?.Invoke();
            StatusText.Text = $"{dialog.Result.Symbol} güncellendi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yatırım kaydı güncellenemedi.\n\n{ex.Message}",
                "Yatırım Düzenle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteHolding_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HoldingGridRowVm row }) return;
        var confirm = ThemedMessageDialog.Show(
            Window.GetWindow(this),
            $"{row.Holding.Symbol} ({row.Holding.Name}) pozisyonunu portföyden silmek istediğinize emin misiniz?",
            "Varlığı Sil",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            _store.Delete(row.Holding.Id);
            _viewModel.RecordPortfolioSnapshot();
            Refresh();
            RecordsChanged?.Invoke();
            StatusText.Text = $"{row.Holding.Symbol} portföyden silindi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Varlık silinemedi.\n\n{ex.Message}",
                "Varlığı Sil", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var filtered = _viewModel.FilteredHoldings;
        if (filtered.Count == 0)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), "Dışa aktarılacak yatırım varlığı bulunmuyor.",
                "CSV Dışa Aktar", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Portföyü CSV olarak dışa aktar",
            Filter = "CSV dosyası (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = $"portfoy-{DateTime.Today:yyyy-MM-dd}.csv",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            InvestmentCsvExporter.Export(dialog.FileName, filtered);
            StatusText.Text = $"{filtered.Count:N0} yatırım varlığı CSV olarak dışa aktarıldı.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"CSV dosyası yazılamadı.\n\n{ex.Message}",
                "CSV Dışa Aktar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void HoldingsGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source)
        {
            for (var cursor = source; cursor is not null; cursor = VisualTreeHelper.GetParent(cursor))
            {
                if (cursor is Button)
                    return;
                if (cursor is DataGridRow { Item: HoldingGridRowVm row })
                {
                    OpenAssetDetail(row.Holding);
                    return;
                }
            }
        }
    }

    internal void OpenAssetDetail(InvestmentHolding holding)
    {
        ArgumentNullException.ThrowIfNull(holding);
        _viewModel.SelectHolding(holding);
        AssetDetailDrawerOverlay.Visibility = Visibility.Visible;
        RenderAssetDrawer();
    }

    internal void CloseAssetDrawer()
    {
        _drawerChartRequestSeq++;
        _drawerChartCts?.Cancel();
        _drawerChartCts?.Dispose();
        _drawerChartCts = null;
        _lastRenderedDrawerAssetKey = null;
        DrawerProChart.SetLoading(false);
        AssetDetailDrawerOverlay.Visibility = Visibility.Collapsed;
        _viewModel.SelectHolding(null);
    }

    private void CloseAssetDrawer_Click(object sender, RoutedEventArgs e) => CloseAssetDrawer();

    private void CloseAssetDrawer_BackdropClick(object sender, MouseButtonEventArgs e) => CloseAssetDrawer();

    private void PortfolioTab_Click(object sender, RoutedEventArgs e) => SwitchToPortfolioTab();

    private void TerminalTab_Click(object sender, RoutedEventArgs e) => SwitchToTerminalTab();

    private void StrategyTab_Click(object sender, RoutedEventArgs e) => SwitchToStrategyTab();

    internal void SwitchToPortfolioTab()
    {
        PortfolioTabButton.Tag = "Active";
        TerminalTabButton.Tag = null;
        StrategyTabButton.Tag = null;
        PortfolioTabPanel.Visibility = Visibility.Visible;
        TerminalTabPanel.Visibility = Visibility.Collapsed;
        StrategyTabPanel.Visibility = Visibility.Collapsed;
        UpdateLayout();
        MotionHelper.PlayTabEntrance(PortfolioTabPanel, _services.AppSecurityService.IsPrivacyModeEnabled, "investments-sub-portfolio");
    }

    internal void SwitchToStrategyTab()
    {
        CloseAssetDrawer();
        PortfolioTabButton.Tag = null;
        TerminalTabButton.Tag = null;
        StrategyTabButton.Tag = "Active";
        PortfolioTabPanel.Visibility = Visibility.Collapsed;
        TerminalTabPanel.Visibility = Visibility.Collapsed;
        StrategyTabPanel.Visibility = Visibility.Visible;
        RenderStrategy();
        UpdateLayout();
        MotionHelper.PlayTabEntrance(StrategyTabPanel, _services.AppSecurityService.IsPrivacyModeEnabled, "investments-sub-strategy");
    }

    internal void SwitchToTerminalTab(string? selectSymbol = null)
    {
        CloseAssetDrawer();
        PortfolioTabButton.Tag = null;
        TerminalTabButton.Tag = "Active";
        StrategyTabButton.Tag = null;
        PortfolioTabPanel.Visibility = Visibility.Collapsed;
        TerminalTabPanel.Visibility = Visibility.Visible;
        StrategyTabPanel.Visibility = Visibility.Collapsed;
        RenderTerminalSidebar(selectSymbol);
        RenderMarketPulseFromCache();
        RenderMarketRadar();
        UpdateLayout();
        MotionHelper.PlayTabEntrance(TerminalTabPanel, _services.AppSecurityService.IsPrivacyModeEnabled, "investments-sub-terminal");
        _ = LoadAndBindTerminalChartAsync();

        if (!_database.IsTestDatabase)
        {
            _ = RefreshWatchlistSilentlyOnTerminalOpenAsync();
            _ = LoadMarketPulseAsync(forceRefresh: false);
            _ = LoadMarketRadarAsync(forceRefresh: false);
            _ = LoadCategoryQuickQuotesAsync(_selectedMarketCategory);
        }
    }

    private async Task RefreshWatchlistSilentlyOnTerminalOpenAsync()
    {
        if (_viewCts.IsCancellationRequested || _viewModel.IsRefreshingPrices)
            return;

        await _viewModel.RefreshWatchlistAsync(_viewCts.Token, forceRefresh: false);
        if (!_viewCts.IsCancellationRequested && TerminalTabPanel?.Visibility == Visibility.Visible)
        {
            foreach (var kvp in _viewModel.QuoteMetadataByKey)
            {
                if (kvp.Value.Price > 0m)
                {
                    _terminalQuickQuotes[kvp.Key] = new MarketPriceQuote(
                        kvp.Value.Symbol,
                        kvp.Value.CurrencyCode,
                        kvp.Value.Price,
                        kvp.Value.SourceName,
                        kvp.Value.LastUpdatedUtc,
                        kvp.Value.PreviousClose,
                        kvp.Value.DailyChangePercent,
                        kvp.Value.DelayBadge,
                        kvp.Value.ResolvedName);
                }
            }
            RenderTerminalSidebar(_selectedTerminalTarget?.Symbol);
            UpdateTerminalHeaderVisuals();
        }
    }

    private void OpenInTerminal_Click(object sender, RoutedEventArgs e)
    {
        var symbol = _viewModel.SelectedHolding?.Symbol;
        SwitchToTerminalTab(symbol);
    }

    private void DrawerProChart_TimeframeRequested(object? sender, string rangeKey)
    {
        _drawerRangeKey = rangeKey;
        _ = LoadAndBindDrawerChartAsync();
    }

    private void TerminalProChart_TimeframeRequested(object? sender, string rangeKey)
    {
        _terminalRangeKey = rangeKey;
        _ = LoadAndBindTerminalChartAsync();
    }

    private async void DrawerRefreshSingle_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedHolding is not { } selected || !DrawerRefreshSingleButton.IsEnabled)
            return;

        DrawerRefreshSingleButton.IsEnabled = false;
        if (RefreshProgressBar is not null) RefreshProgressBar.Visibility = Visibility.Visible;
        try
        {
            await _viewModel.RefreshSingleHoldingAsync(selected.Id, _viewCts.Token);
            SyncFromViewModel();
        }
        finally
        {
            if (RefreshProgressBar is not null) RefreshProgressBar.Visibility = Visibility.Collapsed;
            DrawerRefreshSingleButton.IsEnabled = true;
        }
    }

    private void DrawerTrade_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedHolding is { } holding)
            OpenTradeDialogForHolding(holding);
    }

    private void DrawerEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedHolding is not { } holding)
            return;

        var dialog = new InvestmentEntryWindow(holding, services: _services) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _store.Update(holding.Id, dialog.Result);
            _viewModel.RecordPortfolioSnapshot();
            Refresh();
            RecordsChanged?.Invoke();
            StatusText.Text = $"{dialog.Result.Symbol} güncellendi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yatırım kaydı güncellenemedi.\n\n{ex.Message}",
                "Yatırım Düzenle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RenderAssetDrawer()
    {
        var holding = _viewModel.SelectedHolding;
        if (holding is null)
            return;

        DrawerSymbolText.Text = holding.Symbol;
        DrawerNameText.Text = holding.Name;
        var quote = _viewModel.SelectedHoldingQuote;
        DrawerSourceBadgeText.Text = quote is not null
            ? $"{holding.AssetTypeLabel} · {quote.DelayBadge} · {quote.SourceName} · {quote.LastUpdatedUtc.ToLocalTime():dd.MM HH:mm}"
            : $"{holding.AssetTypeLabel} · Kayıtlı değer";

        DrawerCurrentPriceText.Text = FormatUnitMoney(holding.CurrentPrice, holding.CurrencyCode);

        if (quote?.DailyChangePercent is { } dailyPct)
        {
            var dailySign = dailyPct > 0m ? "+" : string.Empty;
            DrawerDailyChangeText.Text = $"{dailySign}{dailyPct:0.##}%";
            DrawerDailyChangeText.Foreground = dailyPct > 0m
                ? (Brush)FindResource("Theme.Income")
                : dailyPct < 0m
                    ? (Brush)FindResource("Theme.Expense")
                    : (Brush)FindResource("Theme.TextSecondary");
        }
        else
        {
            DrawerDailyChangeText.Text = "—";
            DrawerDailyChangeText.Foreground = (Brush)FindResource("Theme.TextMuted");
        }

        var drawerAssetKey = MarketPriceHistoryStore.BuildAssetKey(holding.Symbol, holding.AssetType, holding.CurrencyCode);
        var symbolChanged = !string.Equals(_lastRenderedDrawerAssetKey, drawerAssetKey, StringComparison.OrdinalIgnoreCase);

        if (_viewModel.TryGetCachedChartSeries(holding.Symbol, holding.AssetType, holding.CurrencyCode, _drawerRangeKey, out var memCached)
            && memCached is not null)
        {
            _drawerChartRequestSeq++;
            _drawerChartCts?.Cancel();
            _drawerChartCts?.Dispose();
            _drawerChartCts = null;
            _lastRenderedDrawerAssetKey = drawerAssetKey;
            UpdateDrawerPeriodMetrics(holding, memCached.History);
            DrawerProChart.SetLoading(false);
            DrawerProChart.SetSeries(
                memCached.History,
                holding.CurrencyCode,
                memCached.HasOhlc,
                memCached.IsIntraday,
                holding.AverageCost > 0m ? holding.AverageCost : null,
                _services.AppSecurityService.IsPrivacyModeEnabled,
                _drawerRangeKey);
            return;
        }

        var drawerDays = _drawerRangeKey switch
        {
            "1G" => 7,
            "1H" => 7,
            "1A" => 30,
            "3A" => 90,
            _ => 365
        };
        var cached = _services.CreateMarketPriceHistoryStore()
            .LoadHistory(holding.Symbol, holding.AssetType, holding.CurrencyCode, drawerDays);
        if (_drawerRangeKey != "1G" && cached.Count >= 2)
        {
            _lastRenderedDrawerAssetKey = drawerAssetKey;
            UpdateDrawerPeriodMetrics(holding, cached);
            DrawerProChart.SetLoading(false);
            DrawerProChart.SetSeries(
                cached,
                holding.CurrencyCode,
                holding.AssetType != InvestmentAssetType.Fund,
                false,
                holding.AverageCost > 0m ? holding.AverageCost : null,
                _services.AppSecurityService.IsPrivacyModeEnabled,
                _drawerRangeKey);
            return;
        }

        if (symbolChanged)
        {
            UpdateDrawerPeriodMetrics(holding, []);
            DrawerProChart.SetSeries(
                [],
                holding.CurrencyCode,
                holding.AssetType != InvestmentAssetType.Fund,
                _drawerRangeKey == "1G",
                holding.AverageCost > 0m ? holding.AverageCost : null,
                _services.AppSecurityService.IsPrivacyModeEnabled,
                _drawerRangeKey);
        }

        _ = LoadAndBindDrawerChartAsync();
    }

    private void UpdateDrawerPeriodMetrics(InvestmentHolding holding, IReadOnlyList<MarketPricePoint> history)
    {
        if (history.Count > 0)
        {
            var periodHigh = history.Max(p => p.EffectiveHigh);
            var periodLow = history.Min(p => p.EffectiveLow);
            DrawerHighText.Text = FormatUnitMoney(periodHigh, holding.CurrencyCode);
            DrawerLowText.Text = FormatUnitMoney(periodLow, holding.CurrencyCode);
        }
        else
        {
            DrawerHighText.Text = FormatUnitMoney(holding.CurrentPrice, holding.CurrencyCode);
            DrawerLowText.Text = FormatUnitMoney(holding.CurrentPrice, holding.CurrencyCode);
        }

        DrawerAvgCostText.Text = FormatUnitMoney(holding.AverageCost, holding.CurrencyCode);
        var pnlSign = holding.ProfitLoss > 0m ? "+" : string.Empty;
        DrawerTotalPnlText.Text = $"{pnlSign}{FormatMoney(holding.ProfitLoss, holding.CurrencyCode)} ({pnlSign}{holding.ReturnPercent:0.#}%)";
        DrawerTotalPnlText.Foreground = holding.ProfitLoss >= 0m
            ? (Brush)FindResource("Theme.Income")
            : (Brush)FindResource("Theme.Expense");
    }

    private async Task LoadAndBindDrawerChartAsync()
    {
        if (_viewModel.SelectedHolding is not { } holding)
            return;

        _drawerChartCts?.Cancel();
        _drawerChartCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_viewCts.Token);
        _drawerChartCts = cts;
        var seq = ++_drawerChartRequestSeq;
        var requestedRangeKey = _drawerRangeKey;
        var assetKey = MarketPriceHistoryStore.BuildAssetKey(holding.Symbol, holding.AssetType, holding.CurrencyCode);

        if (_viewModel.TryGetCachedChartSeries(holding.Symbol, holding.AssetType, holding.CurrencyCode, requestedRangeKey, out var memCached)
            && memCached is not null)
        {
            _lastRenderedDrawerAssetKey = assetKey;
            UpdateDrawerPeriodMetrics(holding, memCached.History);
            DrawerProChart.SetLoading(false);
            DrawerProChart.SetSeries(
                memCached.History,
                holding.CurrencyCode,
                memCached.HasOhlc,
                memCached.IsIntraday,
                holding.AverageCost > 0m ? holding.AverageCost : null,
                _services.AppSecurityService.IsPrivacyModeEnabled,
                requestedRangeKey);
            return;
        }

        if (!string.Equals(_lastRenderedDrawerAssetKey, assetKey, StringComparison.OrdinalIgnoreCase))
        {
            DrawerProChart.SetSeries(
                [],
                holding.CurrencyCode,
                holding.AssetType != InvestmentAssetType.Fund,
                requestedRangeKey == "1G",
                holding.AverageCost > 0m ? holding.AverageCost : null,
                _services.AppSecurityService.IsPrivacyModeEnabled,
                requestedRangeKey);
        }

        DrawerProChart.SetLoading(true);
        try
        {
            var snapshot = await _viewModel.LoadChartSeriesAsync(
                holding.Symbol,
                holding.AssetType,
                holding.CurrencyCode,
                requestedRangeKey,
                cts.Token);

            if (cts.IsCancellationRequested
                || seq != _drawerChartRequestSeq
                || _viewModel.SelectedHolding?.Id != holding.Id
                || !string.Equals(requestedRangeKey, _drawerRangeKey, StringComparison.OrdinalIgnoreCase))
                return;

            if (snapshot is not null)
            {
                _lastRenderedDrawerAssetKey = assetKey;
                UpdateDrawerPeriodMetrics(holding, snapshot.History);
                DrawerProChart.SetSeries(
                    snapshot.History,
                    holding.CurrencyCode,
                    snapshot.HasOhlc,
                    snapshot.IsIntraday,
                    holding.AverageCost > 0m ? holding.AverageCost : null,
                    _services.AppSecurityService.IsPrivacyModeEnabled,
                    requestedRangeKey);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (seq == _drawerChartRequestSeq)
                StatusText.Text = $"Grafik verisi alınamadı: {ex.Message}";
        }
        finally
        {
            if (seq == _drawerChartRequestSeq)
                DrawerProChart.SetLoading(false);
        }
    }

    private void RenderTerminalSidebar(string? preferredSymbol = null)
    {
        if (MarketBrowserList is null || WatchlistBox is null || TerminalPortfolioBox is null)
            return;

        var incomeBrush = (Brush)FindResource("Theme.Income");
        var expenseBrush = (Brush)FindResource("Theme.Expense");
        var neutralBrush = (Brush)FindResource("Theme.TextSecondary");
        var mutedBrush = (Brush)FindResource("Theme.TextMuted");
        var warningBrush = (Brush)FindResource("Theme.Warning");
        var selectedBg = (Brush)FindResource("Theme.SurfaceElevated");

        var watchlist = _viewModel.WatchlistItems;
        var holdings = _viewModel.AllHoldings;

        var marketTabLabel = TryFindResource("Str.Investments.TabMarket")?.ToString() ?? "Piyasa";
        var watchlistTabLabel = TryFindResource("Str.Investments.TabWatchlist")?.ToString() ?? "Takip Listem";
        if (MarketBrowserTabButton is not null)
        {
            MarketBrowserTabButton.Content = $"{marketTabLabel} ({MarketSymbolCatalog.All.Count})";
            MarketBrowserTabButton.Tag = !_isWatchlistTabActive ? "Active" : null;
        }
        if (MyWatchlistTabButton is not null)
        {
            MyWatchlistTabButton.Content = $"{watchlistTabLabel} ({watchlist.Count})";
            MyWatchlistTabButton.Tag = _isWatchlistTabActive ? "Active" : null;
        }

        var isSearchActive = _activeSearchResults is not null && !string.IsNullOrWhiteSpace(TerminalSearchBox?.Text);
        var showMarketBrowser = isSearchActive || !_isWatchlistTabActive;
        if (MarketBrowserPanel is not null)
            MarketBrowserPanel.Visibility = showMarketBrowser ? Visibility.Visible : Visibility.Collapsed;
        if (MyWatchlistPanel is not null)
            MyWatchlistPanel.Visibility = showMarketBrowser ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(preferredSymbol))
        {
            var cleanPreferred = preferredSymbol.Trim();
            var matchedHolding = holdings.FirstOrDefault(h => h.Symbol.Equals(cleanPreferred, StringComparison.OrdinalIgnoreCase));
            var matchedWatch = watchlist.FirstOrDefault(w => w.Symbol.Equals(cleanPreferred, StringComparison.OrdinalIgnoreCase));
            var matchedCatalog = MarketSymbolCatalog.Find(cleanPreferred);
            if (matchedHolding is not null)
                _selectedTerminalTarget = TerminalSelectionTarget.FromHolding(matchedHolding);
            else if (matchedWatch is not null)
                _selectedTerminalTarget = TerminalSelectionTarget.FromWatchlist(matchedWatch);
            else if (matchedCatalog is not null)
                _selectedTerminalTarget = new TerminalSelectionTarget(matchedCatalog.Symbol, matchedCatalog.DisplayName, matchedCatalog.AssetType, matchedCatalog.DefaultCurrency, null, null);
        }

        if (_selectedTerminalTarget is null)
        {
            if (watchlist.Count > 0)
                _selectedTerminalTarget = TerminalSelectionTarget.FromWatchlist(watchlist[0]);
            else if (holdings.Count > 0)
                _selectedTerminalTarget = TerminalSelectionTarget.FromHolding(holdings[0]);
            else if (MarketSymbolCatalog.All.Count > 0)
            {
                var first = MarketSymbolCatalog.All[0];
                _selectedTerminalTarget = new TerminalSelectionTarget(first.Symbol, first.DisplayName, first.AssetType, first.DefaultCurrency, null, null);
            }
        }

        var starredKeys = new HashSet<string>(
            watchlist.Select(w => BuildStarKey(w.Symbol, w.AssetType)),
            StringComparer.OrdinalIgnoreCase);

        var addStarTooltip = TryFindResource("Str.Investments.StarAddTooltip")?.ToString() ?? "Takip listesine ekle";
        var removeStarTooltip = TryFindResource("Str.Investments.StarRemoveTooltip")?.ToString() ?? "Takip listesinden çıkar";

        // Build "Piyasa" rows (either active search results or selected category catalog slice)
        IEnumerable<(string Symbol, string Name, InvestmentAssetType AssetType, string Currency, string Group, decimal? LivePrice, decimal? LivePct)> browserSource;
        if (isSearchActive && _activeSearchResults is not null)
        {
            browserSource = _activeSearchResults.Select(r => (
                r.Symbol,
                r.DisplayName,
                r.AssetType,
                r.CurrencyCode,
                r.MarketGroup,
                r.LivePrice,
                r.DailyChangePercent));
        }
        else
        {
            var catalogEntries = _selectedMarketCategory is { } cat
                ? MarketSymbolCatalog.GetByCategory(cat)
                : MarketSymbolCatalog.All;
            browserSource = catalogEntries.Select(e => (
                e.Symbol,
                e.DisplayName,
                e.AssetType,
                e.DefaultCurrency,
                e.MarketGroup,
                (decimal?)null,
                (decimal?)null));
        }

        var browserRows = new List<MarketBrowserRowVm>();
        foreach (var item in browserSource)
        {
            var assetKey = MarketPriceHistoryStore.BuildAssetKey(item.Symbol, item.AssetType, item.Currency);
            _terminalQuickQuotes.TryGetValue(assetKey, out var quickQuote);
            var meta = _viewModel.TryGetQuoteMetadata(item.Symbol, item.AssetType, item.Currency);
            var spark = _viewModel.TryGetSparkline(item.Symbol, item.AssetType, item.Currency);

            decimal? price = quickQuote?.Price is > 0m
                ? quickQuote.Price
                : item.LivePrice is > 0m
                    ? item.LivePrice
                    : meta?.Price is > 0m
                        ? meta.Price
                        : spark.Count > 0 ? spark[^1].ClosePrice : null;

            decimal? dailyPct = quickQuote?.DailyChangePercent
                ?? item.LivePct
                ?? meta?.DailyChangePercent;
            if (dailyPct is null && spark.Count >= 2 && spark[^2].ClosePrice > 0m)
                dailyPct = ((spark[^1].ClosePrice - spark[^2].ClosePrice) / spark[^2].ClosePrice) * 100m;

            var priceDisplay = price is > 0m ? FormatPublicUnitMoney(price.Value, item.Currency) : "—";
            var dailyDisplay = dailyPct is { } pct
                ? $"{(pct > 0m ? "+" : string.Empty)}{pct:0.##}%"
                : string.Empty;
            var trendBrush = dailyPct switch
            {
                > 0m => incomeBrush,
                < 0m => expenseBrush,
                _ => mutedBrush
            };

            var isStarred = starredKeys.Contains(BuildStarKey(item.Symbol, item.AssetType));
            var isSelected = _selectedTerminalTarget is { } cur
                && cur.Symbol.Equals(item.Symbol, StringComparison.OrdinalIgnoreCase)
                && cur.AssetType == item.AssetType
                && cur.CurrencyCode.Equals(item.Currency, StringComparison.OrdinalIgnoreCase);

            browserRows.Add(new MarketBrowserRowVm(
                item.Symbol,
                item.Name,
                item.Group,
                item.AssetType,
                item.Currency,
                priceDisplay,
                dailyDisplay,
                trendBrush,
                isSelected ? selectedBg : Brushes.Transparent,
                isStarred,
                isStarred ? "★" : "☆",
                isStarred ? warningBrush : mutedBrush,
                isStarred ? removeStarTooltip : addStarTooltip));
        }

        // Build "Takip Listem" & "Portföy Varlıkları" rows
        TerminalAssetRowVm BuildWatchRow(
            string symbol,
            string name,
            InvestmentAssetType assetType,
            string currencyCode,
            decimal? fallbackPrice,
            WatchlistItem? watch,
            InvestmentHolding? holding)
        {
            var assetKey = MarketPriceHistoryStore.BuildAssetKey(symbol, assetType, currencyCode);
            _terminalQuickQuotes.TryGetValue(assetKey, out var quickQuote);
            var quote = _viewModel.TryGetQuoteMetadata(symbol, assetType, currencyCode);
            var spark = _viewModel.TryGetSparkline(symbol, assetType, currencyCode);
            var price = quickQuote?.Price ?? quote?.Price ?? fallbackPrice ?? (spark.Count > 0 ? spark[^1].ClosePrice : 0m);
            var dailyPct = quickQuote?.DailyChangePercent ?? quote?.DailyChangePercent;
            if (dailyPct is null && spark.Count >= 2 && spark[^2].ClosePrice > 0m)
                dailyPct = ((spark[^1].ClosePrice - spark[^2].ClosePrice) / spark[^2].ClosePrice) * 100m;

            var (sparkStroke, _, _, _, _) = BuildSparklineVisual(spark, incomeBrush, expenseBrush, width: 46d, height: 18d);
            var trendBrush = dailyPct switch
            {
                > 0m => incomeBrush,
                < 0m => expenseBrush,
                _ => spark.Count >= 2 && spark[^1].ClosePrice >= spark[0].ClosePrice ? incomeBrush : neutralBrush
            };
            var priceDisplay = price > 0m ? FormatPublicUnitMoney(price, currencyCode) : "—";
            var dailyDisplay = dailyPct is { } pct
                ? $"{(pct > 0m ? "+" : string.Empty)}{pct:0.##}%"
                : "—";
            var isSelected = _selectedTerminalTarget is { } cur
                && cur.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)
                && cur.AssetType == assetType
                && cur.CurrencyCode.Equals(currencyCode, StringComparison.OrdinalIgnoreCase);

            return new TerminalAssetRowVm(
                symbol,
                name,
                InvestmentAssetTypes.ToLabel(assetType),
                assetType,
                currencyCode,
                priceDisplay,
                dailyDisplay,
                sparkStroke,
                trendBrush,
                isSelected ? selectedBg : Brushes.Transparent,
                watch?.Id ?? 0,
                watch is not null ? Visibility.Visible : Visibility.Collapsed,
                watch,
                holding);
        }

        var filteredWatchlist = FilterWatchlistItems(watchlist);
        var watchRows = filteredWatchlist
            .Select(w =>
            {
                var matchingHolding = holdings.FirstOrDefault(h =>
                    h.Symbol.Equals(w.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == w.AssetType);
                return BuildWatchRow(w.Symbol, w.Name, w.AssetType, w.CurrencyCode, matchingHolding?.CurrentPrice, w, matchingHolding);
            })
            .ToList();

        var portfolioRows = holdings
            .Select(h => BuildWatchRow(h.Symbol, h.Name, h.AssetType, h.CurrencyCode, h.CurrentPrice, null, h))
            .ToList();

        if (TerminalListSummaryText is not null)
        {
            var isEn = LocalizationManager.CurrentLanguageCode.StartsWith("en", StringComparison.OrdinalIgnoreCase);
            if (isSearchActive)
            {
                TerminalListSummaryText.Text = isEn
                    ? $"Search · {browserRows.Count} results"
                    : $"Arama · {browserRows.Count} sonuç";
            }
            else if (showMarketBrowser)
            {
                TerminalListSummaryText.Text = FormatCategorySummary(_selectedMarketCategory, browserRows.Count, isEn);
            }
            else
            {
                TerminalListSummaryText.Text = FormatCategorySummary(_selectedMarketCategory, watchRows.Count, isEn);
            }
        }

        _syncingMarketBrowserSelection = true;
        _syncingTerminalSelection = true;
        try
        {
            MarketBrowserList.ItemsSource = browserRows;
            if (MarketBrowserEmptyText is not null)
                MarketBrowserEmptyText.Visibility = browserRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MarketBrowserList.SelectedItem = browserRows.FirstOrDefault(r => r.RowBackground == selectedBg);

            WatchlistBox.ItemsSource = watchRows;
            if (WatchlistFilterEmptyText is not null)
                WatchlistFilterEmptyText.Visibility = watchRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TerminalPortfolioBox.ItemsSource = portfolioRows;
            if (TerminalPortfolioDivider is not null)
                TerminalPortfolioDivider.Visibility = portfolioRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TerminalPortfolioHeaderText.Visibility = portfolioRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TerminalPortfolioBox.Visibility = portfolioRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            WatchlistBox.SelectedItem = watchRows.FirstOrDefault(r => r.RowBackground == selectedBg);
            TerminalPortfolioBox.SelectedItem = WatchlistBox.SelectedItem is null
                ? portfolioRows.FirstOrDefault(r => r.RowBackground == selectedBg)
                : null;
        }
        finally
        {
            _syncingMarketBrowserSelection = false;
            _syncingTerminalSelection = false;
        }

        UpdateTerminalHeaderVisuals();
    }

    private IReadOnlyList<WatchlistItem> FilterWatchlistItems(IReadOnlyList<WatchlistItem> watchlist)
    {
        if (_legacyWatchlistAssetTypeFilter is { } legacyType)
        {
            return watchlist.Where(w =>
                w.AssetType == legacyType
                && (legacyType != InvestmentAssetType.Stock || !MarketSymbolCatalog.IsIndexSymbol(w.Symbol))).ToList();
        }

        if (_selectedMarketCategory is not { } cat)
            return watchlist;

        return watchlist.Where(w =>
        {
            var entry = MarketSymbolCatalog.Find(w.Symbol, w.AssetType);
            if (entry is not null)
                return entry.Category == cat;

            return cat switch
            {
                MarketCatalogCategory.GlobalIndex => MarketSymbolCatalog.IsIndexSymbol(w.Symbol),
                MarketCatalogCategory.BistStock => w.AssetType == InvestmentAssetType.Stock && !MarketSymbolCatalog.IsIndexSymbol(w.Symbol) && w.CurrencyCode.Equals("TRY", StringComparison.OrdinalIgnoreCase),
                MarketCatalogCategory.UsStockAndEtf => w.AssetType == InvestmentAssetType.Stock && !MarketSymbolCatalog.IsIndexSymbol(w.Symbol) && !w.CurrencyCode.Equals("TRY", StringComparison.OrdinalIgnoreCase),
                MarketCatalogCategory.Crypto => w.AssetType == InvestmentAssetType.Crypto,
                MarketCatalogCategory.GoldAndCommodity => w.AssetType == InvestmentAssetType.GoldCommodity,
                MarketCatalogCategory.CurrencyAndPair => w.AssetType == InvestmentAssetType.Currency,
                MarketCatalogCategory.TefasFund => w.AssetType == InvestmentAssetType.Fund,
                MarketCatalogCategory.FixedIncome => w.AssetType == InvestmentAssetType.FixedIncome,
                _ => true
            };
        }).ToList();
    }

    private static string BuildStarKey(string symbol, InvestmentAssetType assetType) =>
        $"{symbol.Trim().ToUpperInvariant()}|{(int)assetType}";

    private static string FormatCategorySummary(MarketCatalogCategory? category, int count, bool isEn) => category switch
    {
        MarketCatalogCategory.BistStock => isEn ? $"BIST · {count} stocks" : $"BIST · {count} hisse",
        MarketCatalogCategory.UsStockAndEtf => isEn ? $"US · {count} assets" : $"ABD · {count} varlık",
        MarketCatalogCategory.Crypto => isEn ? $"Crypto · {count} assets" : $"Kripto · {count} varlık",
        MarketCatalogCategory.GoldAndCommodity => isEn ? $"Gold & Comm. · {count} assets" : $"Altın & Emtia · {count} varlık",
        MarketCatalogCategory.CurrencyAndPair => isEn ? $"FX · {count} pairs" : $"Döviz · {count} parite",
        MarketCatalogCategory.TefasFund => isEn ? $"TEFAS · {count} funds" : $"Fon · {count} varlık",
        MarketCatalogCategory.GlobalIndex => isEn ? $"Indices · {count} items" : $"Endeks · {count} varlık",
        MarketCatalogCategory.FixedIncome => isEn ? $"Fixed Income · {count} items" : $"Tahvil · {count} varlık",
        _ => isEn ? $"All · {count} assets" : $"Tümü · {count} varlık"
    };

    private void MarketBrowserTab_Click(object sender, RoutedEventArgs e) => SwitchTerminalSidebarMode(showWatchlist: false);

    private void MyWatchlistTab_Click(object sender, RoutedEventArgs e) => SwitchTerminalSidebarMode(showWatchlist: true);

    internal void SwitchTerminalSidebarMode(bool showWatchlist)
    {
        _isWatchlistTabActive = showWatchlist;
        RenderTerminalSidebar();
        if (!showWatchlist && !_database.IsTestDatabase)
            _ = LoadCategoryQuickQuotesAsync(_selectedMarketCategory);
    }

    private void WatchFilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var param = btn.CommandParameter as string;
        MarketCatalogCategory? category = !string.IsNullOrWhiteSpace(param) && Enum.TryParse<MarketCatalogCategory>(param, out var parsed)
            ? parsed
            : null;
        SetMarketCategoryFilter(category);
    }

    internal void SetMarketCategoryFilter(MarketCatalogCategory? category)
    {
        _selectedMarketCategory = category;
        _legacyWatchlistAssetTypeFilter = null;
        SyncWatchlistFilterChipUi();
        RenderTerminalSidebar();
        if (!_database.IsTestDatabase && !_isWatchlistTabActive)
            _ = LoadCategoryQuickQuotesAsync(category);
    }

    internal void SetWatchlistIndexFilter() => SetMarketCategoryFilter(MarketCatalogCategory.GlobalIndex);

    internal void SetWatchlistTypeFilter(InvestmentAssetType? assetType)
    {
        _legacyWatchlistAssetTypeFilter = assetType;
        _selectedMarketCategory = assetType switch
        {
            InvestmentAssetType.Stock => MarketCatalogCategory.BistStock,
            InvestmentAssetType.Crypto => MarketCatalogCategory.Crypto,
            InvestmentAssetType.GoldCommodity => MarketCatalogCategory.GoldAndCommodity,
            InvestmentAssetType.Currency => MarketCatalogCategory.CurrencyAndPair,
            InvestmentAssetType.Fund => MarketCatalogCategory.TefasFund,
            InvestmentAssetType.FixedIncome => MarketCatalogCategory.FixedIncome,
            _ => null
        };
        SyncWatchlistFilterChipUi();
        RenderTerminalSidebar();
        if (!_database.IsTestDatabase && !_isWatchlistTabActive)
            _ = LoadCategoryQuickQuotesAsync(_selectedMarketCategory);
    }

    private void SyncWatchlistFilterChipUi()
    {
        if (WatchFilterAllButton is null) return;
        WatchFilterAllButton.Tag = _selectedMarketCategory is null ? "Active" : null;
        if (WatchFilterBistButton is not null)
            WatchFilterBistButton.Tag = _selectedMarketCategory == MarketCatalogCategory.BistStock ? "Active" : null;
        if (WatchFilterUsButton is not null)
            WatchFilterUsButton.Tag = _selectedMarketCategory == MarketCatalogCategory.UsStockAndEtf ? "Active" : null;
        WatchFilterCryptoButton.Tag = _selectedMarketCategory == MarketCatalogCategory.Crypto ? "Active" : null;
        WatchFilterGoldButton.Tag = _selectedMarketCategory == MarketCatalogCategory.GoldAndCommodity ? "Active" : null;
        WatchFilterCurrencyButton.Tag = _selectedMarketCategory == MarketCatalogCategory.CurrencyAndPair ? "Active" : null;
        WatchFilterFundButton.Tag = _selectedMarketCategory == MarketCatalogCategory.TefasFund ? "Active" : null;
        if (WatchFilterIndexButton is not null)
            WatchFilterIndexButton.Tag = _selectedMarketCategory == MarketCatalogCategory.GlobalIndex ? "Active" : null;
    }

    private async Task LoadCategoryQuickQuotesAsync(MarketCatalogCategory? category)
    {
        if (_database.IsTestDatabase || _viewCts.IsCancellationRequested)
            return;

        _categoryQuotesCts?.Cancel();
        _categoryQuotesCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_viewCts.Token);
        _categoryQuotesCts = cts;
        var seq = ++_categoryQuotesSeq;

        if (TerminalQuickPriceStatusText is not null)
            TerminalQuickPriceStatusText.Text = "...";

        try
        {
            var quotes = await _services.MarketDiscoveryService.GetCategoryQuickQuotesAsync(category, maxLiveFetchCount: 12, cts.Token);
            if (cts.IsCancellationRequested || seq != _categoryQuotesSeq || TerminalTabPanel?.Visibility != Visibility.Visible)
                return;

            var updated = false;
            foreach (var kvp in quotes)
            {
                if (kvp.Value.Price > 0m)
                {
                    _terminalQuickQuotes[kvp.Key] = kvp.Value;
                    updated = true;
                }
            }

            if (updated)
                RenderTerminalSidebar();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch
        {
            // Keep cached/placeholder rows silently
        }
        finally
        {
            if (seq == _categoryQuotesSeq && TerminalQuickPriceStatusText is not null)
                TerminalQuickPriceStatusText.Text = string.Empty;
        }
    }

    private static bool IsSameTerminalTarget(TerminalSelectionTarget a, TerminalSelectionTarget b) =>
        a.Symbol.Equals(b.Symbol, StringComparison.OrdinalIgnoreCase)
        && a.AssetType == b.AssetType
        && a.CurrencyCode.Equals(b.CurrencyCode, StringComparison.OrdinalIgnoreCase);

    private void UpdateTerminalHeaderVisuals(MarketPriceQuote? quoteOverride = null)
    {
        if (_selectedTerminalTarget is not { } target)
        {
            TerminalSymbolText.Text = "—";
            TerminalNameText.Text = "Takip listesi veya portföyden bir varlık seçin";
            TerminalSourceText.Text = string.Empty;
            TerminalPriceText.Text = "—";
            TerminalChangeText.Text = string.Empty;
            TerminalAvgCostText.Text = string.Empty;
            return;
        }

        var matchingHolding = target.Holding ?? _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(target.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == target.AssetType);
        var quote = quoteOverride is not null
            ? new MarketQuoteMetadata(
                quoteOverride.Symbol,
                target.AssetType,
                quoteOverride.CurrencyCode,
                quoteOverride.Price,
                quoteOverride.PreviousClose,
                quoteOverride.DailyChangePercent,
                quoteOverride.Source,
                quoteOverride.DelayBadge,
                quoteOverride.UpdatedAtUtc,
                quoteOverride.ResolvedName)
            : _viewModel.TryGetQuoteMetadata(target.Symbol, target.AssetType, target.CurrencyCode);
        var spark = _viewModel.TryGetSparkline(target.Symbol, target.AssetType, target.CurrencyCode);

        TerminalSymbolText.Text = target.Symbol;
        TerminalNameText.Text = quote?.ResolvedName ?? matchingHolding?.Name ?? target.Name;
        TerminalSourceText.Text = quote is not null
            ? $"{InvestmentAssetTypes.ToLabel(target.AssetType)} · {quote.DelayBadge} · {quote.SourceName} · {quote.LastUpdatedUtc.ToLocalTime():dd.MM HH:mm}"
            : $"{InvestmentAssetTypes.ToLabel(target.AssetType)} · {target.CurrencyCode}";

        var price = quote?.Price ?? matchingHolding?.CurrentPrice ?? (spark.Count > 0 ? spark[^1].ClosePrice : 0m);
        TerminalPriceText.Text = price > 0m ? FormatUnitMoney(price, target.CurrencyCode) : "—";

        if (quote?.DailyChangePercent is { } dailyPct)
        {
            var sign = dailyPct > 0m ? "+" : string.Empty;
            TerminalChangeText.Text = $"{sign}{dailyPct:0.##}%";
            TerminalChangeText.Foreground = dailyPct >= 0m
                ? (Brush)FindResource("Theme.Income")
                : (Brush)FindResource("Theme.Expense");
        }
        else
        {
            TerminalChangeText.Text = string.Empty;
        }

        TerminalAvgCostText.Text = matchingHolding is { AverageCost: > 0m }
            ? $"Ort. Maliyet: {FormatUnitMoney(matchingHolding.AverageCost, matchingHolding.CurrencyCode)}"
            : string.Empty;

        AddOrTradeFromTerminalButton.Content = matchingHolding is not null
            ? "Alım / Satım Ekle"
            : TryFindResource("Str.Investments.AddToPortfolioBtn")?.ToString() ?? "+ Portföye Ekle";
    }

    internal Task RequestTerminalTimeframeAsync(string rangeKey)
    {
        _terminalRangeKey = rangeKey;
        return LoadAndBindTerminalChartAsync();
    }

    internal async Task LoadAndBindTerminalChartAsync(bool forceLive = false)
    {
        _terminalChartCts?.Cancel();
        _terminalChartCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_viewCts.Token);
        _terminalChartCts = cts;
        var seq = ++_terminalChartRequestSeq;
        var requestedRangeKey = _terminalRangeKey;

        if (_selectedTerminalTarget is not { } target)
        {
            _lastRenderedTerminalAssetKey = null;
            ResetTerminalStatsStrip();
            TerminalProChart.SetLoading(false);
            TerminalProChart.SetSeries([], "TRY", false, false, null, _services.AppSecurityService.IsPrivacyModeEnabled, requestedRangeKey);
            return;
        }

        UpdateTerminalHeaderVisuals();
        var matchingHolding = target.Holding ?? _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(target.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == target.AssetType);
        var avgCost = matchingHolding is { AverageCost: > 0m } ? matchingHolding.AverageCost : (decimal?)null;
        var isPrivacy = _services.AppSecurityService.IsPrivacyModeEnabled;
        var targetKey = MarketPriceHistoryStore.BuildAssetKey(target.Symbol, target.AssetType, target.CurrencyCode);

        // 1. Instant 0ms hit from 90s in-memory OHLCV cache
        if (!forceLive && _viewModel.TryGetCachedChartSeries(target.Symbol, target.AssetType, target.CurrencyCode, requestedRangeKey, out var memCached)
            && memCached is not null)
        {
            _lastRenderedTerminalAssetKey = targetKey;
            UpdateTerminalHeaderVisuals(memCached.Quote);
            UpdateTerminalStatsStripFromHistory(target, memCached.History, memCached.Quote);
            TerminalProChart.SetLoading(false);
            TerminalProChart.SetSeries(
                memCached.History,
                target.CurrencyCode,
                memCached.HasOhlc,
                memCached.IsIntraday,
                avgCost,
                isPrivacy,
                requestedRangeKey);
            if (!_database.IsTestDatabase)
                _ = EnrichTerminalStatsAsync(target, memCached.History, seq, cts.Token);
            return;
        }

        var days = requestedRangeKey switch
        {
            "1G" => target.AssetType == InvestmentAssetType.Fund ? 30 : 7,
            "1H" => target.AssetType == InvestmentAssetType.Fund ? 30 : 7,
            "1A" => 30,
            "3A" => 90,
            _ => 365
        };

        var cached = _services.CreateMarketPriceHistoryStore()
            .LoadHistory(target.Symbol, target.AssetType, target.CurrencyCode, days);
        if (!forceLive && cached.Count >= 2 && (requestedRangeKey != "1G" || target.AssetType == InvestmentAssetType.Fund))
        {
            var meta = _viewModel.TryGetQuoteMetadata(target.Symbol, target.AssetType, target.CurrencyCode);
            var quote = new MarketPriceQuote(
                target.Symbol,
                target.CurrencyCode,
                meta?.Price ?? cached[^1].ClosePrice,
                meta?.SourceName ?? "Önbellek",
                meta?.LastUpdatedUtc ?? DateTime.UtcNow,
                meta?.PreviousClose,
                meta?.DailyChangePercent,
                meta?.DelayBadge ?? "Kayıtlı",
                meta?.ResolvedName);
            _services.ChartSeriesCache.Set(target.Symbol, target.AssetType, target.CurrencyCode, requestedRangeKey,
                new MarketAssetSnapshot(quote, cached, target.AssetType != InvestmentAssetType.Fund, false));

            _lastRenderedTerminalAssetKey = targetKey;
            UpdateTerminalHeaderVisuals(quote);
            UpdateTerminalStatsStripFromHistory(target, cached, quote);
            TerminalProChart.SetLoading(false);
            TerminalProChart.SetSeries(
                cached,
                target.CurrencyCode,
                target.AssetType != InvestmentAssetType.Fund,
                false,
                avgCost,
                isPrivacy,
                requestedRangeKey);
            if (!_database.IsTestDatabase)
                _ = EnrichTerminalStatsAsync(target, cached, seq, cts.Token);
            return;
        }

        // Switching to a new symbol on cache miss: clear old OHLC/indicators AND stats strip immediately so stale data never sticks
        if (!string.Equals(_lastRenderedTerminalAssetKey, targetKey, StringComparison.OrdinalIgnoreCase))
        {
            ResetTerminalStatsStrip();
            TerminalProChart.SetSeries(
                [],
                target.CurrencyCode,
                target.AssetType != InvestmentAssetType.Fund,
                requestedRangeKey == "1G",
                avgCost,
                isPrivacy,
                requestedRangeKey);
        }

        TerminalProChart.SetLoading(true);
        try
        {
            var snapshot = await _viewModel.LoadChartSeriesAsync(
                target.Symbol,
                target.AssetType,
                target.CurrencyCode,
                requestedRangeKey,
                bypassCache: forceLive,
                cts.Token);

            if (cts.IsCancellationRequested
                || seq != _terminalChartRequestSeq
                || _selectedTerminalTarget is null
                || !IsSameTerminalTarget(_selectedTerminalTarget, target)
                || !string.Equals(requestedRangeKey, _terminalRangeKey, StringComparison.OrdinalIgnoreCase))
                return;

            if (snapshot is not null)
            {
                _lastRenderedTerminalAssetKey = targetKey;
                if (snapshot.Quote.Price > 0m)
                    _terminalQuickQuotes[targetKey] = snapshot.Quote;
                RenderTerminalSidebar();
                UpdateTerminalHeaderVisuals(snapshot.Quote);
                UpdateTerminalStatsStripFromHistory(target, snapshot.History, snapshot.Quote);
                TerminalProChart.SetSeries(
                    snapshot.History,
                    target.CurrencyCode,
                    snapshot.HasOhlc,
                    snapshot.IsIntraday,
                    avgCost,
                    _services.AppSecurityService.IsPrivacyModeEnabled,
                    requestedRangeKey);
                if (!_database.IsTestDatabase)
                    _ = EnrichTerminalStatsAsync(target, snapshot.History, seq, cts.Token);
            }
            else if (cached.Count > 0)
            {
                _lastRenderedTerminalAssetKey = targetKey;
                UpdateTerminalStatsStripFromHistory(target, cached, null);
                TerminalProChart.SetSeries(
                    cached,
                    target.CurrencyCode,
                    target.AssetType != InvestmentAssetType.Fund,
                    false,
                    avgCost,
                    _services.AppSecurityService.IsPrivacyModeEnabled,
                    requestedRangeKey);
            }
            else
            {
                _lastRenderedTerminalAssetKey = targetKey;
                ResetTerminalStatsStrip();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (seq == _terminalChartRequestSeq)
                StatusText.Text = $"Terminal grafik verisi alınamadı: {ex.Message}";
        }
        finally
        {
            if (seq == _terminalChartRequestSeq)
                TerminalProChart.SetLoading(false);
        }
    }

    private void MarketBrowserList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingMarketBrowserSelection || MarketBrowserList.SelectedItem is not MarketBrowserRowVm row)
            return;

        if (row.AssetType == InvestmentAssetType.Fund && _selectedMarketCategory == MarketCatalogCategory.TefasFund)
            CancelCategoryQuotesQueue();

        var matchingWatch = _viewModel.WatchlistItems.FirstOrDefault(w =>
            w.Symbol.Equals(row.Symbol, StringComparison.OrdinalIgnoreCase) && w.AssetType == row.AssetType);
        var matchingHolding = _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(row.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == row.AssetType);
        _selectedTerminalTarget = new TerminalSelectionTarget(row.Symbol, row.Name, row.AssetType, row.CurrencyCode, matchingWatch, matchingHolding);
        RenderTerminalSidebar();
        _ = LoadAndBindTerminalChartAsync();
    }

    private void CancelCategoryQuotesQueue()
    {
        _categoryQuotesSeq++;
        _categoryQuotesCts?.Cancel();
        if (TerminalQuickPriceStatusText is not null)
            TerminalQuickPriceStatusText.Text = string.Empty;
    }

    private void ToggleFavoriteStar_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: MarketBrowserRowVm row })
            return;

        ToggleWatchlistStarForSymbol(row.Symbol, row.Name, row.AssetType, row.CurrencyCode);
    }

    internal bool ToggleWatchlistStarForSymbol(string symbol, string displayName, InvestmentAssetType assetType, string currencyCode)
    {
        var existing = _viewModel.WatchlistItems.FirstOrDefault(w =>
            w.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && w.AssetType == assetType);
        if (existing is not null)
        {
            _viewModel.RemoveWatchlistSymbol(symbol, assetType);
            if (_selectedTerminalTarget is not null
                && _selectedTerminalTarget.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)
                && _selectedTerminalTarget.AssetType == assetType)
            {
                _selectedTerminalTarget = _selectedTerminalTarget with { Watch = null };
            }
            RenderTerminalSidebar();
            StatusText.Text = $"{symbol} takip listesinden çıkarıldı.";
            return false;
        }

        try
        {
            _viewModel.AddWatchlistItem(new WatchlistItemInput(symbol, displayName, assetType, currencyCode));
            RenderTerminalSidebar();
            StatusText.Text = $"{symbol} takip listesine eklendi.";
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            return false;
        }
    }

    private void WatchlistBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTerminalSelection || WatchlistBox.SelectedItem is not TerminalAssetRowVm row)
            return;

        if (row.AssetType == InvestmentAssetType.Fund && _selectedMarketCategory == MarketCatalogCategory.TefasFund)
            CancelCategoryQuotesQueue();

        _selectedTerminalTarget = row.Watch is not null
            ? TerminalSelectionTarget.FromWatchlist(row.Watch)
            : new TerminalSelectionTarget(row.Symbol, row.Name, row.AssetType, row.CurrencyCode, null, row.Holding);
        RenderTerminalSidebar();
        _ = LoadAndBindTerminalChartAsync();
    }

    private void TerminalPortfolioBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTerminalSelection || TerminalPortfolioBox.SelectedItem is not TerminalAssetRowVm row)
            return;

        _selectedTerminalTarget = row.Holding is not null
            ? TerminalSelectionTarget.FromHolding(row.Holding)
            : new TerminalSelectionTarget(row.Symbol, row.Name, row.AssetType, row.CurrencyCode, row.Watch, null);
        RenderTerminalSidebar();
        _ = LoadAndBindTerminalChartAsync();
    }

    internal Task PreviewWatchCatalogSelectionAsync()
    {
        if (_pendingTestCatalogEntry is not { } entry)
            return Task.CompletedTask;

        var matchingWatch = _viewModel.WatchlistItems.FirstOrDefault(w =>
            w.Symbol.Equals(entry.Symbol, StringComparison.OrdinalIgnoreCase) && w.AssetType == entry.AssetType);
        var matchingHolding = _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(entry.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == entry.AssetType);
        _selectedTerminalTarget = new TerminalSelectionTarget(
            entry.Symbol,
            entry.DisplayName,
            entry.AssetType,
            entry.DefaultCurrency,
            matchingWatch,
            matchingHolding);
        RenderTerminalSidebar();
        return LoadAndBindTerminalChartAsync();
    }

    internal void SelectWatchCatalogForTest(InvestmentAssetType assetType, string symbol)
    {
        _pendingTestCatalogEntry = MarketSymbolCatalog.Find(symbol, assetType);
        if (assetType is InvestmentAssetType.Stock or InvestmentAssetType.Crypto or InvestmentAssetType.GoldCommodity or InvestmentAssetType.Currency or InvestmentAssetType.Fund)
            SetWatchlistTypeFilter(assetType);
    }

    private void RemoveWatchlistItem_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button btn)
            return;

        if (btn.Tag is TerminalAssetRowVm row)
        {
            if (row.WatchlistId > 0)
                _viewModel.RemoveWatchlistItem(row.WatchlistId);
            _viewModel.RemoveWatchlistSymbol(row.Symbol, row.AssetType);
            if (_selectedTerminalTarget is not null
                && _selectedTerminalTarget.Symbol.Equals(row.Symbol, StringComparison.OrdinalIgnoreCase)
                && _selectedTerminalTarget.AssetType == row.AssetType)
            {
                _selectedTerminalTarget = _selectedTerminalTarget with { Watch = null };
            }
            RenderTerminalSidebar();
            StatusText.Text = $"{row.Symbol} takip listesinden çıkarıldı.";
            return;
        }

        if (btn.Tag is int id && id > 0)
        {
            _viewModel.RemoveWatchlistItem(id);
            if (_selectedTerminalTarget?.Watch?.Id == id)
                _selectedTerminalTarget = _selectedTerminalTarget with { Watch = null };
            RenderTerminalSidebar();
            StatusText.Text = "Sembol takip listesinden çıkarıldı.";
        }
    }

    private async void TerminalRefreshSingle_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTerminalTarget is not { } target || !TerminalRefreshSingleButton.IsEnabled)
            return;

        TerminalRefreshSingleButton.IsEnabled = false;
        if (RefreshProgressBar is not null) RefreshProgressBar.Visibility = Visibility.Visible;
        try
        {
            var matchingHolding = target.Holding ?? _viewModel.AllHoldings.FirstOrDefault(h =>
                h.Symbol.Equals(target.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == target.AssetType);
            if (matchingHolding is not null)
            {
                await _viewModel.RefreshSingleHoldingAsync(matchingHolding.Id, _viewCts.Token);
                SyncFromViewModel();
            }
            else
            {
                await LoadAndBindTerminalChartAsync(forceLive: true);
            }
        }
        finally
        {
            if (RefreshProgressBar is not null) RefreshProgressBar.Visibility = Visibility.Collapsed;
            TerminalRefreshSingleButton.IsEnabled = true;
        }
    }

    private void AddOrTradeFromTerminal_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTerminalTarget is not { } target)
        {
            NewHolding_Click(sender, e);
            return;
        }

        var matchingHolding = target.Holding ?? _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(target.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == target.AssetType);
        if (matchingHolding is not null)
        {
            OpenTradeDialogForHolding(matchingHolding);
            return;
        }

        var quote = _viewModel.TryGetQuoteMetadata(target.Symbol, target.AssetType, target.CurrencyCode);
        var watchItem = target.Watch ?? new WatchlistItem(0, _workspaceContext.WorkspaceId, target.Symbol, target.Name, target.AssetType, target.CurrencyCode, DateTime.UtcNow);
        var dialog = new InvestmentEntryWindow(
            existing: null,
            focusPriceOnly: false,
            services: _services,
            prefillFromWatchlist: watchItem,
            prefillPrice: quote?.Price)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.Result is null)
            return;

        try
        {
            _store.Create(dialog.Result);
            _viewModel.RecordPortfolioSnapshot();
            Refresh();
            RecordsChanged?.Invoke();
            SwitchToTerminalTab(dialog.Result.Symbol);
            StatusText.Text = $"{dialog.Result.Symbol} portföye eklendi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yatırım kaydı eklenemedi.\n\n{ex.Message}",
                "Portföye Ekle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string FormatMoney(decimal amount, string currency) =>
        _services.AppSecurityService.IsPrivacyModeEnabled
            ? _services.AppSecurityService.FormatMoney(amount, currency)
            : currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
                ? amount.ToString("C2", Tr)
                : $"{amount.ToString("N2", Tr)} {currency}";

    private string FormatUnitMoney(decimal amount, string currency)
    {
        if (_services.AppSecurityService.IsPrivacyModeEnabled)
            return _services.AppSecurityService.FormatMoney(amount, currency);

        var decimals = amount is > 0m and < 1m ? 6 : amount is > 0m and < 10m ? 4 : 2;
        var fmt = "N" + decimals.ToString(CultureInfo.InvariantCulture);
        return currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? (decimals == 2 ? amount.ToString("C2", Tr) : $"₺{amount.ToString(fmt, Tr)}")
            : $"{amount.ToString(fmt, Tr)} {currency}";
    }

    private sealed record TerminalSelectionTarget(
        string Symbol,
        string Name,
        InvestmentAssetType AssetType,
        string CurrencyCode,
        WatchlistItem? Watch,
        InvestmentHolding? Holding)
    {
        public static TerminalSelectionTarget FromWatchlist(WatchlistItem w) =>
            new(w.Symbol, w.Name, w.AssetType, w.CurrencyCode, w, null);

        public static TerminalSelectionTarget FromHolding(InvestmentHolding h) =>
            new(h.Symbol, h.Name, h.AssetType, h.CurrencyCode, null, h);
    }

    private sealed record TerminalAssetRowVm(
        string Symbol,
        string Name,
        string AssetBadge,
        InvestmentAssetType AssetType,
        string CurrencyCode,
        string PriceDisplay,
        string DailyChangeDisplay,
        Geometry? SparklineStroke,
        Brush TrendBrush,
        Brush RowBackground,
        int WatchlistId,
        Visibility RemoveVisibility,
        WatchlistItem? Watch,
        InvestmentHolding? Holding);

    private sealed record AutoRefreshChoice(int Minutes, string Label)
    {
        public override string ToString() => Label;
    }

    private void TerminalSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (MarketBrowserList is null)
            return;

        var q = (TerminalSearchBox.Text ?? string.Empty).Trim();
        if (ClearTerminalSearchButton is not null)
            ClearTerminalSearchButton.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        _terminalSearchTimer.Stop();
        _terminalSearchCts?.Cancel();
        if (q.Length == 0)
        {
            _activeSearchResults = null;
            RenderTerminalSidebar();
            return;
        }

        // 0ms immediate local 198-asset catalog matches right in the unified main list
        _activeSearchResults = _services.MarketDiscoveryService.SearchLocal(q, 40);
        RenderTerminalSidebar();

        if (!_database.IsTestDatabase && q.Length >= 2)
            _terminalSearchTimer.Start();
    }

    private void ClearTerminalSearch_Click(object sender, RoutedEventArgs e)
    {
        if (TerminalSearchBox is null) return;
        TerminalSearchBox.Text = string.Empty;
        TerminalSearchBox.Focus();
    }

    private async void OnTerminalSearchTimerTick(object? sender, EventArgs e)
    {
        _terminalSearchTimer.Stop();
        var q = (TerminalSearchBox.Text ?? string.Empty).Trim();
        if (q.Length < 2 || _viewCts.IsCancellationRequested)
            return;

        _terminalSearchCts?.Cancel();
        _terminalSearchCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_viewCts.Token);
        _terminalSearchCts = cts;
        var seq = ++_terminalSearchSeq;

        try
        {
            var results = await _services.MarketDiscoveryService.SearchAsync(q, cts.Token, limit: 30);
            if (cts.IsCancellationRequested || seq != _terminalSearchSeq)
                return;

            foreach (var r in results)
            {
                if (r.LivePrice is > 0m)
                {
                    var key = MarketPriceHistoryStore.BuildAssetKey(r.Symbol, r.AssetType, r.CurrencyCode);
                    _terminalQuickQuotes[key] = new MarketPriceQuote(r.Symbol, r.CurrencyCode, r.LivePrice.Value, r.SourceBadge, DateTime.UtcNow, null, r.DailyChangePercent, "Canlı", r.DisplayName);
                }
            }

            _activeSearchResults = results;
            RenderTerminalSidebar();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Keep local results silently
        }
    }

    private void RenderMarketPulseFromCache()
    {
        if (MarketPulseList is null) return;
        var defs = new (string Symbol, string ShortLabel, string Name, InvestmentAssetType Type, string Currency)[]
        {
            ("XU100.IS", "BIST 100", "BIST 100 Endeksi", InvestmentAssetType.Stock, "TRY"),
            ("^GSPC", "S&P 500", "S&P 500 Endeksi", InvestmentAssetType.Stock, "USD"),
            ("USD", "USD/TRY", "Amerikan Doları", InvestmentAssetType.Currency, "TRY"),
            ("EUR", "EUR/TRY", "Euro", InvestmentAssetType.Currency, "TRY"),
            ("GAU", "Gram Altın", "Gram Altın (TRY)", InvestmentAssetType.GoldCommodity, "TRY"),
            ("GC=F", "Ons Altın", "Ons Altın (USD)", InvestmentAssetType.GoldCommodity, "USD"),
            ("BTC", "BTC", "Bitcoin", InvestmentAssetType.Crypto, "USD"),
            ("ETH", "ETH", "Ethereum", InvestmentAssetType.Crypto, "USD")
        };

        var items = defs.Select(d =>
        {
            var meta = _viewModel.TryGetQuoteMetadata(d.Symbol, d.Type, d.Currency);
            var price = meta?.Price;
            var pct = meta?.DailyChangePercent;
            return ToPulseChipVm(new MarketPulseItem(d.Symbol, d.ShortLabel, d.Name, d.Type, d.Currency, price, pct, MarketSymbolCatalog.IsIndexSymbol(d.Symbol)));
        }).ToList();
        MarketPulseList.ItemsSource = items;
    }

    private async Task LoadMarketPulseAsync(bool forceRefresh)
    {
        try
        {
            var pulse = await _services.MarketDiscoveryService.GetMarketPulseAsync(_viewCts.Token, forceRefresh);
            if (_viewCts.IsCancellationRequested || MarketPulseList is null || pulse.Count == 0)
                return;
            foreach (var p in pulse)
            {
                if (p.Price is > 0m)
                {
                    var key = MarketPriceHistoryStore.BuildAssetKey(p.Symbol, p.AssetType, p.CurrencyCode);
                    _terminalQuickQuotes[key] = new MarketPriceQuote(p.Symbol, p.CurrencyCode, p.Price.Value, "Pulse", DateTime.UtcNow, null, p.DailyChangePercent, "Canlı", p.DisplayName);
                }
            }
            MarketPulseList.ItemsSource = pulse.Select(ToPulseChipVm).ToList();
            if (TerminalTabPanel?.Visibility == Visibility.Visible)
                RenderTerminalSidebar();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Keep cached pulse silently
        }
    }

    private PulseChipVm ToPulseChipVm(MarketPulseItem item)
    {
        var priceText = item.Price is > 0m ? FormatPublicUnitMoney(item.Price.Value, item.CurrencyCode) : "—";
        var pctText = item.DailyChangePercent is { } pct ? $"{(pct > 0m ? "+" : string.Empty)}{pct:0.##}%" : "";
        var brush = item.DailyChangePercent switch
        {
            > 0m => (Brush)FindResource("Theme.Income"),
            < 0m => (Brush)FindResource("Theme.Expense"),
            _ => (Brush)FindResource("Theme.TextMuted")
        };
        return new PulseChipVm(item.Symbol, item.ShortLabel, item.DisplayName, item.AssetType, item.CurrencyCode, priceText, pctText, brush);
    }

    private void MarketPulseChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PulseChipVm chip })
            return;

        var matchingWatch = _viewModel.WatchlistItems.FirstOrDefault(w =>
            w.Symbol.Equals(chip.Symbol, StringComparison.OrdinalIgnoreCase) && w.AssetType == chip.AssetType);
        var matchingHolding = _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(chip.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == chip.AssetType);
        _selectedTerminalTarget = new TerminalSelectionTarget(chip.Symbol, chip.DisplayName, chip.AssetType, chip.CurrencyCode, matchingWatch, matchingHolding);
        RenderTerminalSidebar();
        _ = LoadAndBindTerminalChartAsync();
    }

    private void RefreshPulse_Click(object sender, RoutedEventArgs e)
    {
        if (!_database.IsTestDatabase)
            _ = LoadMarketPulseAsync(forceRefresh: true);
    }

    private void UpdateTerminalStatsStripFromHistory(TerminalSelectionTarget target, IReadOnlyList<MarketPricePoint> history, MarketPriceQuote? quote)
    {
        if (TerminalStatsStrip is null) return;
        decimal? hi = history.Count > 0 ? history.Max(p => p.EffectiveHigh) : null;
        decimal? lo = history.Count > 0 ? history.Min(p => p.EffectiveLow) : null;
        decimal? cur = quote?.Price is > 0m ? quote.Price : (history.Count > 0 ? history[^1].ClosePrice : null);
        decimal? prev = quote?.PreviousClose ?? (history.Count >= 2 ? history[^2].ClosePrice : null);
        decimal? vol = history.LastOrDefault(p => p.Volume is > 0m)?.Volume;
        decimal? dayHi = history.Count > 0 ? history[^1].EffectiveHigh : null;
        decimal? dayLo = history.Count > 0 ? history[^1].EffectiveLow : null;

        ApplyAssetRichMetadata(new AssetRichMetadata(target.Symbol, target.CurrencyCode, cur, prev, dayHi, dayLo, hi, lo, vol, null, quote?.Source ?? "Önbellek"));
    }

    private void ResetTerminalStatsStrip()
    {
        if (TerminalStatsStrip is null) return;
        Terminal52WLowText.Text = "—";
        Terminal52WHighText.Text = "—";
        Terminal52WProgress.Value = 0d;
        TerminalStatVolumeText.Text = "—";
        TerminalStatPrevCloseText.Text = "—";
        TerminalStatMarketCapText.Text = "—";
    }

    private async Task EnrichTerminalStatsAsync(TerminalSelectionTarget target, IReadOnlyList<MarketPricePoint> fallbackHistory, long seq, CancellationToken ct)
    {
        try
        {
            var meta = await _services.MarketDiscoveryService.GetAssetSnapshotMetadataAsync(target.Symbol, target.AssetType, target.CurrencyCode, fallbackHistory, ct);
            if (ct.IsCancellationRequested
                || seq != _terminalChartRequestSeq
                || _selectedTerminalTarget is null
                || !IsSameTerminalTarget(_selectedTerminalTarget, target))
                return;
            ApplyAssetRichMetadata(meta);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private void ApplyAssetRichMetadata(AssetRichMetadata meta)
    {
        if (TerminalStatsStrip is null) return;
        // Public market prices stay visible even when portfolio Privacy Mode is active
        var has52W = meta.FiftyTwoWeekLow is > 0m && meta.FiftyTwoWeekHigh is > 0m;
        Terminal52WLowText.Text = meta.FiftyTwoWeekLow is > 0m ? FormatPublicUnitMoney(meta.FiftyTwoWeekLow.Value, meta.CurrencyCode) : "—";
        Terminal52WHighText.Text = meta.FiftyTwoWeekHigh is > 0m ? FormatPublicUnitMoney(meta.FiftyTwoWeekHigh.Value, meta.CurrencyCode) : "—";
        Terminal52WProgress.Value = has52W ? (meta.FiftyTwoWeekPositionPercent ?? 0d) : 0d;
        TerminalStatVolumeText.Text = meta.Volume is > 0m ? FormatCompactStat(meta.Volume.Value) : "—";
        TerminalStatPrevCloseText.Text = meta.PreviousClose is > 0m ? FormatPublicUnitMoney(meta.PreviousClose.Value, meta.CurrencyCode) : "—";
        if (meta.MarketCap is > 0m)
            TerminalStatMarketCapText.Text = FormatCompactStat(meta.MarketCap.Value);
        else if (meta.DayLow is > 0m && meta.DayHigh is > 0m && meta.DayHigh.Value != meta.DayLow.Value)
            TerminalStatMarketCapText.Text = $"{FormatPublicUnitMoney(meta.DayLow.Value, meta.CurrencyCode)} – {FormatPublicUnitMoney(meta.DayHigh.Value, meta.CurrencyCode)}";
        else
            TerminalStatMarketCapText.Text = "—";
    }

    private async Task LoadMarketRadarAsync(bool forceRefresh)
    {
        try
        {
            _latestMovers = await _services.MarketDiscoveryService.GetCryptoTopMoversAsync(count: 8, _viewCts.Token, forceRefresh);
            if (!_viewCts.IsCancellationRequested)
            {
                if (_latestMovers is not null)
                {
                    foreach (var m in _latestMovers.Gainers.Concat(_latestMovers.Losers).Concat(_latestMovers.VolumeLeaders))
                    {
                        if (m.PriceUsd > 0m)
                        {
                            var key = MarketPriceHistoryStore.BuildAssetKey(m.Symbol, InvestmentAssetType.Crypto, "USD");
                            _terminalQuickQuotes[key] = new MarketPriceQuote(m.Symbol, "USD", m.PriceUsd, "Binance", DateTime.UtcNow, null, m.ChangePercent24h, "Canlı", m.DisplayName);
                        }
                    }
                }
                RenderMarketRadar();
                if (TerminalTabPanel?.Visibility == Visibility.Visible)
                    RenderTerminalSidebar();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!_viewCts.IsCancellationRequested)
                RenderMarketRadar();
        }
    }

    private void RadarTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string mode })
            return;
        _radarMode = mode;
        RadarGainersButton.Tag = mode == "gainers" ? "Active" : null;
        RadarLosersButton.Tag = mode == "losers" ? "Active" : null;
        RadarVolumeButton.Tag = mode == "volume" ? "Active" : null;
        RenderMarketRadar();
    }

    private void RefreshRadar_Click(object sender, RoutedEventArgs e)
    {
        if (!_database.IsTestDatabase)
            _ = LoadMarketRadarAsync(forceRefresh: true);
    }

    private void RenderMarketRadar()
    {
        if (MarketRadarList is null || MarketRadarEmptyText is null)
            return;

        var source = _latestMovers is null
            ? []
            : _radarMode switch
            {
                "losers" => _latestMovers.Losers,
                "volume" => _latestMovers.VolumeLeaders,
                _ => _latestMovers.Gainers
            };

        if (source.Count == 0)
        {
            MarketRadarList.ItemsSource = null;
            MarketRadarEmptyText.Visibility = Visibility.Visible;
            return;
        }

        MarketRadarEmptyText.Visibility = Visibility.Collapsed;
        var incBg = (Brush)FindResource("Theme.IncomeSurface");
        var incFg = (Brush)FindResource("Theme.Income");
        var expBg = (Brush)FindResource("Theme.ExpenseSurface");
        var expFg = (Brush)FindResource("Theme.Expense");

        MarketRadarList.ItemsSource = source.Select(m =>
        {
            var isUp = m.ChangePercent24h >= 0m;
            var sign = m.ChangePercent24h > 0m ? "+" : string.Empty;
            return new RadarRowVm(
                m.Symbol,
                m.DisplayName,
                FormatPublicUnitMoney(m.PriceUsd, "USD"),
                $"{sign}{m.ChangePercent24h:0.##}%",
                $"${FormatCompactStat(m.QuoteVolume24hUsd)}",
                isUp ? incBg : expBg,
                isUp ? incFg : expFg);
        }).ToList();
    }

    private void RadarRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            for (var c = dep; c is not null; c = VisualTreeHelper.GetParent(c))
            {
                if (c is Button) return;
            }
        }
        if (sender is not FrameworkElement { Tag: RadarRowVm row })
            return;

        var matchingWatch = _viewModel.WatchlistItems.FirstOrDefault(w =>
            w.Symbol.Equals(row.Symbol, StringComparison.OrdinalIgnoreCase) && w.AssetType == InvestmentAssetType.Crypto);
        var matchingHolding = _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(row.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == InvestmentAssetType.Crypto);
        _selectedTerminalTarget = new TerminalSelectionTarget(row.Symbol, row.DisplayName, InvestmentAssetType.Crypto, "USD", matchingWatch, matchingHolding);
        RenderTerminalSidebar();
        _ = LoadAndBindTerminalChartAsync();
    }

    private void AddRadarToWatchlist_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: RadarRowVm row })
            return;

        try
        {
            _viewModel.AddWatchlistItem(new WatchlistItemInput(row.Symbol, row.DisplayName, InvestmentAssetType.Crypto, "USD"));
            RenderTerminalSidebar(row.Symbol);
            StatusText.Text = $"{row.Symbol} takip listesine eklendi.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private string FormatPublicUnitMoney(decimal amount, string currency)
    {
        var decimals = amount is > 0m and < 1m ? 6 : amount is > 0m and < 10m ? 4 : 2;
        var fmt = "N" + decimals.ToString(CultureInfo.InvariantCulture);
        return currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? (decimals == 2 ? amount.ToString("C2", Tr) : $"₺{amount.ToString(fmt, Tr)}")
            : currency.Equals("USD", StringComparison.OrdinalIgnoreCase)
                ? $"${amount.ToString(fmt, Tr)}"
                : $"{amount.ToString(fmt, Tr)} {currency}";
    }

    private static string FormatCompactStat(decimal value) => value switch
    {
        >= 1_000_000_000_000m => $"{value / 1_000_000_000_000m:0.##}T",
        >= 1_000_000_000m => $"{value / 1_000_000_000m:0.##}B",
        >= 1_000_000m => $"{value / 1_000_000m:0.##}M",
        >= 1_000m => $"{value / 1_000m:0.#}K",
        _ => value.ToString("0.##", Tr)
    };

    private sealed record PulseChipVm(string Symbol, string ShortLabel, string DisplayName, InvestmentAssetType AssetType, string CurrencyCode, string PriceDisplay, string ChangeDisplay, Brush TrendBrush);
    private sealed record MarketBrowserRowVm(
        string Symbol,
        string Name,
        string MarketBadge,
        InvestmentAssetType AssetType,
        string CurrencyCode,
        string PriceDisplay,
        string DailyChangeDisplay,
        Brush TrendBrush,
        Brush RowBackground,
        bool IsStarred,
        string StarGlyph,
        Brush StarBrush,
        string StarTooltip);
    private sealed record RadarRowVm(string Symbol, string DisplayName, string PriceText, string ChangeText, string VolumeText, Brush PillBg, Brush PillFg);

    private sealed record AssetFilterOption(InvestmentAssetType? AssetType, string Label, bool IsIndexCategory = false)
    {
        public override string ToString() => Label;
    }
    private sealed record CurrencyFilterOption(string? CurrencyCode, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record AllocationRowVm(string Label, string ValueText, double Percentage, string PercentText, Brush AccentBrush);
    private sealed record StrategyRowVm(string Label, string CurrentPctDisplay, string TargetPctDisplay, string DriftDisplay, string BuySellDisplay, string NewCashDisplay);
    private sealed record PerformanceRowVm(string Symbol, string Name, string ValueText, string ReturnText, string ProfitLossText, double BarMagnitude, Brush PillBackground, Brush PillForeground, Brush ProfitBrush);
    private sealed record HoldingGridRowVm(
        InvestmentHolding Holding,
        string Symbol,
        string Name,
        string SourceSubtitle,
        string PurchaseDateDisplay,
        string AssetTypeLabel,
        string QuantityDisplay,
        string AverageCostDisplay,
        string CurrentPriceDisplay,
        string DailyChangeDisplay,
        Brush DailyChangeBrush,
        Geometry? SparklineStroke,
        Geometry? SparklineArea,
        Brush SparklineBrush,
        Brush SparklineFill,
        Visibility SparklineEmptyVisibility,
        string MarketValueDisplay,
        string ReturnText,
        string ProfitLossText,
        Brush AccentBrush,
        Brush PillBackground,
        Brush PillForeground,
        Brush ProfitBrush);
}
