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
    private readonly CancellationTokenSource _viewCts = new();
    private CancellationTokenSource? _drawerChartCts;
    private CancellationTokenSource? _terminalChartCts;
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

        foreach (var type in InvestmentAssetTypes.All)
        {
            WatchAssetTypeCombo.Items.Add(new AssetFilterOption(type, InvestmentAssetTypes.ToLabel(type)));
        }
        foreach (var cur in MarketSymbolCatalog.SupportedCurrencies)
        {
            WatchCurrencyBox.Items.Add(cur);
        }
        WatchCurrencyBox.SelectedItem = "TRY";
        WatchAssetTypeCombo.SelectedIndex = 0;
        PopulateWatchCatalog();

        _autoRefreshTimer = new DispatcherTimer();
        _autoRefreshTimer.Tick += OnAutoRefreshTick;
        AutoRefreshCombo.Items.Add(new AutoRefreshChoice(0, "Kapalı"));
        AutoRefreshCombo.Items.Add(new AutoRefreshChoice(5, "5 dk"));
        AutoRefreshCombo.Items.Add(new AutoRefreshChoice(15, "15 dk"));

        DrawerProChart.TimeframeRequested += DrawerProChart_TimeframeRequested;
        TerminalProChart.TimeframeRequested += TerminalProChart_TimeframeRequested;
        ThemeManager.ThemeChanged += OnThemeOrLanguageChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;

        _filtersReady = true;

        Refresh();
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
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Hedef Strateji", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Dengeleme Hesapla", MessageBoxButton.OK, MessageBoxImage.Warning);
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

        var valueBrush = (Brush)FindResource("Theme.AccentPrimary");
        var costBrush = (Brush)FindResource("Theme.TextMuted");
        if (history.Count >= 2)
        {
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
            AllocationDonutCanvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = geometry,
                Stroke = brush,
                StrokeThickness = 13,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                ToolTip = $"{slice.Label}: {FormatMoney(slice.MarketValue, primaryCurrency)} ({slice.Percentage:0.#}%)"
            });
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
            MessageBox.Show(Window.GetWindow(this), $"Yatırım kaydı eklenemedi.\n\n{ex.Message}",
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
            MessageBox.Show(Window.GetWindow(this), $"Yatırım işlemi kaydedilemedi.\n\n{ex.Message}",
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
            MessageBox.Show(Window.GetWindow(this), $"Fiyat güncellenemedi.\n\n{ex.Message}",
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
            MessageBox.Show(Window.GetWindow(this), $"Yatırım kaydı güncellenemedi.\n\n{ex.Message}",
                "Yatırım Düzenle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteHolding_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HoldingGridRowVm row }) return;
        var confirm = MessageBox.Show(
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
            MessageBox.Show(Window.GetWindow(this), $"Varlık silinemedi.\n\n{ex.Message}",
                "Varlığı Sil", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var filtered = _viewModel.FilteredHoldings;
        if (filtered.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "Dışa aktarılacak yatırım varlığı bulunmuyor.",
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
            MessageBox.Show(Window.GetWindow(this), $"CSV dosyası yazılamadı.\n\n{ex.Message}",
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
        _ = LoadAndBindTerminalChartAsync();

        if (!_database.IsTestDatabase)
            _ = RefreshWatchlistSilentlyOnTerminalOpenAsync();
    }

    private async Task RefreshWatchlistSilentlyOnTerminalOpenAsync()
    {
        if (_viewCts.IsCancellationRequested || _viewModel.IsRefreshingPrices)
            return;

        await _viewModel.RefreshWatchlistAsync(_viewCts.Token, forceRefresh: false);
        if (!_viewCts.IsCancellationRequested && TerminalTabPanel?.Visibility == Visibility.Visible)
        {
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
            MessageBox.Show(Window.GetWindow(this), $"Yatırım kaydı güncellenemedi.\n\n{ex.Message}",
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
        UpdateDrawerPeriodMetrics(holding, cached);

        DrawerProChart.SetSeries(
            cached,
            holding.CurrencyCode,
            holding.AssetType != InvestmentAssetType.Fund,
            _drawerRangeKey == "1G",
            holding.AverageCost > 0m ? holding.AverageCost : null,
            _services.AppSecurityService.IsPrivacyModeEnabled,
            _drawerRangeKey);

        if (_drawerRangeKey == "1G" || cached.Count < 2)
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

        try
        {
            var snapshot = await _viewModel.LoadChartSeriesAsync(
                holding.Symbol,
                holding.AssetType,
                holding.CurrencyCode,
                _drawerRangeKey,
                cts.Token);

            if (cts.IsCancellationRequested || _viewModel.SelectedHolding?.Id != holding.Id)
                return;

            if (snapshot is not null)
            {
                UpdateDrawerPeriodMetrics(holding, snapshot.History);
                DrawerProChart.SetSeries(
                    snapshot.History,
                    holding.CurrencyCode,
                    snapshot.HasOhlc,
                    snapshot.IsIntraday,
                    holding.AverageCost > 0m ? holding.AverageCost : null,
                    _services.AppSecurityService.IsPrivacyModeEnabled,
                    _drawerRangeKey);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Grafik verisi alınamadı: {ex.Message}";
        }
    }

    private void RenderTerminalSidebar(string? preferredSymbol = null)
    {
        if (WatchlistBox is null || TerminalPortfolioBox is null)
            return;

        var incomeBrush = (Brush)FindResource("Theme.Income");
        var expenseBrush = (Brush)FindResource("Theme.Expense");
        var neutralBrush = (Brush)FindResource("Theme.TextSecondary");
        var selectedBg = (Brush)FindResource("Theme.SurfaceElevated");

        var watchlist = _viewModel.WatchlistItems;
        var holdings = _viewModel.AllHoldings;

        if (!string.IsNullOrWhiteSpace(preferredSymbol))
        {
            var cleanPreferred = preferredSymbol.Trim();
            var matchedHolding = holdings.FirstOrDefault(h => h.Symbol.Equals(cleanPreferred, StringComparison.OrdinalIgnoreCase));
            var matchedWatch = watchlist.FirstOrDefault(w => w.Symbol.Equals(cleanPreferred, StringComparison.OrdinalIgnoreCase));
            if (matchedHolding is not null)
                _selectedTerminalTarget = TerminalSelectionTarget.FromHolding(matchedHolding);
            else if (matchedWatch is not null)
                _selectedTerminalTarget = TerminalSelectionTarget.FromWatchlist(matchedWatch);
        }

        if (_selectedTerminalTarget is null)
        {
            if (watchlist.Count > 0)
                _selectedTerminalTarget = TerminalSelectionTarget.FromWatchlist(watchlist[0]);
            else if (holdings.Count > 0)
                _selectedTerminalTarget = TerminalSelectionTarget.FromHolding(holdings[0]);
        }

        TerminalAssetRowVm BuildRow(
            string symbol,
            string name,
            InvestmentAssetType assetType,
            string currencyCode,
            decimal? fallbackPrice,
            WatchlistItem? watch,
            InvestmentHolding? holding)
        {
            var quote = _viewModel.TryGetQuoteMetadata(symbol, assetType, currencyCode);
            var spark = _viewModel.TryGetSparkline(symbol, assetType, currencyCode);
            var price = quote?.Price ?? fallbackPrice ?? (spark.Count > 0 ? spark[^1].ClosePrice : 0m);
            var dailyPct = quote?.DailyChangePercent;
            if (dailyPct is null && spark.Count >= 2 && spark[^2].ClosePrice > 0m)
                dailyPct = ((spark[^1].ClosePrice - spark[^2].ClosePrice) / spark[^2].ClosePrice) * 100m;

            var (sparkStroke, _, _, _, _) = BuildSparklineVisual(spark, incomeBrush, expenseBrush, width: 46d, height: 18d);
            var trendBrush = dailyPct switch
            {
                > 0m => incomeBrush,
                < 0m => expenseBrush,
                _ => spark.Count >= 2 && spark[^1].ClosePrice >= spark[0].ClosePrice ? incomeBrush : neutralBrush
            };
            var priceDisplay = price > 0m ? FormatUnitMoney(price, currencyCode) : "—";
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

        var watchRows = watchlist
            .Select(w =>
            {
                var matchingHolding = holdings.FirstOrDefault(h =>
                    h.Symbol.Equals(w.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == w.AssetType);
                return BuildRow(w.Symbol, w.Name, w.AssetType, w.CurrencyCode, matchingHolding?.CurrentPrice, w, matchingHolding);
            })
            .ToList();

        var portfolioRows = holdings
            .Select(h => BuildRow(h.Symbol, h.Name, h.AssetType, h.CurrencyCode, h.CurrentPrice, null, h))
            .ToList();

        _syncingTerminalSelection = true;
        try
        {
            WatchlistBox.ItemsSource = watchRows;
            TerminalPortfolioBox.ItemsSource = portfolioRows;
            TerminalPortfolioHeaderText.Visibility = portfolioRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TerminalPortfolioBox.Visibility = portfolioRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            WatchlistBox.SelectedItem = watchRows.FirstOrDefault(r => r.RowBackground == selectedBg);
            TerminalPortfolioBox.SelectedItem = WatchlistBox.SelectedItem is null
                ? portfolioRows.FirstOrDefault(r => r.RowBackground == selectedBg)
                : null;
        }
        finally
        {
            _syncingTerminalSelection = false;
        }

        UpdateTerminalHeaderVisuals();
    }

    private void UpdateTerminalHeaderVisuals()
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
        var quote = _viewModel.TryGetQuoteMetadata(target.Symbol, target.AssetType, target.CurrencyCode);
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

    private async Task LoadAndBindTerminalChartAsync()
    {
        if (_selectedTerminalTarget is not { } target)
        {
            TerminalProChart.SetSeries([], "TRY", false, false, null, _services.AppSecurityService.IsPrivacyModeEnabled, _terminalRangeKey);
            return;
        }

        UpdateTerminalHeaderVisuals();
        var matchingHolding = target.Holding ?? _viewModel.AllHoldings.FirstOrDefault(h =>
            h.Symbol.Equals(target.Symbol, StringComparison.OrdinalIgnoreCase) && h.AssetType == target.AssetType);
        var avgCost = matchingHolding is { AverageCost: > 0m } ? matchingHolding.AverageCost : (decimal?)null;

        var days = _terminalRangeKey switch
        {
            "1G" => 7,
            "1H" => 7,
            "1A" => 30,
            "3A" => 90,
            _ => 365
        };
        var cached = _services.CreateMarketPriceHistoryStore()
            .LoadHistory(target.Symbol, target.AssetType, target.CurrencyCode, days);
        if (cached.Count >= 2 && _terminalRangeKey != "1G")
        {
            TerminalProChart.SetSeries(
                cached,
                target.CurrencyCode,
                target.AssetType != InvestmentAssetType.Fund,
                false,
                avgCost,
                _services.AppSecurityService.IsPrivacyModeEnabled,
                _terminalRangeKey);
            return;
        }

        _terminalChartCts?.Cancel();
        _terminalChartCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_viewCts.Token);
        _terminalChartCts = cts;

        try
        {
            var snapshot = await _viewModel.LoadChartSeriesAsync(
                target.Symbol,
                target.AssetType,
                target.CurrencyCode,
                _terminalRangeKey,
                cts.Token);

            if (cts.IsCancellationRequested || _selectedTerminalTarget?.Symbol != target.Symbol)
                return;

            if (snapshot is not null)
            {
                RenderTerminalSidebar(target.Symbol);
                UpdateTerminalHeaderVisuals();
                TerminalProChart.SetSeries(
                    snapshot.History,
                    target.CurrencyCode,
                    snapshot.HasOhlc,
                    snapshot.IsIntraday,
                    avgCost,
                    _services.AppSecurityService.IsPrivacyModeEnabled,
                    _terminalRangeKey);
            }
            else if (cached.Count > 0)
            {
                TerminalProChart.SetSeries(
                    cached,
                    target.CurrencyCode,
                    target.AssetType != InvestmentAssetType.Fund,
                    false,
                    avgCost,
                    _services.AppSecurityService.IsPrivacyModeEnabled,
                    _terminalRangeKey);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Terminal grafik verisi alınamadı: {ex.Message}";
        }
    }

    private void WatchlistBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTerminalSelection || WatchlistBox.SelectedItem is not TerminalAssetRowVm row)
            return;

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

    private void WatchAssetTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized)
            PopulateWatchCatalog();
    }

    private void PopulateWatchCatalog()
    {
        if (WatchCatalogCombo is null) return;
        var selectedType = (WatchAssetTypeCombo.SelectedItem as AssetFilterOption)?.AssetType ?? InvestmentAssetType.Stock;
        WatchCatalogCombo.Items.Clear();
        foreach (var entry in MarketSymbolCatalog.GetByAssetType(selectedType))
        {
            WatchCatalogCombo.Items.Add(new WatchCatalogOption(entry, entry.DisplayLabel, IsCustomSentinel: false));
        }

        var customLabel = TryFindResource("Str.InvestmentDialog.CustomCodeOption")?.ToString()
            ?? "Listede yok / Özel kod gir...";
        WatchCatalogCombo.Items.Add(new WatchCatalogOption(null, customLabel, IsCustomSentinel: true));
        WatchCatalogCombo.SelectedIndex = 0;
    }

    private void WatchCatalogCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WatchCustomRow is null || WatchCatalogCombo.SelectedItem is not WatchCatalogOption option)
            return;

        WatchCustomRow.Visibility = option.IsCustomSentinel ? Visibility.Visible : Visibility.Collapsed;
        if (!option.IsCustomSentinel && option.Entry is { } entry)
            WatchCurrencyBox.SelectedItem = entry.DefaultCurrency;
        else
            WatchSymbolBox.Focus();
    }

    private async void AddWatchlist_Click(object sender, RoutedEventArgs e)
    {
        var selectedType = (WatchAssetTypeCombo.SelectedItem as AssetFilterOption)?.AssetType ?? InvestmentAssetType.Stock;
        var selectedOption = WatchCatalogCombo.SelectedItem as WatchCatalogOption;

        string rawSymbol;
        string currency;
        string resolvedName;

        if (selectedOption is { IsCustomSentinel: false, Entry: { } entry })
        {
            rawSymbol = entry.Symbol;
            currency = entry.DefaultCurrency;
            resolvedName = entry.DisplayName;
        }
        else
        {
            rawSymbol = (WatchSymbolBox.Text ?? string.Empty).Trim().ToUpperInvariant();
            if (rawSymbol.Length == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "Takip etmek istediğiniz sembolü seçin veya yazın (örn. THYAO, BTC, GAU, AFT).",
                    "Takip Listesi", MessageBoxButton.OK, MessageBoxImage.Information);
                WatchSymbolBox.Focus();
                return;
            }
            currency = (WatchCurrencyBox.SelectedItem as string)?.Trim().ToUpperInvariant() is { Length: 3 } c ? c : "TRY";
            resolvedName = rawSymbol;
        }

        AddWatchlistButton.IsEnabled = false;
        try
        {
            var snap = await _viewModel.LookupSymbolAsync(rawSymbol, selectedType, currency, _viewCts.Token);
            if (snap is { Quote.Price: > 0m })
            {
                _services.CreateMarketPriceHistoryStore().UpsertSnapshotBatch([(selectedType, snap)]);
                if (selectedOption is not { IsCustomSentinel: false, Entry: not null } && !string.IsNullOrWhiteSpace(snap.Quote.ResolvedName))
                    resolvedName = snap.Quote.ResolvedName!;
                currency = snap.Quote.CurrencyCode;
            }

            _viewModel.AddWatchlistItem(new WatchlistItemInput(rawSymbol, resolvedName, selectedType, currency));
            WatchSymbolBox.Text = string.Empty;
            _selectedTerminalTarget = new TerminalSelectionTarget(rawSymbol, resolvedName, selectedType, currency, null, null);
            RenderTerminalSidebar(rawSymbol);
            await LoadAndBindTerminalChartAsync();
            StatusText.Text = $"{rawSymbol} takip listesine eklendi.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Takip Listesi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            AddWatchlistButton.IsEnabled = true;
        }
    }

    private void RemoveWatchlistItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int id } || id <= 0)
            return;

        _viewModel.RemoveWatchlistItem(id);
        if (_selectedTerminalTarget?.Watch?.Id == id)
            _selectedTerminalTarget = null;
        RenderTerminalSidebar();
        _ = LoadAndBindTerminalChartAsync();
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
                var snap = await _viewModel.LoadChartSeriesAsync(target.Symbol, target.AssetType, target.CurrencyCode, _terminalRangeKey, _viewCts.Token);
                if (snap is { Quote.Price: > 0m })
                    _services.CreateMarketPriceHistoryStore().UpsertSnapshotBatch([(target.AssetType, snap)]);
                RenderTerminalSidebar(target.Symbol);
                await LoadAndBindTerminalChartAsync();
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
            MessageBox.Show(Window.GetWindow(this), $"Yatırım kaydı eklenemedi.\n\n{ex.Message}",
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

    private sealed record WatchCatalogOption(MarketCatalogEntry? Entry, string DisplayLabel, bool IsCustomSentinel)
    {
        public override string ToString() => DisplayLabel;
    }

    private sealed record AutoRefreshChoice(int Minutes, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record AssetFilterOption(InvestmentAssetType? AssetType, string Label)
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
