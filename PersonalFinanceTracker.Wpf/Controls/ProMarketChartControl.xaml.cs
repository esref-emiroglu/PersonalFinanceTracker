using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf.Controls;

public partial class ProMarketChartControl : UserControl
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private readonly ChartVisualHost _visualHost = new();
    private IReadOnlyList<MarketPricePoint> _fullSeries = [];
    private IReadOnlyList<decimal?> _ma20Full = [];
    private IReadOnlyList<decimal?> _ma50Full = [];
    private IReadOnlyList<decimal?> _ema20Full = [];
    private string _currencyCode = "TRY";
    private bool _hasOhlc = true;
    private bool _isIntraday;
    private decimal? _averageCost;
    private bool _isPrivacyMode;
    private string _activeRangeKey = "3A";

    private bool _isCandlestickMode = true;
    private bool _userPreferredCandlestickMode = true;
    private bool _isLoading;
    private bool _showMa20;
    private bool _showMa50;
    private bool _showEma20;
    private bool _showVolume = true;

    private int _viewStart;
    private int _viewCount;
    private int _hoverLocalIndex = -1;
    private Point? _cursorPoint;

    private bool _isPanning;
    private Point _panStartPoint;
    private int _panStartViewStart;
    private DateTime _lastClickUtc = DateTime.MinValue;

    public ProMarketChartControl()
    {
        InitializeComponent();
        PlotContainer.Children.Insert(0, _visualHost);
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    public event EventHandler<string>? TimeframeRequested;

    internal bool IsLoading => _isLoading;
    internal string ActiveRangeKey => _activeRangeKey;
    internal string CurrencyCode => _currencyCode;
    internal int SeriesCount => _fullSeries.Count;
    internal bool HasOhlc => _hasOhlc;
    internal bool IsIntraday => _isIntraday;
    internal decimal? LastClosePrice => _fullSeries.Count > 0 ? _fullSeries[^1].ClosePrice : null;
    internal string ReadoutCloseDisplay => ReadoutCloseText.Text;
    internal int Ma20PointsCount => _ma20Full.Count;
    internal int Ma50PointsCount => _ma50Full.Count;
    internal int Ema20PointsCount => _ema20Full.Count;

    internal void SetLoading(bool isLoading)
    {
        _isLoading = isLoading;
        LoadingBadge.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        if (isLoading && _fullSeries.Count < 2)
            EmptyStateText.Visibility = Visibility.Collapsed;
        else if (!isLoading && _fullSeries.Count < 2)
            EmptyStateText.Visibility = Visibility.Visible;
    }

    internal void SetSeries(
        IReadOnlyList<MarketPricePoint> points,
        string currencyCode,
        bool hasOhlc,
        bool isIntraday,
        decimal? averageCost,
        bool isPrivacyMode,
        string activeRangeKey)
    {
        _fullSeries = points ?? [];
        _currencyCode = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();
        _hasOhlc = hasOhlc && _fullSeries.Any(p => p.OpenPrice.HasValue || p.HighPrice.HasValue || p.LowPrice.HasValue);
        _isIntraday = isIntraday;
        _averageCost = averageCost;
        _isPrivacyMode = isPrivacyMode;
        _activeRangeKey = string.IsNullOrWhiteSpace(activeRangeKey) ? "3A" : activeRangeKey.Trim().ToUpperInvariant();

        _ma20Full = _fullSeries.Count >= 20 ? MarketAnalyticsHelper.CalculateSimpleMovingAverage(_fullSeries, 20) : [];
        _ma50Full = _fullSeries.Count >= 50 ? MarketAnalyticsHelper.CalculateSimpleMovingAverage(_fullSeries, 50) : [];
        _ema20Full = _fullSeries.Count >= 20 ? MarketAnalyticsHelper.CalculateExponentialMovingAverage(_fullSeries, 20) : [];

        _isCandlestickMode = _hasOhlc && _userPreferredCandlestickMode;

        _viewStart = 0;
        _viewCount = _fullSeries.Count;
        _hoverLocalIndex = -1;
        _cursorPoint = null;

        SyncToolbarUi();
        UpdateOhlcvReadout(FindDefaultDisplayBarIndex());
        RedrawChart();
    }

    internal void UpdateAverageCost(decimal? averageCost)
    {
        if (_averageCost == averageCost)
            return;
        _averageCost = averageCost is > 0m ? averageCost : null;
        RedrawChart();
    }

    internal void DetachEvents()
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        if (_isPanning)
        {
            _isPanning = false;
            PlotContainer.ReleaseMouseCapture();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (IsLoaded)
            RedrawChart();
    }

    private void SyncToolbarUi()
    {
        Tf1GButton.Tag = _activeRangeKey == "1G" ? "Active" : null;
        Tf1HButton.Tag = _activeRangeKey == "1H" ? "Active" : null;
        Tf1AButton.Tag = _activeRangeKey == "1A" ? "Active" : null;
        Tf3AButton.Tag = _activeRangeKey == "3A" ? "Active" : null;
        Tf1YButton.Tag = _activeRangeKey == "1Y" ? "Active" : null;

        CandleModeButton.IsEnabled = _hasOhlc;
        CandleModeButton.Opacity = _hasOhlc ? 1d : 0.45d;
        CandleModeButton.Tag = _isCandlestickMode && _hasOhlc ? "Active" : null;
        AreaModeButton.Tag = !_isCandlestickMode || !_hasOhlc ? "Active" : null;

        Ma20Button.Tag = _showMa20 ? "Active" : null;
        Ma50Button.Tag = _showMa50 ? "Active" : null;
        Ema20Button.Tag = _showEma20 ? "Active" : null;
        VolumeToggleButton.Tag = _showVolume ? "Active" : null;
        Ma20Dot.Opacity = _showMa20 ? 1d : 0.4d;
        Ma50Dot.Opacity = _showMa50 ? 1d : 0.4d;
        Ema20Dot.Opacity = _showEma20 ? 1d : 0.4d;
        VolumeDot.Opacity = _showVolume ? 1d : 0.4d;

        var hasAnyVolume = _fullSeries.Any(p => p.Volume is > 0m);
        VolumeToggleButton.Visibility = hasAnyVolume ? Visibility.Visible : Visibility.Collapsed;
        ReadoutVolumeLabel.Visibility = hasAnyVolume ? Visibility.Visible : Visibility.Collapsed;
        ReadoutVolumeText.Visibility = hasAnyVolume ? Visibility.Visible : Visibility.Collapsed;

        var canZoom = _fullSeries.Count >= 8;
        ZoomInButton.IsEnabled = canZoom && _viewCount > Math.Min(_fullSeries.Count, 10);
        ZoomOutButton.IsEnabled = canZoom && _viewCount < _fullSeries.Count;
    }

    private void TimeframeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string key })
        {
            _activeRangeKey = key;
            SyncToolbarUi();
            TimeframeRequested?.Invoke(this, key);
        }
    }

    private void CandleMode_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasOhlc) return;
        _userPreferredCandlestickMode = true;
        _isCandlestickMode = true;
        SyncToolbarUi();
        RedrawChart();
    }

    private void AreaMode_Click(object sender, RoutedEventArgs e)
    {
        _userPreferredCandlestickMode = false;
        _isCandlestickMode = false;
        SyncToolbarUi();
        RedrawChart();
    }

    private void Ma20Toggle_Click(object sender, RoutedEventArgs e)
    {
        _showMa20 = !_showMa20;
        SyncToolbarUi();
        RedrawChart();
    }

    private void Ma50Toggle_Click(object sender, RoutedEventArgs e)
    {
        _showMa50 = !_showMa50;
        SyncToolbarUi();
        RedrawChart();
    }

    private void Ema20Toggle_Click(object sender, RoutedEventArgs e)
    {
        _showEma20 = !_showEma20;
        SyncToolbarUi();
        RedrawChart();
    }

    private void VolumeToggle_Click(object sender, RoutedEventArgs e)
    {
        _showVolume = !_showVolume;
        SyncToolbarUi();
        RedrawChart();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ApplyZoomFactor(0.75d, 0.5d);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ApplyZoomFactor(1.33d, 0.5d);

    private void ApplyZoomFactor(double factor, double anchorRatio)
    {
        if (_fullSeries.Count < 8)
            return;

        var minVisible = Math.Min(_fullSeries.Count, 10);
        var currentCount = _viewCount <= 0 ? _fullSeries.Count : _viewCount;
        var nextCount = Math.Clamp((int)Math.Round(currentCount * factor), minVisible, _fullSeries.Count);
        if (nextCount == currentCount)
            return;

        var anchorIndex = _viewStart + anchorRatio * currentCount;
        var nextStart = (int)Math.Round(anchorIndex - anchorRatio * nextCount);
        _viewStart = Math.Clamp(nextStart, 0, Math.Max(0, _fullSeries.Count - nextCount));
        _viewCount = nextCount;
        SyncToolbarUi();
        RedrawChart();
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e) => ResetZoom();

    private void ResetZoom()
    {
        _viewStart = 0;
        _viewCount = _fullSeries.Count;
        _hoverLocalIndex = -1;
        _cursorPoint = null;
        SyncToolbarUi();
        UpdateOhlcvReadout(FindDefaultDisplayBarIndex());
        RedrawChart();
    }

    private void PlotContainer_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawChart();

    private void PlotContainer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_fullSeries.Count < 8)
            return;

        e.Handled = true;
        var pos = e.GetPosition(PlotContainer);
        var layout = ComputeLayout();
        if (layout.PlotWidth <= 0d)
            return;

        var cursorRatio = Math.Clamp((pos.X - layout.PlotLeft) / layout.PlotWidth, 0d, 1d);
        ApplyZoomFactor(e.Delta > 0 ? 0.8d : 1.25d, cursorRatio);
    }

    private void PlotContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastClickUtc).TotalMilliseconds <= 320d)
        {
            _lastClickUtc = DateTime.MinValue;
            ResetZoom();
            return;
        }
        _lastClickUtc = now;

        if (_fullSeries.Count > _viewCount && _viewCount > 0)
        {
            _isPanning = true;
            _panStartPoint = e.GetPosition(PlotContainer);
            _panStartViewStart = _viewStart;
            PlotContainer.CaptureMouse();
        }
    }

    private void PlotContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            PlotContainer.ReleaseMouseCapture();
        }
    }

    private void PlotContainer_MouseMove(object sender, MouseEventArgs e)
    {
        if (_fullSeries.Count < 2)
            return;

        var pos = e.GetPosition(PlotContainer);
        var layout = ComputeLayout();

        if (_isPanning && _viewCount > 0 && layout.PlotWidth > 0d)
        {
            var dx = pos.X - _panStartPoint.X;
            var slotWidth = layout.PlotWidth / Math.Max(1, _viewCount);
            var deltaBars = (int)Math.Round(-dx / Math.Max(2d, slotWidth));
            _viewStart = Math.Clamp(_panStartViewStart + deltaBars, 0, Math.Max(0, _fullSeries.Count - _viewCount));
            RedrawChart();
            return;
        }

        if (pos.X < layout.PlotLeft || pos.X > layout.PlotLeft + layout.PlotWidth
            || pos.Y < layout.PriceTop || pos.Y > layout.PriceBottom + layout.VolumeBandHeight + 8d)
        {
            if (_hoverLocalIndex != -1)
            {
                _hoverLocalIndex = -1;
                _cursorPoint = null;
                UpdateOhlcvReadout(FindDefaultDisplayBarIndex());
                RedrawChart();
            }
            return;
        }

        var visibleCount = Math.Clamp(_viewCount, 1, _fullSeries.Count - _viewStart);
        var slotW = layout.PlotWidth / Math.Max(1, visibleCount);
        var localIdx = Math.Clamp((int)((pos.X - layout.PlotLeft) / Math.Max(1d, slotW)), 0, visibleCount - 1);
        _hoverLocalIndex = localIdx;
        _cursorPoint = pos;
        UpdateOhlcvReadout(_viewStart + localIdx);
        RedrawChart();
    }

    private void PlotContainer_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            PlotContainer.ReleaseMouseCapture();
        }

        if (_hoverLocalIndex != -1 || _cursorPoint.HasValue)
        {
            _hoverLocalIndex = -1;
            _cursorPoint = null;
            UpdateOhlcvReadout(FindDefaultDisplayBarIndex());
            RedrawChart();
        }
    }

    private int FindDefaultDisplayBarIndex()
    {
        if (_fullSeries.Count == 0)
            return -1;

        var last = _fullSeries[^1];
        var isFlatOrEmpty = last.EffectiveOpen == last.ClosePrice
            && last.EffectiveHigh == last.ClosePrice
            && last.EffectiveLow == last.ClosePrice
            && last.Volume is null or <= 0m;
        if (!isFlatOrEmpty)
            return _fullSeries.Count - 1;

        for (var i = _fullSeries.Count - 2; i >= 0; i--)
        {
            var bar = _fullSeries[i];
            var hasRange = bar.EffectiveHigh != bar.EffectiveLow || bar.EffectiveOpen != bar.ClosePrice;
            if (hasRange || bar.Volume is > 0m)
                return i;
        }

        return _fullSeries.Count - 1;
    }

    private void UpdateOhlcvReadout(int fullIndex)
    {
        if (fullIndex < 0 || fullIndex >= _fullSeries.Count)
        {
            ReadoutDateText.Text = "—";
            ReadoutOpenText.Text = "—";
            ReadoutHighText.Text = "—";
            ReadoutLowText.Text = "—";
            ReadoutCloseText.Text = "—";
            ReadoutChangeText.Text = string.Empty;
            ReadoutVolumeText.Text = "—";
            return;
        }

        var bar = _fullSeries[fullIndex];
        ReadoutDateText.Text = _isIntraday
            ? bar.Date.ToString("dd MMM HH:mm", Tr)
            : bar.Date.ToString("dd MMM yyyy", Tr);

        if (_isPrivacyMode)
        {
            ReadoutOpenText.Text = "•••";
            ReadoutHighText.Text = "•••";
            ReadoutLowText.Text = "•••";
            ReadoutCloseText.Text = "•••";
            ReadoutChangeText.Text = "";
            ReadoutVolumeText.Text = "•••";
            return;
        }

        var prevClose = fullIndex > 0 ? _fullSeries[fullIndex - 1].ClosePrice : bar.EffectiveOpen;
        var pct = prevClose > 0m ? ((bar.ClosePrice - prevClose) / prevClose) * 100m : 0m;
        var isUp = bar.ClosePrice >= bar.EffectiveOpen;

        ReadoutOpenText.Text = FormatPrice(bar.EffectiveOpen);
        ReadoutHighText.Text = FormatPrice(bar.EffectiveHigh);
        ReadoutLowText.Text = FormatPrice(bar.EffectiveLow);
        ReadoutCloseText.Text = FormatPrice(bar.ClosePrice);
        ReadoutCloseText.Foreground = GetThemeBrush(isUp ? "Theme.Income" : "Theme.Expense");

        var pctSign = pct > 0m ? "+" : string.Empty;
        ReadoutChangeText.Text = $"{pctSign}{pct:0.##}%";
        ReadoutChangeText.Foreground = GetThemeBrush(pct >= 0m ? "Theme.Income" : "Theme.Expense");

        ReadoutVolumeText.Text = bar.Volume is > 0m ? FormatCompactVolume(bar.Volume.Value) : "—";
    }

    private void RedrawChart()
    {
        var layout = ComputeLayout();
        if (layout.Width < 60d || layout.Height < 60d)
            return;

        if (_fullSeries.Count < 2)
        {
            EmptyStateText.Visibility = _isLoading ? Visibility.Collapsed : Visibility.Visible;
            _visualHost.Clear();
            return;
        }

        EmptyStateText.Visibility = Visibility.Collapsed;

        var start = Math.Clamp(_viewStart, 0, Math.Max(0, _fullSeries.Count - 2));
        var count = Math.Clamp(_viewCount <= 0 ? _fullSeries.Count : _viewCount, 2, _fullSeries.Count - start);

        var slice = new List<MarketPricePoint>(count);
        for (var i = 0; i < count; i++)
            slice.Add(_fullSeries[start + i]);

        var hasAnyVolume = _showVolume && slice.Any(p => p.Volume is > 0m);
        var priceTop = layout.PriceTop;
        var priceBottom = hasAnyVolume ? layout.PriceBottom : layout.TotalPlotBottom;
        var priceHeight = Math.Max(40d, priceBottom - priceTop);

        decimal minPrice = slice.Min(p => p.EffectiveLow);
        decimal maxPrice = slice.Max(p => p.EffectiveHigh);

        // Track min/max indices in visible slice for high/low callout tags
        var highIdx = 0;
        var lowIdx = 0;
        for (var i = 1; i < slice.Count; i++)
        {
            if (slice[i].EffectiveHigh > slice[highIdx].EffectiveHigh) highIdx = i;
            if (slice[i].EffectiveLow < slice[lowIdx].EffectiveLow) lowIdx = i;
        }

        var includeAvgCost = _averageCost is > 0m
            && _averageCost.Value >= minPrice * 0.65m
            && _averageCost.Value <= maxPrice * 1.45m;
        if (includeAvgCost && _averageCost.HasValue)
        {
            minPrice = Math.Min(minPrice, _averageCost.Value);
            maxPrice = Math.Max(maxPrice, _averageCost.Value);
        }

        if (minPrice == maxPrice)
        {
            minPrice = Math.Max(0.0001m, minPrice * 0.95m);
            maxPrice *= 1.05m;
        }
        else
        {
            var pad = (maxPrice - minPrice) * 0.08m;
            minPrice = Math.Max(0.0001m, minPrice - pad);
            maxPrice += pad;
        }

        var span = (double)(maxPrice - minPrice);
        if (span <= 0d) span = 1d;

        double PriceToY(decimal price) =>
            priceTop + priceHeight - ((double)(price - minPrice) / span) * priceHeight;

        var incomeBrush = GetThemeBrush("Theme.Income");
        var expenseBrush = GetThemeBrush("Theme.Expense");
        var gridBrush = GetThemeBrush("Theme.ChartGrid");
        var mutedBrush = GetThemeBrush("Theme.TextMuted");
        var secondaryBrush = GetThemeBrush("Theme.TextSecondary");
        var surfaceBrush = GetThemeBrush("Theme.SurfacePrimary");
        var warningBrush = GetThemeBrush("Theme.Warning");
        var tooltipBgBrush = GetThemeBrush("Theme.ToolTipBg");
        var tooltipBorderBrush = GetThemeBrush("Theme.ToolTipBorder");
        var tooltipFgBrush = GetThemeBrush("Theme.ToolTipFg");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        using var dc = _visualHost.OpenRenderContext();

        // Transparent hit surface
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, layout.Width, layout.Height));

        // 1. Horizontal gridlines + Right price axis labels (right-aligned, pill collision avoided)
        var lastCloseY = Math.Clamp(PriceToY(slice[^1].ClosePrice), priceTop + 8d, priceBottom - 8d);
        var costAxisY = includeAvgCost && _averageCost is > 0m
            ? Math.Clamp(PriceToY(_averageCost.Value), priceTop + 8d, priceBottom - 8d)
            : (double?)null;
        var hoverAxisY = _hoverLocalIndex >= 0 && _hoverLocalIndex < slice.Count && _cursorPoint is { } hoverPt
            ? Math.Clamp(hoverPt.Y, priceTop + 8d, priceBottom - 8d)
            : (double?)null;

        var gridPen = new Pen(gridBrush, 1) { DashStyle = new DashStyle([3, 4], 0) };
        gridPen.Freeze();
        for (var t = 0; t <= 4; t++)
        {
            var y = Math.Round(priceTop + priceHeight * t / 4d) + 0.5d;
            var val = maxPrice - (maxPrice - minPrice) * t / 4m;
            dc.DrawLine(gridPen, new Point(layout.PlotLeft, y), new Point(layout.PlotRight, y));

            var collides = Math.Abs(y - lastCloseY) < 15d
                || (costAxisY.HasValue && Math.Abs(y - costAxisY.Value) < 15d)
                || (hoverAxisY.HasValue && Math.Abs(y - hoverAxisY.Value) < 15d);
            if (!collides)
            {
                var labelText = _isPrivacyMode ? "•••" : FormatPrice(val);
                var ft = CreateFormattedText(labelText, 9.5, mutedBrush, FontWeights.Normal, dpi);
                var rx = Math.Max(layout.PlotRight + 4d, layout.Width - 4d - ft.Width);
                dc.DrawText(ft, new Point(rx, y - ft.Height / 2d));
            }
        }

        // Subtle separator between price & volume zones + right axis line
        var axisBorderPen = new Pen(gridBrush, 1);
        axisBorderPen.Freeze();
        dc.DrawLine(axisBorderPen, new Point(layout.PlotRight + 0.5d, priceTop), new Point(layout.PlotRight + 0.5d, layout.TotalPlotBottom));
        dc.DrawLine(axisBorderPen, new Point(layout.PlotLeft, layout.TotalPlotBottom + 0.5d), new Point(layout.PlotRight, layout.TotalPlotBottom + 0.5d));
        if (hasAnyVolume)
            dc.DrawLine(axisBorderPen, new Point(layout.PlotLeft, layout.VolumeTop - 3d), new Point(layout.PlotRight, layout.VolumeTop - 3d));

        var slotW = layout.PlotWidth / Math.Max(1, count);

        // 1b. Vertical gridlines + Non-overlapping Bottom X-Axis Labels
        var desiredTicks = Math.Clamp((int)(layout.PlotWidth / 95d), 3, 6);
        var xTicks = Math.Min(desiredTicks, slice.Count);
        var vertGridPen = new Pen(gridBrush, 1) { DashStyle = new DashStyle([2, 5], 0) };
        vertGridPen.Freeze();
        var lastLabelRight = double.NegativeInfinity;
        for (var s = 0; s < xTicks; s++)
        {
            var idx = xTicks == 1 ? 0 : (int)Math.Round((double)s * (slice.Count - 1) / (xTicks - 1));
            var x = Math.Round(layout.PlotLeft + slotW * (idx + 0.5d)) + 0.5d;
            var txt = _isIntraday ? slice[idx].Date.ToString("HH:mm", Tr) : slice[idx].Date.ToString("dd MMM", Tr);
            var dtFt = CreateFormattedText(txt, 9.5, mutedBrush, FontWeights.Normal, dpi);
            var lx = Math.Clamp(x - dtFt.Width / 2d, layout.PlotLeft, layout.PlotRight - dtFt.Width);
            if (lx >= lastLabelRight + 14d)
            {
                dc.DrawLine(vertGridPen, new Point(x, priceTop), new Point(x, layout.TotalPlotBottom));
                dc.DrawText(dtFt, new Point(lx, layout.TotalPlotBottom + 5d));
                lastLabelRight = lx + dtFt.Width;
            }
        }

        // 2. Volume Histogram (bottom band)
        if (hasAnyVolume)
        {
            var maxVol = slice.Max(p => p.Volume ?? 0m);
            if (maxVol > 0m)
            {
                var incColor = (incomeBrush as SolidColorBrush)?.Color ?? Color.FromRgb(52, 211, 153);
                var expColor = (expenseBrush as SolidColorBrush)?.Color ?? Color.FromRgb(248, 113, 113);
                var incVolBrush = new SolidColorBrush(Color.FromArgb(95, incColor.R, incColor.G, incColor.B));
                var expVolBrush = new SolidColorBrush(Color.FromArgb(95, expColor.R, expColor.G, expColor.B));
                incVolBrush.Freeze();
                expVolBrush.Freeze();

                var barW = Math.Clamp(slotW * 0.65d, 1.5d, 12d);
                for (var i = 0; i < slice.Count; i++)
                {
                    var vol = slice[i].Volume ?? 0m;
                    if (vol <= 0m) continue;
                    var barH = Math.Max(2d, ((double)(vol / maxVol)) * layout.VolumeBandHeight);
                    var centerX = layout.PlotLeft + slotW * (i + 0.5d);
                    var isUp = slice[i].ClosePrice >= slice[i].EffectiveOpen;
                    var rect = new Rect(centerX - barW / 2d, layout.TotalPlotBottom - barH, barW, barH);
                    dc.DrawRectangle(isUp ? incVolBrush : expVolBrush, null, rect);
                }
            }
        }

        // 3. Price Series: Candlestick or Area/Line
        if (_isCandlestickMode && _hasOhlc)
        {
            var bodyW = Math.Clamp(slotW * 0.62d, 2.5d, 14d);
            var incPen = new Pen(incomeBrush, 1.2);
            var expPen = new Pen(expenseBrush, 1.2);
            incPen.Freeze();
            expPen.Freeze();

            for (var i = 0; i < slice.Count; i++)
            {
                var pt = slice[i];
                var centerX = Math.Round(layout.PlotLeft + slotW * (i + 0.5d)) + 0.5d;
                var yHigh = PriceToY(pt.EffectiveHigh);
                var yLow = PriceToY(pt.EffectiveLow);
                var yOpen = PriceToY(pt.EffectiveOpen);
                var yClose = PriceToY(pt.ClosePrice);
                var isUp = pt.ClosePrice >= pt.EffectiveOpen;
                var brush = isUp ? incomeBrush : expenseBrush;
                var pen = isUp ? incPen : expPen;

                dc.DrawLine(pen, new Point(centerX, yHigh), new Point(centerX, yLow));
                var bodyTop = Math.Min(yOpen, yClose);
                var bodyH = Math.Max(1.6d, Math.Abs(yClose - yOpen));
                dc.DrawRectangle(brush, null, new Rect(centerX - bodyW / 2d, bodyTop, bodyW, bodyH));
            }
        }
        else
        {
            var pts = new List<Point>(slice.Count);
            for (var i = 0; i < slice.Count; i++)
            {
                var x = layout.PlotLeft + (slice.Count == 1 ? layout.PlotWidth / 2d : slotW * (i + 0.5d));
                pts.Add(new Point(x, PriceToY(slice[i].ClosePrice)));
            }

            var isGain = slice[^1].ClosePrice >= (_averageCost is > 0m ? _averageCost.Value : slice[0].ClosePrice);
            var curveBrush = isGain ? incomeBrush : expenseBrush;
            var curveColor = (curveBrush as SolidColorBrush)?.Color ?? Color.FromRgb(52, 211, 153);

            var areaGeo = new StreamGeometry();
            using (var ctx = areaGeo.Open())
            {
                ctx.BeginFigure(new Point(pts[0].X, priceBottom), true, true);
                ctx.LineTo(pts[0], false, false);
                ctx.PolyLineTo(pts.Skip(1).ToList(), false, false);
                ctx.LineTo(new Point(pts[^1].X, priceBottom), false, false);
            }
            areaGeo.Freeze();

            var fill = new LinearGradientBrush(
                Color.FromArgb(48, curveColor.R, curveColor.G, curveColor.B),
                Color.FromArgb(0, curveColor.R, curveColor.G, curveColor.B),
                new Point(0, 0),
                new Point(0, 1));
            fill.Freeze();
            dc.DrawGeometry(fill, null, areaGeo);

            var lineGeo = new StreamGeometry();
            using (var ctx = lineGeo.Open())
            {
                ctx.BeginFigure(pts[0], false, false);
                ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
            }
            lineGeo.Freeze();
            var linePen = new Pen(curveBrush, 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            linePen.Freeze();
            dc.DrawGeometry(null, linePen, lineGeo);
        }

        // 4. MA20, MA50 & EMA20 Overlay Lines
        if (_showMa20 && _ma20Full.Count == _fullSeries.Count)
            DrawMovingAverageLine(dc, _ma20Full, start, count, layout.PlotLeft, slotW, PriceToY, Color.FromRgb(245, 158, 11));
        if (_showMa50 && _ma50Full.Count == _fullSeries.Count)
            DrawMovingAverageLine(dc, _ma50Full, start, count, layout.PlotLeft, slotW, PriceToY, Color.FromRgb(96, 165, 250));
        if (_showEma20 && _ema20Full.Count == _fullSeries.Count)
            DrawMovingAverageLine(dc, _ema20Full, start, count, layout.PlotLeft, slotW, PriceToY, Color.FromRgb(192, 132, 252));

        // 5. High / Low Subtle Callouts (when not privacy masked)
        if (!_isPrivacyMode)
        {
            var hiPt = slice[highIdx];
            var hiX = layout.PlotLeft + slotW * (highIdx + 0.5d);
            var hiY = PriceToY(hiPt.EffectiveHigh);
            var hiFt = CreateFormattedText(FormatPrice(hiPt.EffectiveHigh), 9, incomeBrush, FontWeights.SemiBold, dpi);
            dc.DrawText(hiFt, new Point(Math.Clamp(hiX - hiFt.Width / 2d, layout.PlotLeft + 2d, layout.PlotRight - hiFt.Width - 2d), Math.Max(2d, hiY - hiFt.Height - 2d)));

            var loPt = slice[lowIdx];
            var loX = layout.PlotLeft + slotW * (lowIdx + 0.5d);
            var loY = PriceToY(loPt.EffectiveLow);
            var loFt = CreateFormattedText(FormatPrice(loPt.EffectiveLow), 9, expenseBrush, FontWeights.SemiBold, dpi);
            dc.DrawText(loFt, new Point(Math.Clamp(loX - loFt.Width / 2d, layout.PlotLeft + 2d, layout.PlotRight - loFt.Width - 2d), Math.Min(priceBottom - loFt.Height - 1d, loY + 2d)));
        }

        // 6. Portfolio Average Cost Reference Line + Right Axis Pill
        if (includeAvgCost && _averageCost is > 0m)
        {
            var costY = Math.Round(PriceToY(_averageCost.Value)) + 0.5d;
            var costPen = new Pen(warningBrush, 1.2) { DashStyle = new DashStyle([4, 3], 0) };
            costPen.Freeze();
            dc.DrawLine(costPen, new Point(layout.PlotLeft, costY), new Point(layout.PlotRight, costY));

            var costText = _isPrivacyMode ? "Alış Maliyetin" : $"Alış Maliyetin · {FormatPrice(_averageCost.Value)}";
            var costFt = CreateFormattedText(costText, 9, warningBrush, FontWeights.SemiBold, dpi);
            var badgeRect = new Rect(layout.PlotLeft + 4d, Math.Max(2d, costY - costFt.Height - 4d), costFt.Width + 10d, costFt.Height + 3d);
            dc.DrawRoundedRectangle(surfaceBrush, costPen, badgeRect, 3, 3);
            dc.DrawText(costFt, new Point(badgeRect.Left + 5d, badgeRect.Top + 1.5d));

            // Right axis price pill (avoid overlapping last close pill)
            var pillCostY = Math.Clamp(costY, priceTop + 9d, priceBottom - 9d);
            if (Math.Abs(pillCostY - lastCloseY) < 19d)
                pillCostY = pillCostY >= lastCloseY
                    ? Math.Min(priceBottom - 9d, lastCloseY + 19d)
                    : Math.Max(priceTop + 9d, lastCloseY - 19d);
            var costAxisStr = _isPrivacyMode ? "•••" : FormatPrice(_averageCost.Value);
            var costAxisFt = CreateFormattedText(costAxisStr, 9, warningBrush, FontWeights.SemiBold, dpi);
            var costAxisRect = new Rect(layout.PlotRight + 3d, pillCostY - 9d, Math.Max(64d, layout.AxisWidth - 6d), 18d);
            dc.DrawRoundedRectangle(surfaceBrush, costPen, costAxisRect, 4, 4);
            var cxCostText = Math.Max(costAxisRect.Left + 3d, costAxisRect.Right - 4d - costAxisFt.Width);
            dc.DrawText(costAxisFt, new Point(cxCostText, costAxisRect.Top + (18d - costAxisFt.Height) / 2d));
        }

        // 7. Right Axis Current Price Pill
        var lastBar = slice[^1];
        var lastY = Math.Clamp(PriceToY(lastBar.ClosePrice), priceTop + 9d, priceBottom - 9d);
        var lastPillBrush = lastBar.ClosePrice >= lastBar.EffectiveOpen ? incomeBrush : expenseBrush;
        var lastLinePen = new Pen(lastPillBrush, 1) { DashStyle = new DashStyle([2, 3], 0) };
        lastLinePen.Freeze();
        dc.DrawLine(lastLinePen, new Point(layout.PlotLeft, lastY), new Point(layout.PlotRight, lastY));

        var lastPriceStr = _isPrivacyMode ? "•••" : FormatPrice(lastBar.ClosePrice);
        var lastFt = CreateFormattedText(lastPriceStr, 9.5, Brushes.White, FontWeights.Bold, dpi);
        var pillRect = new Rect(layout.PlotRight + 3d, lastY - 9d, Math.Max(64d, layout.AxisWidth - 6d), 18d);
        dc.DrawRoundedRectangle(lastPillBrush, null, pillRect, 4, 4);
        var lxLast = Math.Max(pillRect.Left + 3d, pillRect.Right - 4d - lastFt.Width);
        dc.DrawText(lastFt, new Point(lxLast, pillRect.Top + (18d - lastFt.Height) / 2d));

        // 8. Crosshair, Bottom Time Pill, Right Price Pill & Floating OHLCV Tooltip
        if (_hoverLocalIndex >= 0 && _hoverLocalIndex < slice.Count && _cursorPoint is { } curPt)
        {
            var hovered = slice[_hoverLocalIndex];
            var cx = Math.Round(layout.PlotLeft + slotW * (_hoverLocalIndex + 0.5d)) + 0.5d;
            var cy = Math.Clamp(curPt.Y, priceTop, priceBottom);
            var crossPen = new Pen(secondaryBrush, 1) { DashStyle = new DashStyle([3, 3], 0) };
            crossPen.Freeze();

            dc.DrawLine(crossPen, new Point(cx, priceTop), new Point(cx, layout.TotalPlotBottom));
            dc.DrawLine(crossPen, new Point(layout.PlotLeft, cy), new Point(layout.PlotRight, cy));

            if (!_isCandlestickMode || !_hasOhlc)
            {
                var dotY = PriceToY(hovered.ClosePrice);
                var dotPen = new Pen(surfaceBrush, 1.5);
                dotPen.Freeze();
                dc.DrawEllipse(incomeBrush, dotPen, new Point(cx, dotY), 4d, 4d);
            }

            var tipPen = new Pen(tooltipBorderBrush, 1);
            tipPen.Freeze();

            // Bottom X-axis date pill
            var hoverDateStr = _isIntraday ? hovered.Date.ToString("dd.MM HH:mm", Tr) : hovered.Date.ToString("dd MMM yyyy", Tr);
            var dtPillFt = CreateFormattedText(hoverDateStr, 9, tooltipFgBrush, FontWeights.SemiBold, dpi);
            var dtPillW = dtPillFt.Width + 12d;
            var dtPillX = Math.Clamp(cx - dtPillW / 2d, layout.PlotLeft, layout.PlotRight - dtPillW);
            var dtPillRect = new Rect(dtPillX, layout.TotalPlotBottom + 2d, dtPillW, 18d);
            dc.DrawRoundedRectangle(tooltipBgBrush, tipPen, dtPillRect, 4, 4);
            dc.DrawText(dtPillFt, new Point(dtPillRect.Left + 6d, dtPillRect.Top + (18d - dtPillFt.Height) / 2d));

            // Right axis cursor Y pill
            var ratio = Math.Clamp((priceBottom - cy) / priceHeight, 0d, 1d);
            var cursorPrice = minPrice + (decimal)ratio * (maxPrice - minPrice);
            var cursorStr = _isPrivacyMode ? "•••" : FormatPrice(cursorPrice);
            var curFt = CreateFormattedText(cursorStr, 9.5, tooltipFgBrush, FontWeights.SemiBold, dpi);
            var curRect = new Rect(layout.PlotRight + 3d, Math.Clamp(cy - 9d, priceTop, priceBottom - 18d), Math.Max(64d, layout.AxisWidth - 6d), 18d);
            dc.DrawRoundedRectangle(tooltipBgBrush, tipPen, curRect, 4, 4);
            var cxCursor = Math.Max(curRect.Left + 3d, curRect.Right - 4d - curFt.Width);
            dc.DrawText(curFt, new Point(cxCursor, curRect.Top + (18d - curFt.Height) / 2d));

            // Semi-matte Floating OHLCV Card
            var prevForPct = _viewStart + _hoverLocalIndex > 0
                ? _fullSeries[_viewStart + _hoverLocalIndex - 1].ClosePrice
                : hovered.EffectiveOpen;
            var hoverPct = prevForPct > 0m ? ((hovered.ClosePrice - prevForPct) / prevForPct) * 100m : 0m;
            var hoverSign = hoverPct > 0m ? "+" : string.Empty;
            var oStr = _isPrivacyMode ? "•••" : FormatPrice(hovered.EffectiveOpen);
            var hStr = _isPrivacyMode ? "•••" : FormatPrice(hovered.EffectiveHigh);
            var lStr = _isPrivacyMode ? "•••" : FormatPrice(hovered.EffectiveLow);
            var cStr = _isPrivacyMode ? "•••" : FormatPrice(hovered.ClosePrice);
            var vStr = _isPrivacyMode ? "•••" : (hovered.Volume is > 0m ? FormatCompactVolume(hovered.Volume.Value) : "—");

            var lblOpen = (TryFindResource("Str.ProChart.Open")?.ToString() ?? "Açılış:").TrimEnd(':');
            var lblHigh = (TryFindResource("Str.ProChart.High")?.ToString() ?? "Yüksek:").TrimEnd(':');
            var lblLow = (TryFindResource("Str.ProChart.Low")?.ToString() ?? "Düşük:").TrimEnd(':');
            var lblClose = (TryFindResource("Str.ProChart.Close")?.ToString() ?? "Kapanış:").TrimEnd(':');
            var lblVol = TryFindResource("Str.ProChart.Vol")?.ToString() ?? "Hacim:";

            var line1 = CreateFormattedText(hoverDateStr, 9.5, secondaryBrush, FontWeights.SemiBold, dpi);
            var line2 = CreateFormattedText($"{lblOpen}: {oStr}  ·  {lblHigh}: {hStr}", 9.5, tooltipFgBrush, FontWeights.Normal, dpi);
            var line3 = CreateFormattedText($"{lblLow}: {lStr}  ·  {lblClose}: {cStr} ({hoverSign}{hoverPct:0.##}%)", 9.5, hovered.ClosePrice >= hovered.EffectiveOpen ? incomeBrush : expenseBrush, FontWeights.SemiBold, dpi);
            var line4 = hovered.Volume is > 0m
                ? CreateFormattedText($"{lblVol} {vStr}", 9, mutedBrush, FontWeights.Normal, dpi)
                : null;

            var cardW = Math.Max(Math.Max(line1.Width, line2.Width), Math.Max(line3.Width, line4?.Width ?? 0d)) + 18d;
            var cardH = line4 is not null ? 68d : 54d;
            if (layout.PlotWidth > cardW + 30d && priceHeight > cardH + 16d)
            {
                var cardX = cx + 14d + cardW <= layout.PlotRight
                    ? cx + 14d
                    : Math.Max(layout.PlotLeft + 4d, cx - cardW - 14d);
                var cardY = Math.Clamp(cy - cardH / 2d, priceTop + 6d, priceBottom - cardH - 6d);
                var cardBgColor = (tooltipBgBrush as SolidColorBrush)?.Color ?? Color.FromRgb(24, 27, 34);
                var semiMatte = new SolidColorBrush(Color.FromArgb(236, cardBgColor.R, cardBgColor.G, cardBgColor.B));
                semiMatte.Freeze();
                var cardRect = new Rect(cardX, cardY, cardW, cardH);
                dc.DrawRoundedRectangle(semiMatte, tipPen, cardRect, 6, 6);
                dc.DrawText(line1, new Point(cardX + 9d, cardY + 6d));
                dc.DrawText(line2, new Point(cardX + 9d, cardY + 21d));
                dc.DrawText(line3, new Point(cardX + 9d, cardY + 35d));
                if (line4 is not null)
                    dc.DrawText(line4, new Point(cardX + 9d, cardY + 50d));
            }
        }
    }

    private static void DrawMovingAverageLine(
        DrawingContext dc,
        IReadOnlyList<decimal?> maFull,
        int start,
        int count,
        double plotLeft,
        double slotW,
        Func<decimal, double> priceToY,
        Color color)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var started = false;
            for (var i = 0; i < count; i++)
            {
                var val = maFull[start + i];
                if (!val.HasValue) continue;
                var pt = new Point(plotLeft + slotW * (i + 0.5d), priceToY(val.Value));
                if (!started)
                {
                    ctx.BeginFigure(pt, false, false);
                    started = true;
                }
                else
                {
                    ctx.LineTo(pt, true, true);
                }
            }
        }
        geo.Freeze();
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 1.25) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private ChartLayout ComputeLayout()
    {
        var w = PlotContainer.ActualWidth > 80d ? PlotContainer.ActualWidth : 440d;
        var h = PlotContainer.ActualHeight > 80d ? PlotContainer.ActualHeight : 260d;
        const double axisW = 80d;
        const double plotLeft = 6d;
        const double top = 12d;
        const double bottomAxisH = 24d;
        var plotRight = Math.Max(plotLeft + 40d, w - axisW);
        var totalBottom = Math.Max(top + 60d, h - bottomAxisH);
        var totalH = totalBottom - top;
        var volumeBandH = Math.Max(26d, Math.Round(totalH * 0.18d));
        var priceBottom = Math.Max(top + 45d, Math.Round(top + totalH * 0.78d));
        return new ChartLayout(w, h, axisW, plotLeft, plotRight, plotRight - plotLeft, top, priceBottom, totalBottom - volumeBandH, totalBottom, volumeBandH);
    }

    private Brush GetThemeBrush(string key)
        => TryFindResource(key) as Brush ?? Brushes.Gray;

    private static FormattedText CreateFormattedText(string text, double size, Brush brush, FontWeight weight, double dpi)
        => new(
            text,
            Tr,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size,
            brush,
            dpi);

    private string FormatPrice(decimal value)
    {
        var decimals = value is > 0m and < 1m ? 6 : value is > 0m and < 10m ? 4 : 2;
        var fmt = "N" + decimals.ToString(CultureInfo.InvariantCulture);
        return _currencyCode switch
        {
            "TRY" => value.ToString(fmt, Tr) + " ₺",
            "USD" => "$" + value.ToString(fmt, Tr),
            "EUR" => "€" + value.ToString(fmt, Tr),
            _ => $"{value.ToString(fmt, Tr)} {_currencyCode}"
        };
    }

    private static string FormatCompactVolume(decimal volume) => volume switch
    {
        >= 1_000_000_000m => $"{(volume / 1_000_000_000m):0.##}B",
        >= 1_000_000m => $"{(volume / 1_000_000m):0.##}M",
        >= 1_000m => $"{(volume / 1_000m):0.#}K",
        _ => volume.ToString("N0", Tr)
    };

    private readonly record struct ChartLayout(
        double Width,
        double Height,
        double AxisWidth,
        double PlotLeft,
        double PlotRight,
        double PlotWidth,
        double PriceTop,
        double PriceBottom,
        double VolumeTop,
        double TotalPlotBottom,
        double VolumeBandHeight);

    private sealed class ChartVisualHost : FrameworkElement
    {
        private readonly DrawingVisual _visual = new();

        public ChartVisualHost()
        {
            AddVisualChild(_visual);
            IsHitTestVisible = false;
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index)
            => index == 0 ? _visual : throw new ArgumentOutOfRangeException(nameof(index));

        public DrawingContext OpenRenderContext() => _visual.RenderOpen();

        public void Clear()
        {
            using var dc = _visual.RenderOpen();
        }
    }
}
