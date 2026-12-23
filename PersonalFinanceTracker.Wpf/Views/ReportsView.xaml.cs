using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using PersonalFinanceTracker.Core.Infrastructure;

namespace PersonalFinanceTracker.Wpf;

public partial class ReportsView : UserControl
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;
    private readonly ReportsViewModel _viewModel;
    private bool _simulatorReady;
    private int _monthlySummaryYear = DateTime.Today.Year;
    private int _monthlySummaryMonth = DateTime.Today.Month;
    private bool _monthlyPaceWeekly;
    private MonthlyStatementSummary? _lastMonthlySummary;

    public ReportsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal ReportsView(WorkspaceContext workspaceContext, FinanceDatabase? database = null)
        : this(FinanceServiceContainer.CreateForDatabase(database ?? FinanceDatabase.ForApplication(), workspaceContext)) { }

    internal ReportsView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _viewModel = new ReportsViewModel(_services);
        DataContext = _viewModel;
        InitializeComponent();
        StartDatePicker.SelectedDate = _viewModel.StartDate;
        EndDatePicker.SelectedDate = _viewModel.EndDate;
        _simulatorReady = true;
        Loaded += ReportsView_Loaded;
        Unloaded += ReportsView_Unloaded;
        _services.AppSecurityService.PrivacyModeChanged += OnMonthlyPrivacyChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        RefreshReport();
    }

    private void ReportsView_Loaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    private void ReportsView_Unloaded(object sender, RoutedEventArgs e)
        => ThemeManager.ThemeChanged -= OnThemeChanged;

    internal void DetachEvents()
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _services.AppSecurityService.PrivacyModeChanged -= OnMonthlyPrivacyChanged;
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        Loaded -= ReportsView_Loaded;
        Unloaded -= ReportsView_Unloaded;
    }

    private void OnMonthlyPrivacyChanged()
    {
        MotionHelper.StopActiveAnimations(ReportsMonthlyPanel);
        RenderMonthlySummary();
    }

    private void OnLanguageChanged(object? sender, string _)
    {
        if (ReportsMonthlyPanel?.Visibility == Visibility.Visible)
            RenderMonthlySummary();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        UpdateForecastChartTabStyles();
        DrawMonthlyChart();
        DrawForecastChart();
        if (ReportsMonthlyPanel?.Visibility == Visibility.Visible)
            RenderMonthlySummary();
    }

    public void Refresh() => RefreshReport();

    private void ThisMonth_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ThisMonthCommand.Execute(null);
        SyncFromViewModel();
    }

    private void LastMonth_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.LastMonthCommand.Execute(null);
        SyncFromViewModel();
    }

    private void LastThreeMonths_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.LastThreeMonthsCommand.Execute(null);
        SyncFromViewModel();
    }

    private void ThisYear_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ThisYearCommand.Execute(null);
        SyncFromViewModel();
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.StartDate = StartDatePicker.SelectedDate?.Date;
        _viewModel.EndDate = EndDatePicker.SelectedDate?.Date;
        RefreshReport();
    }

    private void RefreshReport()
    {
        _viewModel.Refresh();
        SyncFromViewModel();
    }

    private void SyncFromViewModel()
    {
        StartDatePicker.SelectedDate = _viewModel.StartDate;
        EndDatePicker.SelectedDate = _viewModel.EndDate;

        if (!string.IsNullOrWhiteSpace(_viewModel.RangeError))
        {
            ShowRangeError(_viewModel.RangeError);
            return;
        }
        RangeErrorText.Visibility = Visibility.Collapsed;

        if (_viewModel.CurrentReport is { } report
            && _viewModel.LastAnalysis is { } analysis
            && _viewModel.LastForecast is { } forecast)
        {
            Render(report, analysis, forecast);
            if (!_viewModel.SupportsRecurringSchema)
                PlanAnalysisText.Text = "Düzenli ödeme analizi için şema 4 gerekir. Gerçek veritabanı otomatik yükseltilmedi.";
            StatusText.Text = _viewModel.StatusMessage;
        }
        else
        {
            IncomeText.Text = ExpenseText.Text = NetText.Text = AverageText.Text = Money(0m);
            CountText.Text = "0";
            CategoryGrid.ItemsSource = null;
            CategoryGrid.Visibility = Visibility.Collapsed;
            CategoryBars.ItemsSource = null;
            ProjectionGrid.ItemsSource = null;
            InsightsList.ItemsSource = null;
            PreviousPeriodText.Text = AccountPositionText.Text = PlanAnalysisText.Text = "Analiz verileri yüklenemedi.";
            NetWorthHistoryText.Text = _viewModel.NetWorthHistorySummary;
            CategoryEmptyText.Visibility = TableEmptyText.Visibility = InsightsEmptyText.Visibility = Visibility.Visible;
            MonthlyChart.Children.Clear();
            ForecastChartCanvas.Children.Clear();
            StatusText.Text = _viewModel.StatusMessage;
        }
    }

    private void Render(FinancialReportResult report, AdvancedFinancialAnalysis analysis, FinancialForecastReport forecast)
    {
        IncomeText.Text = Money(report.Income);
        ExpenseText.Text = Money(report.Expense);
        NetText.Text = Money(report.NetCashFlow);
        NetText.Foreground = report.NetCashFlow < 0 ? (Brush)FindResource("Theme.Expense") : (Brush)FindResource("Theme.Purple");
        CountText.Text = report.TransactionCount.ToString("N0", Turkish);
        AverageText.Text = Money(report.AverageTransactionAmount);
        MonthlySubtitle.Text = $"{report.StartDate:dd.MM.yyyy} – {report.EndDate:dd.MM.yyyy} · ay bazında karşılaştırma";

        var hidden = _services.AppSecurityService.IsPrivacyModeEnabled;
        CategoryGrid.ItemsSource = analysis.Categories.Select(row => new ReportCategoryRow(row.Category,
            Money(row.CurrentExpense), Money(row.PreviousExpense), (row.Change > 0 ? "+" : string.Empty) + Money(row.Change), row.CurrentCount)).ToList();
        CategoryBars.ItemsSource = hidden
            ? report.Categories.Select(c => new CategoryBreakdownRow(c.Category, (double)c.Percentage, Money(c.Expense))).ToList()
            : report.Categories;
        var hasCurrentCategories = report.Categories.Count > 0;
        var hasComparisonCategories = analysis.Categories.Count > 0;
        CategoryEmptyText.Visibility = hasCurrentCategories ? Visibility.Collapsed : Visibility.Visible;
        CategoryGrid.Visibility = hasComparisonCategories ? Visibility.Visible : Visibility.Collapsed;
        TableEmptyText.Visibility = hasComparisonCategories ? Visibility.Collapsed : Visibility.Visible;
        PreviousPeriodText.Text = $"{analysis.PreviousStart:dd.MM.yyyy} – {analysis.PreviousEnd:dd.MM.yyyy}\nGelir {Money(analysis.PreviousIncome)} · Gider {Money(analysis.PreviousExpense)}\nNet {Money(analysis.PreviousNet)}\nSeçili dönem net farkı: {Money(report.NetCashFlow - analysis.PreviousNet)}";
        AccountPositionText.Text = accountsPosition(analysis);
        PlanAnalysisText.Text = $"Aylık plan: +{Money(analysis.PlannedMonthlyIncome)} gelir · −{Money(analysis.PlannedMonthlyExpense)} gider\nSeçili dönemde planlanan gider: {Money(analysis.PlannedForPeriod)}\nGerçekleşen gider: {Money(analysis.ActualForPeriod)}\nÖnümüzdeki 7 gün bekleyen: {Money(analysis.UpcomingObligations)}";

        ProjectionGrid.ItemsSource = forecast.Months.Select(m => new ProjectionRowVm(
            m.Month.ToString("MMM yyyy", Turkish),
            Money(m.ProjectedIncome),
            Money(m.ProjectedExpense),
            (m.ProjectedNet > 0m ? "+" : string.Empty) + Money(m.ProjectedNet),
            Money(m.CumulativeBalance))).ToList();

        InsightsList.ItemsSource = forecast.Insights.Select(i => new InsightVm(
            i.Title,
            i.Detail,
            i.Severity switch
            {
                FinancialInsightSeverity.Positive => (Brush)FindResource("Theme.Income"),
                FinancialInsightSeverity.Critical => (Brush)FindResource("Theme.Expense"),
                FinancialInsightSeverity.Warning => (Brush)FindResource("Theme.Warning"),
                _ => (Brush)FindResource("Theme.ElectricBlue")
            })).ToList();
        InsightsEmptyText.Visibility = forecast.Insights.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderHealthAndWhatIf();
        RenderSmartInsights();
        RenderTagSummaries();
        RenderConsolidatedWealth();
        RenderAnnualTaxSummary();
        RenderNetWorthHistory();
        DrawMonthlyChart();

        string accountsPosition(AdvancedFinancialAnalysis value)
        {
            if (value.CashAndBankAssets.Count == 0 && value.CreditCardDebt.Count == 0 && value.InvestmentAssets.Count == 0)
                return "Hesap veya yatırım verisi bulunmuyor.";
            var currencies = value.TotalNetWorth.Keys
                .OrderByDescending(x => x.Equals("TRY", StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var lines = currencies.Select(currency =>
            {
                var cash = value.CashAndBankAssets.GetValueOrDefault(currency);
                var inv = value.InvestmentAssets.GetValueOrDefault(currency);
                var debt = value.CreditCardDebt.GetValueOrDefault(currency);
                var totalNet = value.TotalNetWorth.GetValueOrDefault(currency);
                return inv > 0m
                    ? $"{currency}: Nakit/banka {CurrencyMoney(cash, currency)} · Yatırım {CurrencyMoney(inv, currency)} · Kart borcu {CurrencyMoney(debt, currency)} · Net varlık {CurrencyMoney(totalNet, currency)}"
                    : $"{currency}: Nakit/banka {CurrencyMoney(cash, currency)} · Kart borcu {CurrencyMoney(debt, currency)} · Net {CurrencyMoney(totalNet, currency)}";
            }).ToList();

            if (currencies.Count > 1 && value.ConsolidatedNetWorth is { } consolidated)
            {
                if (consolidated.ConvertedCurrencyCount > 1)
                {
                    var missing = consolidated.MissingRateCurrencies.Count == 0
                        ? string.Empty
                        : $" (kur eksik: {string.Join(", ", consolidated.MissingRateCurrencies)})";
                    lines.Add($"Konsolide Net Varlık (TRY): ≈ {CurrencyMoney(consolidated.ConsolidatedAmount, "TRY")}{missing}");
                }
                else
                {
                    lines.Add("Konsolide TRY toplamı için Yatırımlar ekranından kurları güncelleyin.");
                }
            }

            return string.Join("\n", lines);
        }

            string CurrencyMoney(decimal amount, string currency) => _services.AppSecurityService.IsPrivacyModeEnabled
                ? _services.AppSecurityService.FormatMoney(amount, currency)
                : currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
                    ? amount.ToString("C2", Turkish)
                    : $"{amount.ToString("N2", Turkish)} {currency}";
    }

    private void ShowRangeError(string message)
    {
        RangeErrorText.Text = message;
        RangeErrorText.Visibility = Visibility.Visible;
    }

    private void MonthlyChart_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMonthlyChart();

    private void DrawMonthlyChart()
    {
        var report = _viewModel.CurrentReport;
        if (!IsInitialized || report is null || MonthlyChart.ActualWidth < 80 || MonthlyChart.ActualHeight < 90)
            return;

        MonthlyChart.Children.Clear();
        var width = MonthlyChart.ActualWidth;
        var height = MonthlyChart.ActualHeight;
        const double left = 52, right = 12, top = 12, bottom = 32;
        var chartHeight = Math.Max(20, height - top - bottom);
        var chartWidth = Math.Max(20, width - left - right);
        var max = report.Monthly.SelectMany(x => new[] { x.Income, x.Expense }).DefaultIfEmpty(0m).Max();
        var axisMax = max <= 0 ? 0m : NiceAxisMaximum(max * 1.12m);

        for (var i = 0; i <= 4; i++)
        {
            var y = top + chartHeight * i / 4d;
            var gridLine = new Line
            {
                X1 = left, X2 = width - right, Y1 = y, Y2 = y,
                Stroke = (Brush)FindResource("Theme.ChartGrid"),
                StrokeThickness = 1,
                Opacity = i == 4 ? 0.55 : 0.28
            };
            if (i < 4) gridLine.StrokeDashArray = new DoubleCollection { 3, 5 };
            MonthlyChart.Children.Add(gridLine);
            if (axisMax > 0 || i == 4)
            {
                var tickValue = axisMax * (4 - i) / 4m;
                var label = new TextBlock
                {
                    Text = ShortAxisAmount(tickValue),
                    Foreground = (Brush)FindResource("Theme.TextMuted"),
                    FontSize = 9.5,
                    Width = left - 8,
                    TextAlignment = TextAlignment.Right
                };
                Canvas.SetLeft(label, 0); Canvas.SetTop(label, y - 7); MonthlyChart.Children.Add(label);
            }
        }

        var incomeFill = (Brush)FindResource("Theme.ChartIncomeBarGradient");
        var expenseFill = (Brush)FindResource("Theme.ChartExpenseBarGradient");
        var monthCount = Math.Max(1, report.Monthly.Count);
        var slotWidth = chartWidth / monthCount;
        var barWidth = Math.Min(14, Math.Max(5, (slotWidth - 16) / 2));
        var barIndex = 0;
        for (var i = 0; i < report.Monthly.Count; i++)
        {
            var month = report.Monthly[i];
            var monthDate = month.Month;
            var center = left + slotWidth * (i + 0.5);
            var incomeHeight = axisMax <= 0 ? 0 : chartHeight * (double)(month.Income / axisMax);
            var expenseHeight = axisMax <= 0 ? 0 : chartHeight * (double)(month.Expense / axisMax);
            AddBar(center - barWidth - 2, incomeHeight, incomeFill, $"{month.Month.ToString("MMMM yyyy", Turkish)}\nGelir: {Money(month.Income)}\n(Tıklayarak bu ayın gelir işlemlerini açın)", monthDate, "Gelir");
            AddBar(center + 2, expenseHeight, expenseFill, $"{month.Month.ToString("MMMM yyyy", Turkish)}\nGider: {Money(month.Expense)}\n(Tıklayarak bu ayın gider işlemlerini açın)", monthDate, "Gider");
            var monthLabel = new TextBlock
            {
                Text = month.Month.ToString("MMM yy", Turkish),
                Foreground = (Brush)FindResource("Theme.TextSecondary"),
                FontSize = monthCount > 8 ? 8.5 : 10,
                Width = slotWidth,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Cursor = Cursors.Hand,
                ToolTip = $"{month.Month.ToString("MMMM yyyy", Turkish)} işlemlerini aç"
            };
            monthLabel.MouseLeftButtonUp += (_, _) => DrillDownMonth(monthDate, null);
            Canvas.SetLeft(monthLabel, left + slotWidth * i); Canvas.SetTop(monthLabel, height - bottom + 7); MonthlyChart.Children.Add(monthLabel);
        }

        if (!report.HasTransactions)
        {
            var emptyPill = new Border
            {
                Background = (Brush)FindResource("Theme.PopupBg"),
                BorderBrush = (Brush)FindResource("Theme.PopupBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 7, 14, 7),
                Child = new TextBlock
                {
                    Text = "Bu dönemde işlem verisi yok",
                    Foreground = (Brush)FindResource("Theme.TextSecondary"),
                    FontSize = 11.5
                }
            };
            Canvas.SetLeft(emptyPill, Math.Max(left, left + (chartWidth - 185) / 2));
            Canvas.SetTop(emptyPill, top + chartHeight / 2 - 16);
            MonthlyChart.Children.Add(emptyPill);
        }

        void AddBar(double x, double barHeight, Brush brush, string tooltip, DateTime monthDate, string? txType)
        {
            if (barHeight <= 0) return;
            var renderedHeight = Math.Max(3, barHeight);
            var bar = new Border { Width = barWidth, Height = renderedHeight, Background = brush, CornerRadius = new CornerRadius(3.5, 3.5, 0, 0), ToolTip = tooltip, Cursor = Cursors.Hand };
            MotionHelper.SetIsVerticalBar(bar, true);
            bar.MouseLeftButtonUp += (_, _) => DrillDownMonth(monthDate, txType);
            Canvas.SetLeft(bar, x); Canvas.SetTop(bar, top + chartHeight - renderedHeight);
            if (!MotionHelper.ShouldSkipAnimations)
            {
                var scale = new ScaleTransform(1d, 0d);
                bar.RenderTransformOrigin = new Point(0.5d, 1.0d);
                bar.RenderTransform = scale;
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0d, 1d, TimeSpan.FromMilliseconds(440))
                {
                    BeginTime = TimeSpan.FromMilliseconds(Math.Min(700, 140 + (barIndex++) * 60)),
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                });
            }
            MonthlyChart.Children.Add(bar);
        }

        static decimal NiceAxisMaximum(decimal value)
        {
            var magnitude = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)value)));
            var normalized = value / magnitude;
            var factor = normalized <= 1 ? 1m : normalized <= 2 ? 2m : normalized <= 5 ? 5m : 10m;
            return factor * magnitude;
        }

        static string ShortAxisAmount(decimal value) => value == 0 ? "₺0" : value >= 1_000_000_000m
            ? $"{(value / 1_000_000_000m).ToString("0.#", Turkish)} mlr"
            : value >= 1_000_000m ? $"{(value / 1_000_000m).ToString("0.#", Turkish)} mn"
            : value >= 1_000m ? $"{(value / 1_000m).ToString("0.#", Turkish)} bin"
            : "₺" + value.ToString("N0", Turkish);
    }

    private void RenderNetWorthHistory()
    {
        NetWorthHistoryText.Text = _viewModel.NetWorthHistorySummary;
        UpdateForecastChartTabStyles();
        DrawForecastChart();
    }

    private void ReportsCashflowTab_Click(object sender, RoutedEventArgs e) => SelectReportsSubTab(0);

    private void ReportsProjectionTab_Click(object sender, RoutedEventArgs e) => SelectReportsSubTab(1);

    private void ReportsConsolidatedTab_Click(object sender, RoutedEventArgs e) => SelectReportsSubTab(2);

    private void ReportsMonthlyTab_Click(object sender, RoutedEventArgs e) => SelectReportsSubTab(3);

    internal void SwitchToMonthlySummaryTab(int? year = null, int? month = null)
    {
        if (year.HasValue && month is >= 1 and <= 12)
        {
            _monthlySummaryYear = year.Value;
            _monthlySummaryMonth = month.Value;
        }
        SelectReportsSubTab(3);
    }

    internal void SelectReportsSubTab(int index)
    {
        ReportsCashflowTabButton.Tag = index == 0 ? "Active" : null;
        ReportsProjectionTabButton.Tag = index == 1 ? "Active" : null;
        ReportsConsolidatedTabButton.Tag = index == 2 ? "Active" : null;
        if (ReportsMonthlyTabButton is not null)
            ReportsMonthlyTabButton.Tag = index == 3 ? "Active" : null;

        ReportsCashflowPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        ReportsProjectionPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        ReportsConsolidatedPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (ReportsMonthlyPanel is not null)
            ReportsMonthlyPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        if (index == 3)
            RenderMonthlySummary();

        UpdateLayout();
        if (index == 0) DrawMonthlyChart();
        else if (index == 1) DrawForecastChart();
        else if (index == 3) DrawMonthlyPaceChart();

        UIElement? activeSubPanel = index switch
        {
            1 => ReportsProjectionPanel,
            2 => ReportsConsolidatedPanel,
            3 => ReportsMonthlyPanel,
            _ => ReportsCashflowPanel
        };
        if (activeSubPanel is not null)
            MotionHelper.PlayTabEntrance(activeSubPanel, _services.AppSecurityService.IsPrivacyModeEnabled, $"reports-sub-{index}");
    }

    private void NetWorthTrendTab_Click(object sender, RoutedEventArgs e) => SelectForecastChartMode(true);

    private void ProjectionTrendTab_Click(object sender, RoutedEventArgs e) => SelectForecastChartMode(false);

    internal void SelectForecastChartMode(bool showNetWorthTrend)
    {
        _viewModel.SelectForecastChartMode(showNetWorthTrend);
        UpdateForecastChartTabStyles();
        DrawForecastChart();
    }

    private void UpdateForecastChartTabStyles()
    {
        var showTrend = _viewModel.ShowNetWorthTrendChart;
        ApplyTabStyle(NetWorthTrendTabButton, showTrend, this);
        ApplyTabStyle(ProjectionTrendTabButton, !showTrend, this);

        static void ApplyTabStyle(Button button, bool isActive, FrameworkElement scope)
        {
            button.Background = (Brush)scope.FindResource(isActive ? "Theme.SelectedSurface" : "Theme.ButtonBg");
            button.BorderBrush = (Brush)scope.FindResource(isActive ? "Theme.AccentPrimary" : "Theme.ButtonBorder");
            button.Foreground = (Brush)scope.FindResource(isActive ? "Theme.TextPrimary" : "Theme.TextSecondary");
        }
    }

    private void ForecastChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawForecastChart();

    private void DrawForecastChart()
    {
        if (!IsInitialized)
            return;

        ForecastChartCanvas.Children.Clear();
        if (_viewModel.ShowNetWorthTrendChart)
            DrawNetWorthTrendChart();
        else
            DrawProjectionComboChart();
    }

    private (double Width, double Height) ResolveForecastCanvasSize()
    {
        var width = ForecastChartCanvas.ActualWidth >= 80 ? ForecastChartCanvas.ActualWidth : 760d;
        var height = ForecastChartCanvas.ActualHeight >= 70 ? ForecastChartCanvas.ActualHeight : 185d;
        return (width, height);
    }

    private void DrawNetWorthTrendChart()
    {
        var snapshots = _viewModel.Snapshots;
        var (width, height) = ResolveForecastCanvasSize();
        const double left = 64, right = 18, top = 14, bottom = 26;
        var chartWidth = Math.Max(20, width - left - right);
        var chartHeight = Math.Max(20, height - top - bottom);

        if (snapshots.Count < 2)
        {
            DrawChartGrid(left, right, top, chartHeight, 0m, 100_000m);
            var msg = snapshots.Count == 1
                ? "Trend grafiği için en az 2 tarihçe kaydı gerekir ('Bugünü Kaydet')."
                : "Henüz tarihçe kaydı yok ('Bugünü Kaydet' veya 6 Aylık Projeksiyon sekmesini kullanın).";
            AddCenteredChartPill(msg, left, top, chartWidth, chartHeight);
            return;
        }

        var values = snapshots.Select(s => (double)s.ConsolidatedTryNetWorth).ToList();
        var rawMin = values.Min();
        var rawMax = values.Max();
        var span = rawMax - rawMin;
        double minVal, maxVal;
        if (span < 1d)
        {
            var pad = Math.Max(1000d, Math.Abs(rawMax) * 0.1d);
            minVal = rawMin - pad;
            maxVal = rawMax + pad;
        }
        else
        {
            minVal = rawMin - span * 0.12d;
            maxVal = rawMax + span * 0.15d;
        }
        var range = Math.Max(1d, maxVal - minVal);

        DrawChartGrid(left, right, top, chartHeight, (decimal)minVal, (decimal)maxVal);

        var linePoints = new PointCollection(snapshots.Count);
        var areaPoints = new PointCollection(snapshots.Count + 2);
        var coords = new List<(Point Pt, NetWorthSnapshot Snap)>(snapshots.Count);

        for (var i = 0; i < snapshots.Count; i++)
        {
            var x = left + chartWidth * i / (snapshots.Count - 1d);
            var ratio = ((double)snapshots[i].ConsolidatedTryNetWorth - minVal) / range;
            var y = top + chartHeight - ratio * chartHeight;
            var pt = new Point(x, y);
            coords.Add((pt, snapshots[i]));
            linePoints.Add(pt);
        }

        areaPoints.Add(new Point(coords[0].Pt.X, top + chartHeight));
        foreach (var (pt, _) in coords) areaPoints.Add(pt);
        areaPoints.Add(new Point(coords[^1].Pt.X, top + chartHeight));

        var accentBrush = (Brush)FindResource("Theme.ChartPortfolioStroke");
        var areaBrush = (Brush)FindResource("Theme.ChartPortfolioFill");

        ForecastChartCanvas.Children.Add(new Polygon
        {
            Points = areaPoints,
            Fill = areaBrush
        });

        ForecastChartCanvas.Children.Add(new Polyline
        {
            Points = linePoints,
            Stroke = accentBrush,
            StrokeThickness = 1.75,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        var xLabelStep = snapshots.Count <= 6 ? 1 : 2;
        for (var i = 0; i < coords.Count; i++)
        {
            var (pt, snap) = coords[i];
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = accentBrush,
                Stroke = (Brush)FindResource("Theme.CardBg"),
                StrokeThickness = 1.75,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{snap.SnapshotDate:dd.MM.yyyy}\nKonsolide Net Varlık: {Money(snap.ConsolidatedTryNetWorth)}\nNakit/Banka: {Money(snap.CashAndBankTry)}\nYatırım: {Money(snap.InvestmentsTry)}\nKart Borcu: {Money(snap.CreditCardDebtTry)}"
            };
            Canvas.SetLeft(dot, pt.X - 3);
            Canvas.SetTop(dot, pt.Y - 3);
            ForecastChartCanvas.Children.Add(dot);

            if (i == 0 || i == coords.Count - 1 || i % xLabelStep == 0)
            {
                var dateLabel = new TextBlock
                {
                    Text = snap.SnapshotDate.ToString("MMM yy", Turkish),
                    Foreground = (Brush)FindResource("Theme.TextSecondary"),
                    FontSize = 9.5,
                    Width = 56,
                    TextAlignment = TextAlignment.Center
                };
                Canvas.SetLeft(dateLabel, Math.Clamp(pt.X - 28, left - 10, width - right - 48));
                Canvas.SetTop(dateLabel, top + chartHeight + 6);
                ForecastChartCanvas.Children.Add(dateLabel);
            }
        }
    }

    private void DrawProjectionComboChart()
    {
        var forecast = _viewModel.LastForecast;
        var (width, height) = ResolveForecastCanvasSize();
        const double left = 64, right = 18, top = 22, bottom = 26;
        var chartWidth = Math.Max(20, width - left - right);
        var chartHeight = Math.Max(20, height - top - bottom);

        if (forecast is null || forecast.Months.Count == 0)
        {
            DrawChartGrid(left, right, top, chartHeight, 0m, 100_000m);
            AddCenteredChartPill("Projeksiyon verisi bulunmuyor.", left, top, chartWidth, chartHeight);
            return;
        }

        var months = forecast.Months;
        var maxBarVal = months.SelectMany(m => new[] { m.ProjectedIncome, m.ProjectedExpense }).DefaultIfEmpty(0m).Max();
        var barAxisMax = maxBarVal <= 0m ? 100m : maxBarVal * 1.15m;
        DrawChartGrid(left, right, top, chartHeight, 0m, barAxisMax);

        var incomeFill = (Brush)FindResource("Theme.ChartIncomeBarGradient");
        var expenseFill = (Brush)FindResource("Theme.ChartExpenseBarGradient");
        var slotWidth = chartWidth / months.Count;
        var barWidth = Math.Min(11, Math.Max(4, (slotWidth - 18) / 2));

        var cumValues = months.Select(m => (double)m.CumulativeBalance).ToList();
        var cumMin = cumValues.Min();
        var cumMax = cumValues.Max();
        var cumSpan = cumMax - cumMin;
        if (cumSpan < 1d)
        {
            var pad = Math.Max(1000d, Math.Abs(cumMax) * 0.1d);
            cumMin -= pad;
            cumMax += pad;
            cumSpan = cumMax - cumMin;
        }
        else
        {
            cumMin -= cumSpan * 0.12d;
            cumMax += cumSpan * 0.12d;
            cumSpan = cumMax - cumMin;
        }

        var linePoints = new PointCollection(months.Count);
        var lineDots = new List<(Point Pt, CashflowProjectionMonth Month)>(months.Count);

        for (var i = 0; i < months.Count; i++)
        {
            var m = months[i];
            var center = left + slotWidth * (i + 0.5);
            var incH = barAxisMax <= 0m ? 0d : chartHeight * (double)(m.ProjectedIncome / barAxisMax);
            var expH = barAxisMax <= 0m ? 0d : chartHeight * (double)(m.ProjectedExpense / barAxisMax);
            var tooltip = $"{m.Month.ToString("MMMM yyyy", Turkish)}\nTahmini Gelir: {Money(m.ProjectedIncome)}\nTahmini Gider: {Money(m.ProjectedExpense)}\nNet: {(m.ProjectedNet > 0m ? "+" : string.Empty)}{Money(m.ProjectedNet)}\nKümülatif Bakiye: {Money(m.CumulativeBalance)}";

            AddProjBar(center - barWidth - 1.5, incH, incomeFill, tooltip);
            AddProjBar(center + 1.5, expH, expenseFill, tooltip);

            var lineBandTop = top + 8;
            var lineBandHeight = Math.Max(20, chartHeight - 16);
            var ratio = ((double)m.CumulativeBalance - cumMin) / Math.Max(1d, cumSpan);
            var ly = lineBandTop + lineBandHeight - ratio * lineBandHeight;
            var pt = new Point(center, ly);
            linePoints.Add(pt);
            lineDots.Add((pt, m));

            var monthLabel = new TextBlock
            {
                Text = m.Month.ToString("MMM yy", Turkish),
                Foreground = (Brush)FindResource("Theme.TextSecondary"),
                FontSize = 9.5,
                Width = slotWidth,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Canvas.SetLeft(monthLabel, left + slotWidth * i);
            Canvas.SetTop(monthLabel, top + chartHeight + 6);
            ForecastChartCanvas.Children.Add(monthLabel);
        }

        var projLineBrush = (Brush)FindResource("Theme.ChartPortfolioStroke");
        ForecastChartCanvas.Children.Add(new Polyline
        {
            Points = linePoints,
            Stroke = projLineBrush,
            StrokeThickness = 1.75,
            StrokeLineJoin = PenLineJoin.Round
        });

        foreach (var (pt, m) in lineDots)
        {
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = projLineBrush,
                Stroke = (Brush)FindResource("Theme.CardBg"),
                StrokeThickness = 1.5,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{m.Month.ToString("MMMM yyyy", Turkish)}\nKümülatif Bakiye: {Money(m.CumulativeBalance)}"
            };
            Canvas.SetLeft(dot, pt.X - 3);
            Canvas.SetTop(dot, pt.Y - 3);
            ForecastChartCanvas.Children.Add(dot);
        }

        var legend = new TextBlock
        {
            Text = "Gelir · Gider · Kümülatif Bakiye",
            Foreground = (Brush)FindResource("Theme.TextMuted"),
            FontSize = 10,
            FontWeight = FontWeights.Medium
        };
        Canvas.SetRight(legend, right);
        Canvas.SetTop(legend, 2);
        ForecastChartCanvas.Children.Add(legend);
        MotionHelper.AnimateChartReveal(ForecastChartCanvas, durationMs: 520);

        void AddProjBar(double x, double barHeight, Brush brush, string tip)
        {
            if (barHeight <= 0d) return;
            var h = Math.Max(3d, barHeight);
            var bar = new Border
            {
                Width = barWidth,
                Height = h,
                Background = brush,
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                ToolTip = tip,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, top + chartHeight - h);
            ForecastChartCanvas.Children.Add(bar);
        }
    }

    private void DrawChartGrid(double left, double right, double top, double chartHeight, decimal minValue, decimal maxValue)
    {
        var (width, _) = ResolveForecastCanvasSize();
        var span = maxValue - minValue;
        for (var i = 0; i <= 4; i++)
        {
            var y = top + chartHeight * i / 4d;
            var gridLine = new Line
            {
                X1 = left,
                X2 = width - right,
                Y1 = y,
                Y2 = y,
                Stroke = (Brush)FindResource("Theme.ChartGrid"),
                StrokeThickness = 1,
                Opacity = i == 4 ? 0.55 : 0.28
            };
            if (i < 4) gridLine.StrokeDashArray = new DoubleCollection { 3, 5 };
            ForecastChartCanvas.Children.Add(gridLine);

            var tickVal = maxValue - span * i / 4m;
            var label = new TextBlock
            {
                Text = FormatShortTryAxis(tickVal),
                Foreground = (Brush)FindResource("Theme.TextMuted"),
                FontSize = 9.5,
                Width = left - 8,
                TextAlignment = TextAlignment.Right
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, y - 7);
            ForecastChartCanvas.Children.Add(label);
        }
    }

    private void AddCenteredChartPill(string message, double left, double top, double chartWidth, double chartHeight)
    {
        var pill = new Border
        {
            Background = (Brush)FindResource("Theme.PopupBg"),
            BorderBrush = (Brush)FindResource("Theme.Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 7, 14, 7),
            Child = new TextBlock
            {
                Text = message,
                Foreground = (Brush)FindResource("Theme.TextSecondary"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = Math.Max(140, chartWidth - 24)
            }
        };
        Canvas.SetLeft(pill, left + Math.Max(8, (chartWidth - Math.Min(360, chartWidth - 16)) / 2));
        Canvas.SetTop(pill, top + chartHeight / 2 - 18);
        ForecastChartCanvas.Children.Add(pill);
    }

    private static string FormatShortTryAxis(decimal value)
    {
        if (value == 0m) return "₺0";
        var sign = value < 0m ? "-" : string.Empty;
        var abs = Math.Abs(value);
        if (abs >= 1_000_000_000m) return $"{sign}₺{(abs / 1_000_000_000m).ToString("0.#", Turkish)} mlr";
        if (abs >= 1_000_000m) return $"{sign}₺{(abs / 1_000_000m).ToString("0.#", Turkish)} mn";
        if (abs >= 1_000m) return $"{sign}₺{(abs / 1_000m).ToString("0.#", Turkish)} bin";
        return $"{sign}₺{abs.ToString("N0", Turkish)}";
    }

    internal ExcelWorkbookExportData BuildExcelWorkbookData() => _viewModel.BuildExcelWorkbookData();

    private void ExportExcelWorkbook_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = BuildExcelWorkbookData();
            var dialog = new SaveFileDialog
            {
                Title = "5 Sekmeli Excel Çalışma Kitabı Dışa Aktar",
                Filter = "Excel Çalışma Kitabı (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                AddExtension = true,
                FileName = $"finans-raporu-{DateTime.Today:yyyy-MM-dd}.xlsx"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                return;

            ExcelWorkbookExporter.Export(dialog.FileName, data);
            StatusText.Text = $"5 sekmeli Excel çalışma kitabı kaydedildi: {dialog.FileName}";

            var openChoice = ThemedMessageDialog.Show(
                Window.GetWindow(this),
                $"Excel (.xlsx) çalışma kitabı kaydedildi:\n{dialog.FileName}\n\nŞimdi açmak ister misiniz?",
                "Excel Dışa Aktarıldı",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (openChoice == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Excel dosyası dışa aktarılamadı.\n\n{ex.Message}",
                "Excel Dışa Aktarma", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RenderTagSummaries()
    {
        if (TagSummaryGrid is null || TagSummaryEmptyText is null) return;
        var tags = _viewModel.TagSummaries;
        if (tags.Count == 0)
        {
            TagSummaryGrid.ItemsSource = null;
            TagSummaryGrid.Visibility = Visibility.Collapsed;
            TagSummaryEmptyText.Visibility = Visibility.Visible;
            TagSummarySubtitleText.Text = "Seçili dönemdeki çapraz kategori etiket maliyetleri";
            return;
        }

        TagSummaryGrid.Visibility = Visibility.Visible;
        TagSummaryEmptyText.Visibility = Visibility.Collapsed;
        TagSummarySubtitleText.Text = $"{tags.Count} aktif etiket · seçili dönem maliyet özeti";
        TagSummaryGrid.ItemsSource = tags.Select(t => new TagSummaryRowVm(
            t.Tag,
            t.TransactionCount.ToString("N0", Turkish),
            Money(t.ExpenseTotal),
            Money(t.IncomeTotal),
            (t.NetTotal > 0m ? "+" : string.Empty) + Money(t.NetTotal))).ToList();
    }

    internal ExecutiveReportData BuildExecutiveReportData() => _viewModel.BuildExecutiveReportData();

    private void ExportExecutiveReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = BuildExecutiveReportData();
            var dialog = new SaveFileDialog
            {
                Title = "Yönetici Finans Raporunu Dışa Aktar",
                Filter = "HTML Yönetici Raporu (*.html)|*.html",
                DefaultExt = ".html",
                FileName = $"finans-raporu-{DateTime.Today:yyyy-MM-dd}.html"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                return;

            ExecutiveReportHtmlExporter.Export(dialog.FileName, data);
            StatusText.Text = $"Yönetici raporu HTML olarak kaydedildi: {dialog.FileName}";

            var openChoice = ThemedMessageDialog.Show(
                Window.GetWindow(this),
                $"Yönetici raporu kaydedildi:\n{dialog.FileName}\n\nTarayıcıda şimdi açmak ister misiniz? (Ctrl+P ile PDF olarak da kaydedebilirsiniz.)",
                "Rapor Dışa Aktarıldı",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (openChoice == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yönetici raporu dışa aktarılamadı.\n\n{ex.Message}",
                "Rapor Dışa Aktarma", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SaveSnapshot_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveCurrentSnapshot();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Net varlık anlık görüntüsü kaydedilemedi.\n\n{ex.Message}",
                "Net Varlık Tarihçesi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal void SaveCurrentSnapshot()
    {
        _viewModel.SaveCurrentSnapshot();
        RenderNetWorthHistory();
        StatusText.Text = _viewModel.StatusMessage;
    }

    private void ForecastHorizon_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_simulatorReady) return;
        if (ForecastHorizonBox.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var months))
        {
            _viewModel.ForecastHorizonMonths = months;
            ApplySimulatorInputsAndRun();
        }
    }

    private void Simulate_Click(object sender, RoutedEventArgs e) => ApplySimulatorInputsAndRun();

    private void ApplySimulatorInputsAndRun()
    {
        if (!_simulatorReady) return;
        if (TurkishAmountParser.TryParse(ExtraSavingsBox.Text, out var extra))
            _viewModel.ExtraMonthlySavings = extra;
        if (decimal.TryParse(ReturnRateBox.Text.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var ret))
            _viewModel.ExpectedAnnualReturnPercent = ret;
        if (decimal.TryParse(InflationRateBox.Text.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var inf))
            _viewModel.AnnualInflationPercent = inf;
        if (!string.IsNullOrWhiteSpace(TargetNetWorthBox.Text) && TurkishAmountParser.TryParse(TargetNetWorthBox.Text, out var target))
            _viewModel.TargetNetWorth = target;
        else
            _viewModel.TargetNetWorth = null;

        _viewModel.RunWhatIfSimulation();
        RenderHealthAndWhatIf();
        if (!_viewModel.ShowNetWorthTrendChart)
            DrawForecastChart();
    }

    private void RenderHealthAndWhatIf()
    {
        if (HealthScoreBadgeText is null || WhatIfSummaryText is null) return;

        if (_viewModel.HealthScore is { } health)
        {
            if (health.HasInsufficientData)
            {
                HealthScoreBadgeText.Text = "Skor: —/100 (Veri bekleniyor)";
                HealthMetricsSummaryText.Text = "Tasarruf, acil durum fonu ve borç oranı ilk kayıtlar eklendikten sonra hesaplanır.";
                HealthScoreBadge.Background = (Brush)FindResource("Theme.InnerPanelBg");
            }
            else
            {
                HealthScoreBadgeText.Text = $"Skor: {health.OverallScore}/100 ({health.GradeLabel})";
                HealthMetricsSummaryText.Text = $"Tasarruf: %{health.SavingsRatePercent:0.#} · Acil Fon: {health.EmergencyRunwayMonths:0.#} ay · Borç/Varlık: %{health.DebtToAssetRatioPercent:0.#}";
                HealthScoreBadge.Background = (Brush)FindResource(health.OverallScore >= 70
                    ? "Theme.IncomeSurface"
                    : health.OverallScore >= 50 ? "Theme.InfoSurface" : "Theme.ExpenseSurface");
            }
        }

        if (_viewModel.WhatIfResult is { } sim)
        {
            var cur = sim.BaseCurrency;
            var targetText = sim.MonthsToTargetNetWorth is { } m
                ? $" · Hedefe ulaşma: {m} ay ({sim.EstimatedTargetDate:MMM yyyy})"
                : string.Empty;
            var instText = sim.TotalInstallmentsInHorizon > 0m
                ? $" · Taksit yükü: {CurrencyDisplay(sim.TotalInstallmentsInHorizon, cur)}"
                : string.Empty;
            WhatIfSummaryText.Text = $"{sim.Parameters.HorizonMonths} ay sonu Nominal: {CurrencyDisplay(sim.EndingNominalNetWorth, cur)} · Reel (enflasyondan arındırılmış): {CurrencyDisplay(sim.EndingRealNetWorth, cur)}{instText}{targetText}";
        }
    }

    private void RenderSmartInsights()
    {
        if (SmartCardsList is null || DiscoveredSubsList is null) return;
        var smart = _viewModel.SmartInsights;
        if (smart is null)
        {
            SmartCardsList.ItemsSource = null;
            DiscoveredSubsList.ItemsSource = null;
            SmartAnomaliesEmptyText.Visibility = DiscoveredSubsEmptyText.Visibility = Visibility.Visible;
            return;
        }

        var cards = smart.Cards.Select(c => new InsightVm(
            c.Title,
            _services.AppSecurityService.IsPrivacyModeEnabled ? $"{c.CategoryTag} içgörüsü (Gizlilik Modu aktif)" : c.Detail,
            c.Severity switch
            {
                FinancialInsightSeverity.Positive => (Brush)FindResource("Theme.Income"),
                FinancialInsightSeverity.Critical => (Brush)FindResource("Theme.Expense"),
                FinancialInsightSeverity.Warning => (Brush)FindResource("Theme.Warning"),
                _ => (Brush)FindResource("Theme.ElectricBlue")
            })).ToList();
        SmartCardsList.ItemsSource = cards;
        SmartAnomaliesEmptyText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var subs = smart.DiscoveredSubscriptions.Select(s => new DiscoveredSubRowVm(
            s,
            $"{s.Description} ({s.Category})",
            $"Ort. {Money(s.AverageAmount)} · ~{s.AverageIntervalDays} günde bir ({s.OccurrenceCount} kayıt) · Son: {s.LastDate:dd.MM.yyyy}")).ToList();
        DiscoveredSubsList.ItemsSource = subs;
        DiscoveredSubsEmptyText.Visibility = subs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        SmartInsightsSummaryText.Text = $"{smart.Anomalies.Count} harcama anomalisi · {smart.DiscoveredSubscriptions.Count} gizli abonelik keşfi · {smart.Cards.Count} veri tabanlı içgörü";
    }

    private void ConvertSubscription_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DiscoveredSubscription sub })
            return;

        try
        {
            _viewModel.ConvertDiscoveredSubscription(sub);
            SyncFromViewModel();
            RecordsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Düzenli plan oluşturulamadı.\n\n{ex.Message}",
                "Abonelik Dönüştürme", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public event Action? RecordsChanged;

    private string CurrencyDisplay(decimal amount, string currency) => _services.AppSecurityService.IsPrivacyModeEnabled
        ? _services.AppSecurityService.FormatMoney(amount, currency)
        : $"{amount:N2} {currency}";

    private string Money(decimal amount) => _services.AppSecurityService.IsPrivacyModeEnabled
        ? _services.AppSecurityService.FormatMoney(amount, "TRY")
        : amount.ToString("C2", Turkish);

    private void ExcludeDemoCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_simulatorReady || ExcludeDemoCheckBox is null) return;
        _viewModel.ExcludeDemoFromConsolidatedWealth = ExcludeDemoCheckBox.IsChecked == true;
        RenderConsolidatedWealth();
    }

    private void TaxYearCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_simulatorReady || TaxYearCombo.SelectedItem is not int year) return;
        _viewModel.SelectedTaxYear = year;
        RenderAnnualTaxSummary();
    }

    private void RenderConsolidatedWealth()
    {
        if (ConsolidatedWealthGrid is null || ConsNetWorthText is null) return;
        var wealth = _viewModel.ConsolidatedWealth;
        if (wealth is null)
        {
            ConsNetWorthText.Text = ConsAssetsText.Text = ConsLiabilitiesText.Text = "—";
            ConsWorkspaceCountText.Text = "0";
            ConsolidatedWealthGrid.ItemsSource = null;
            return;
        }

        _simulatorReady = false;
        ExcludeDemoCheckBox.IsChecked = wealth.ExcludeDemoWorkspace;
        _simulatorReady = true;

        var cur = wealth.BaseCurrency;
        ConsolidatedWealthSubtitleText.Text = $"Baz para birimi: {cur} · {(wealth.ExcludeDemoWorkspace ? "Demo hariç" : "Demo dahil")} · {wealth.IncludedWorkspaceCount} çalışma alanı";
        ConsNetWorthText.Text = CurrencyDisplay(wealth.TotalNetWorth, cur);
        ConsNetWorthText.Foreground = wealth.TotalNetWorth < 0m ? (Brush)FindResource("Theme.Expense") : (Brush)FindResource("Theme.Income");
        ConsAssetsText.Text = CurrencyDisplay(wealth.TotalAssets, cur);
        ConsLiabilitiesText.Text = CurrencyDisplay(wealth.TotalLiabilities, cur);
        ConsWorkspaceCountText.Text = wealth.IncludedWorkspaceCount.ToString(Turkish);

        ConsolidatedWealthGrid.ItemsSource = wealth.Workspaces.Select(w => new ConsolidatedWealthRowVm(
            w.WorkspaceName,
            w.IsDemoWorkspace ? "Demo" : w.WorkspaceType == WorkspaceType.Business ? "İşletme" : "Kişisel",
            CurrencyDisplay(w.TotalAssets, cur),
            CurrencyDisplay(w.TotalLiabilities, cur),
            CurrencyDisplay(w.NetWorth, cur),
            $"%{w.WeightPercent:0.#}")).ToList();
    }

    private void RenderAnnualTaxSummary()
    {
        if (TaxYearCombo is null || AnnualMonthsGrid is null) return;
        _simulatorReady = false;
        if (_viewModel.AvailableTaxYears.Count > 0)
        {
            TaxYearCombo.ItemsSource = _viewModel.AvailableTaxYears;
            TaxYearCombo.SelectedItem = _viewModel.SelectedTaxYear;
        }
        _simulatorReady = true;

        var annual = _viewModel.AnnualTaxSummary;
        if (annual is null)
        {
            AnnualCashSummaryText.Text = AnnualRealizedPnLText.Text = AnnualDividendsText.Text = AnnualLoanInterestText.Text = "—";
            AnnualMonthsGrid.ItemsSource = AnnualAssetPnLGrid.ItemsSource = AnnualTaxTagsGrid.ItemsSource = null;
            return;
        }

        var cur = annual.BaseCurrency;
        AnnualSummarySubtitleText.Text = $"{annual.Year} Mali Yılı ({cur}) · Tasarruf Oranı: %{annual.AverageSavingsRatePercent:0.#}";
        AnnualCashSummaryText.Text = $"{CurrencyDisplay(annual.TotalIncome, cur)} / {CurrencyDisplay(annual.TotalExpense, cur)}";
        AnnualRealizedPnLText.Text = CurrencyDisplay(annual.TotalRealizedProfitLossBase, cur);
        AnnualRealizedPnLText.Foreground = annual.TotalRealizedProfitLossBase < 0m ? (Brush)FindResource("Theme.Expense") : (Brush)FindResource("Theme.Income");
        AnnualDividendsText.Text = CurrencyDisplay(annual.TotalDividendIncomeBase, cur);
        AnnualLoanInterestText.Text = CurrencyDisplay(annual.TotalLoanInterestPaidBase, cur);

        AnnualMonthsGrid.ItemsSource = annual.Months.Select(m => new AnnualMonthRowVm(
            m.MonthName,
            CurrencyDisplay(m.Income, cur),
            CurrencyDisplay(m.Expense, cur),
            CurrencyDisplay(m.NetSavings, cur))).ToList();

        AnnualAssetPnLGrid.ItemsSource = annual.RealizedByAssetClass.Select(a => new AnnualAssetRowVm(
            a.AssetTypeLabel,
            CurrencyDisplay(a.RealizedProfitLossBase, cur),
            CurrencyDisplay(a.DividendIncomeBase, cur))).ToList();

        var tagRows = (annual.HighlightedTaxTagExpenses.Count > 0 ? annual.HighlightedTaxTagExpenses : annual.TaggedExpenses).Take(8).ToList();
        AnnualTaxTagsGrid.ItemsSource = tagRows.Select(t => new AnnualTagRowVm(
            t.Tag,
            t.TransactionCount,
            CurrencyDisplay(t.ExpenseAmount, cur))).ToList();
    }

    private void DrillDownMonth(DateTime month, string? txType)
    {
        var start = new DateTime(month.Year, month.Month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        _services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
            TransactionType: txType,
            FromDate: start,
            ToDate: end));
    }

    private void CategoryBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var category = (sender as FrameworkElement)?.DataContext switch
        {
            CategoryFinancialReport cb => cb.Category,
            CategoryBreakdownRow row => row.Category,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(category)) return;
        _services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
            Category: category,
            TransactionType: "Gider",
            FromDate: _viewModel.StartDate,
            ToDate: _viewModel.EndDate));
    }

    private void CategoryGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (CategoryGrid.SelectedItem is CategoryFinancialReport row && !string.IsNullOrWhiteSpace(row.Category))
        {
            _services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
                Category: row.Category,
                TransactionType: "Gider",
                FromDate: _viewModel.StartDate,
                ToDate: _viewModel.EndDate));
        }
    }

    private void TagSummaryGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TagSummaryGrid.SelectedItem is TagSummaryRowVm row && !string.IsNullOrWhiteSpace(row.Tag))
        {
            _services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
                Tag: row.Tag,
                FromDate: _viewModel.StartDate,
                ToDate: _viewModel.EndDate));
        }
    }

    private void AnnualTaxTagsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (AnnualTaxTagsGrid.SelectedItem is AnnualTagRowVm row && !string.IsNullOrWhiteSpace(row.Tag))
        {
            var year = _viewModel.SelectedTaxYear > 0 ? _viewModel.SelectedTaxYear : DateTime.Today.Year;
            _services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
                Tag: row.Tag,
                TransactionType: "Gider",
                FromDate: new DateTime(year, 1, 1),
                ToDate: new DateTime(year, 12, 31)));
        }
    }

    private void PrevMonthlySummary_Click(object sender, RoutedEventArgs e)
    {
        var dt = new DateTime(_monthlySummaryYear, _monthlySummaryMonth, 1).AddMonths(-1);
        _monthlySummaryYear = dt.Year;
        _monthlySummaryMonth = dt.Month;
        RenderMonthlySummary();
    }

    private void NextMonthlySummary_Click(object sender, RoutedEventArgs e)
    {
        var dt = new DateTime(_monthlySummaryYear, _monthlySummaryMonth, 1).AddMonths(1);
        _monthlySummaryYear = dt.Year;
        _monthlySummaryMonth = dt.Month;
        RenderMonthlySummary();
    }

    private void CurrentMonthlySummary_Click(object sender, RoutedEventArgs e)
    {
        _monthlySummaryYear = DateTime.Today.Year;
        _monthlySummaryMonth = DateTime.Today.Month;
        RenderMonthlySummary();
    }

    private void MonthlyPaceDaily_Click(object sender, RoutedEventArgs e)
    {
        _monthlyPaceWeekly = false;
        DrawMonthlyPaceChart();
    }

    private void MonthlyPaceWeekly_Click(object sender, RoutedEventArgs e)
    {
        _monthlyPaceWeekly = true;
        DrawMonthlyPaceChart();
    }

    private void MonthlyPaceCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMonthlyPaceChart();

    private void MonthlyCategoryBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string category } && !string.IsNullOrWhiteSpace(category))
        {
            var start = new DateTime(_monthlySummaryYear, _monthlySummaryMonth, 1);
            var end = start.AddMonths(1).AddDays(-1);
            _services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
                Category: category,
                TransactionType: "Gider",
                FromDate: start,
                ToDate: end));
        }
    }

    private void RenderMonthlySummary()
    {
        if (MonthlySummaryPeriodText is null || MonthlyCategoryBarsList is null) return;

        var transactions = _services.CreateReadOnlyStore().Load().Transactions;
        var splits = _services.CreateTransactionSplitStore().LoadAllByTransaction();
        var tags = _services.CreateTransactionTagStore().LoadAllTagsByTransaction();
        var importMeta = _services.CreateStatementImportMetadataStore().LoadAllByTransactionId();

        var summary = _services.MonthlyStatementSummaryService.Build(
            _monthlySummaryYear,
            _monthlySummaryMonth,
            transactions,
            splits,
            tags,
            importMeta);
        _lastMonthlySummary = summary;

        var culture = LocalizationManager.CurrentLanguageCode.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.GetCultureInfo("en-US")
            : Turkish;

        var periodDt = new DateTime(_monthlySummaryYear, _monthlySummaryMonth, 1);
        MonthlySummaryPeriodText.Text = periodDt.ToString("MMMM yyyy", culture);
        MonthlySummarySubtitleText.Text = $"{summary.Categories.Count} kategori · {summary.TopExpenses.Count} öne çıkan harcama";

        MonthlyIncomeText.Text = Money(summary.TotalIncome);
        MonthlyIncomeSubText.Text = summary.RefundCount > 0 ? $"{summary.RefundCount} iade dahil" : "Düzenli ve tekil gelirler";

        MonthlyExpenseText.Text = Money(summary.TotalExpense);
        if (summary.PreviousMonthExpense > 0m)
        {
            var expDelta = ((summary.TotalExpense - summary.PreviousMonthExpense) / summary.PreviousMonthExpense) * 100m;
            MonthlyExpenseDeltaText.Text = $"Önceki aya göre: {(expDelta > 0 ? "+" : string.Empty)}{expDelta:0.#}%";
        }
        else
        {
            MonthlyExpenseDeltaText.Text = "Önceki ay kıyaslama verisi yok";
        }

        MonthlyNetText.Text = Money(summary.NetAmount);
        MonthlyNetText.Foreground = summary.NetAmount < 0m
            ? (Brush)FindResource("Theme.Expense")
            : (Brush)FindResource("Theme.Income");
        MonthlySavingsRateText.Text = $"Tasarruf oranı: %{summary.SavingsRatePercent:0.#}";

        MonthlyInstallmentText.Text = Money(summary.InstallmentExpenseTotal);
        MonthlyRefundSubText.Text = $"Taksit: {summary.InstallmentExpenseCount} · İade: {Money(summary.RefundTotal)}";

        var incBg = (Brush)FindResource("Theme.IncomeSurface");
        var incFg = (Brush)FindResource("Theme.Income");
        var expBg = (Brush)FindResource("Theme.ExpenseSurface");
        var expFg = (Brush)FindResource("Theme.Expense");
        var neuBg = (Brush)FindResource("Theme.SurfaceElevated");
        var neuFg = (Brush)FindResource("Theme.TextSecondary");

        MonthlyCategoryBarsList.ItemsSource = summary.Categories.Select(c =>
        {
            string deltaText;
            Brush dBg;
            Brush dFg;
            if (!c.ChangePercent.HasValue)
            {
                deltaText = "Yeni";
                dBg = neuBg;
                dFg = neuFg;
            }
            else if (c.ChangePercent.Value > 0m)
            {
                deltaText = $"+{c.ChangePercent.Value:0.#}%";
                dBg = expBg;
                dFg = expFg;
            }
            else if (c.ChangePercent.Value < 0m)
            {
                deltaText = $"{c.ChangePercent.Value:0.#}%";
                dBg = incBg;
                dFg = incFg;
            }
            else
            {
                deltaText = "0%";
                dBg = neuBg;
                dFg = neuFg;
            }

            return new MonthlyCatBarVm(
                c.Category,
                (double)c.SharePercent,
                $"{Money(c.CurrentAmount)} (%{c.SharePercent:0.#})",
                deltaText,
                dBg,
                dFg);
        }).ToList();
        MonthlyCatEmptyText.Visibility = summary.Categories.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        MonthlyTop5List.ItemsSource = summary.TopExpenses.Select(t => new MonthlyTop5RowVm(
            t.Description,
            string.IsNullOrWhiteSpace(t.InstallmentTag)
                ? $"{t.Date:dd.MM.yyyy} · {t.Category}"
                : $"{t.Date:dd.MM.yyyy} · {t.Category} · {t.InstallmentTag}",
            Money(t.Amount))).ToList();
        MonthlyTop5EmptyText.Visibility = summary.TopExpenses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DrawMonthlyPaceChart();
    }

    private void DrawMonthlyPaceChart()
    {
        if (MonthlyPaceCanvas is null || _lastMonthlySummary is null) return;

        var activeBg = (Brush)FindResource("Theme.ChartToggleActiveBg");
        var activeFg = (Brush)FindResource("Theme.TextPrimary");
        var mutedFg = (Brush)FindResource("Theme.TextSecondary");
        MonthlyPaceDailyButton.Background = !_monthlyPaceWeekly ? activeBg : Brushes.Transparent;
        MonthlyPaceDailyButton.Foreground = !_monthlyPaceWeekly ? activeFg : mutedFg;
        MonthlyPaceWeeklyButton.Background = _monthlyPaceWeekly ? activeBg : Brushes.Transparent;
        MonthlyPaceWeeklyButton.Foreground = _monthlyPaceWeekly ? activeFg : mutedFg;

        MonthlyPaceCanvas.Children.Clear();
        var w = MonthlyPaceCanvas.ActualWidth > 40 ? MonthlyPaceCanvas.ActualWidth : 760d;
        var h = MonthlyPaceCanvas.ActualHeight > 40 ? MonthlyPaceCanvas.ActualHeight : 176d;

        var values = _monthlyPaceWeekly
            ? _lastMonthlySummary.WeeklyPace.Select(p => (Label: $"{p.WeekIndex}.H ({p.Label})", Value: p.ExpenseAmount)).ToList()
            : _lastMonthlySummary.DailyPace.Select(p => (Label: p.Day.ToString(Turkish), Value: p.ExpenseAmount)).ToList();

        var maxVal = values.Select(v => v.Value).DefaultIfEmpty(0m).Max();
        MonthlyPaceEmptyText.Visibility = maxVal <= 0m ? Visibility.Visible : Visibility.Collapsed;
        if (maxVal <= 0m) return;

        const double padL = 12d;
        const double padR = 12d;
        const double padT = 16d;
        const double padB = 26d;
        var usableW = Math.Max(40d, w - padL - padR);
        var usableH = Math.Max(30d, h - padT - padB);

        var gridBrush = (Brush)FindResource("Theme.ChartGrid");
        for (var g = 0; g <= 2; g++)
        {
            var gy = padT + usableH * g / 2d;
            MonthlyPaceCanvas.Children.Add(new Line
            {
                X1 = padL, X2 = padL + usableW, Y1 = gy, Y2 = gy,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 }
            });
        }

        var slotW = usableW / Math.Max(1, values.Count);
        var barW = Math.Clamp(slotW * (_monthlyPaceWeekly ? 0.56d : 0.68d), 4d, _monthlyPaceWeekly ? 54d : 18d);
        var barBrush = (Brush)FindResource("Theme.AccentPrimary");
        var labelBrush = (Brush)FindResource("Theme.TextMuted");
        var labelStep = _monthlyPaceWeekly ? 1 : (values.Count > 20 ? 3 : 2);

        var paceBarIdx = 0;
        for (var i = 0; i < values.Count; i++)
        {
            var item = values[i];
            var barH = item.Value > 0m ? Math.Max(3d, (double)(item.Value / maxVal) * usableH) : 0d;
            var cx = padL + slotW * i + slotW * 0.5d;
            if (barH > 0d)
            {
                var bar = new Border
                {
                    Width = barW,
                    Height = barH,
                    CornerRadius = new CornerRadius(3, 3, 0, 0),
                    Background = barBrush,
                    ToolTip = $"{item.Label}: {Money(item.Value)}"
                };
                MotionHelper.SetIsVerticalBar(bar, true);
                if (!MotionHelper.ShouldSkipAnimations)
                {
                    var scale = new ScaleTransform(1d, 0d);
                    bar.RenderTransformOrigin = new Point(0.5d, 1.0d);
                    bar.RenderTransform = scale;
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0d, 1d, TimeSpan.FromMilliseconds(380))
                    {
                        BeginTime = TimeSpan.FromMilliseconds(Math.Min(420, (paceBarIdx++) * 14)),
                        EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                    });
                }
                Canvas.SetLeft(bar, cx - barW * 0.5d);
                Canvas.SetTop(bar, padT + usableH - barH);
                MonthlyPaceCanvas.Children.Add(bar);
            }

            if (i % labelStep == 0 || i == values.Count - 1)
            {
                var txt = new TextBlock
                {
                    Text = item.Label,
                    Foreground = labelBrush,
                    FontSize = 9.5
                };
                Canvas.SetLeft(txt, cx - (_monthlyPaceWeekly ? 22d : 6d));
                Canvas.SetTop(txt, padT + usableH + 6d);
                MonthlyPaceCanvas.Children.Add(txt);
            }
        }
    }

    private sealed record CategoryBreakdownRow(string Category, double Percentage, string ExpenseDisplay);
    private sealed record MonthlyCatBarVm(string Category, double SharePercent, string AmountAndShareDisplay, string DeltaText, Brush DeltaBg, Brush DeltaFg);
    private sealed record MonthlyTop5RowVm(string Description, string MetaText, string AmountDisplay);
    private sealed record TagSummaryRowVm(string Tag, string CountDisplay, string ExpenseDisplay, string IncomeDisplay, string NetDisplay);
    private sealed record DiscoveredSubRowVm(DiscoveredSubscription Subscription, string Title, string Detail);
    private sealed record ReportCategoryRow(string Category, string CurrentDisplay, string PreviousDisplay, string ChangeDisplay, int CurrentCount);
    private sealed record ProjectionRowVm(string MonthDisplay, string IncomeDisplay, string ExpenseDisplay, string NetDisplay, string CumulativeDisplay);
    private sealed record InsightVm(string Title, string Detail, Brush AccentBrush);
    private sealed record ConsolidatedWealthRowVm(string NameDisplay, string TypeDisplay, string AssetsDisplay, string LiabilitiesDisplay, string NetWorthDisplay, string WeightDisplay);
    private sealed record AnnualMonthRowVm(string MonthName, string IncomeDisplay, string ExpenseDisplay, string NetDisplay);
    private sealed record AnnualAssetRowVm(string AssetClass, string RealizedDisplay, string DividendDisplay);
    private sealed record AnnualTagRowVm(string Tag, int Count, string ExpenseDisplay);
}
