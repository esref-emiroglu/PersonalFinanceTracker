using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PersonalFinanceTracker.Wpf;

internal sealed record DonutSliceAnimationInfo(
    double ArcLengthPx,
    double StrokeThickness,
    double StartFraction,
    double SweepFraction);

internal readonly record struct CountUpToken(
    string Prefix,
    string Suffix,
    decimal TargetValue,
    int DecimalPlaces,
    CultureInfo FormatCulture,
    bool HasGrouping,
    bool IncludePlusSign,
    bool SignBeforePrefix,
    string OriginalText);

/// <summary>
/// Hardware-accelerated 60 FPS WPF micro-animations (zero BlurEffect).
/// Automatically skips animations during screenshot capture or headless test runs.
/// </summary>
internal static class MotionHelper
{
    private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly bool IsTestHostProcess = DetectTestHostProcess();

    private static readonly List<CountUpSession> ActiveCountUps = [];
    private static readonly Dictionary<int, List<WeakReference<UIElement>>> ActiveAnimatedByRoot = [];

    internal static bool? ForceAnimationsForTest { get; set; }
    internal static long TabEntrancePlayCount { get; private set; }
    internal static string? LastAnimatedTabName { get; private set; }
    internal static int ActiveCountUpCount => ActiveCountUps.Count;

    internal static bool ShouldSkipAnimations =>
        ForceAnimationsForTest.HasValue
            ? !ForceAnimationsForTest.Value
            : Application.Current is null
              || IsTestHostProcess
              || string.Equals(Environment.GetEnvironmentVariable("PFT_CAPTURE_SHOWCASE"), "1", StringComparison.Ordinal)
              || string.Equals(Environment.GetEnvironmentVariable("PFT_CAPTURE_LIGHT_SHOWCASE"), "1", StringComparison.Ordinal);

    private static bool DetectTestHostProcess()
    {
        try
        {
            var name = Process.GetCurrentProcess().ProcessName;
            return name.Contains("testhost", StringComparison.OrdinalIgnoreCase)
                || name.Contains("vstest", StringComparison.OrdinalIgnoreCase)
                || name.Contains("xunit", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    #region Attached Properties

    public static readonly DependencyProperty EnableCardHoverLiftProperty =
        DependencyProperty.RegisterAttached(
            "EnableCardHoverLift",
            typeof(bool),
            typeof(MotionHelper),
            new PropertyMetadata(false, OnEnableCardHoverLiftChanged));

    public static bool GetEnableCardHoverLift(DependencyObject obj) => (bool)obj.GetValue(EnableCardHoverLiftProperty);
    public static void SetEnableCardHoverLift(DependencyObject obj, bool value) => obj.SetValue(EnableCardHoverLiftProperty, value);

    private static void OnEnableCardHoverLiftChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border)
            return;

        border.MouseEnter -= Card_MouseEnter;
        border.MouseLeave -= Card_MouseLeave;

        if (e.NewValue is true)
        {
            border.MouseEnter += Card_MouseEnter;
            border.MouseLeave += Card_MouseLeave;
        }
    }

    private static void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not Border border || ShouldSkipAnimations)
            return;

        var (_, translate) = EnsureMotionTransforms(border);
        var lift = new DoubleAnimation(-3d, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        translate.BeginAnimation(TranslateTransform.YProperty, lift);
    }

    private static void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not Border border || ShouldSkipAnimations)
            return;

        var (_, translate) = EnsureMotionTransforms(border);
        var drop = new DoubleAnimation(0d, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        translate.BeginAnimation(TranslateTransform.YProperty, drop);
    }

    public static readonly DependencyProperty EnableModalEntranceProperty =
        DependencyProperty.RegisterAttached(
            "EnableModalEntrance",
            typeof(bool),
            typeof(MotionHelper),
            new PropertyMetadata(false, OnEnableModalEntranceChanged));

    public static bool GetEnableModalEntrance(DependencyObject obj) => (bool)obj.GetValue(EnableModalEntranceProperty);
    public static void SetEnableModalEntrance(DependencyObject obj, bool value) => obj.SetValue(EnableModalEntranceProperty, value);

    private static void OnEnableModalEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe)
            return;

        fe.Loaded -= Modal_Loaded;
        if (e.NewValue is true)
            fe.Loaded += Modal_Loaded;
    }

    private static void Modal_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe)
            return;

        var (scale, _) = EnsureMotionTransforms(fe);
        if (ShouldSkipAnimations)
        {
            fe.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            fe.Opacity = 1d;
            scale.ScaleX = 1d;
            scale.ScaleY = 1d;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(200);

        fe.Opacity = 0d;
        scale.ScaleX = 0.96d;
        scale.ScaleY = 0.96d;

        fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0d, 1d, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96d, 1d, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96d, 1d, duration) { EasingFunction = ease });
    }

    public static readonly DependencyProperty EnableProgressRevealProperty =
        DependencyProperty.RegisterAttached(
            "EnableProgressReveal",
            typeof(bool),
            typeof(MotionHelper),
            new PropertyMetadata(false, OnEnableProgressRevealChanged));

    public static bool GetEnableProgressReveal(DependencyObject obj) => (bool)obj.GetValue(EnableProgressRevealProperty);
    public static void SetEnableProgressReveal(DependencyObject obj, bool value) => obj.SetValue(EnableProgressRevealProperty, value);

    private static void OnEnableProgressRevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ProgressBar pb)
            return;

        pb.Loaded -= ProgressBar_Loaded;
        if (e.NewValue is true)
            pb.Loaded += ProgressBar_Loaded;
    }

    private static void ProgressBar_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ProgressBar pb || ShouldSkipAnimations || pb.IsIndeterminate)
            return;

        AnimateProgressBarIndicator(pb, beginDelayMs: 0, durationMs: 420);
    }

    public static readonly DependencyProperty IsLineChartRevealTargetProperty =
        DependencyProperty.RegisterAttached(
            "IsLineChartRevealTarget",
            typeof(bool),
            typeof(MotionHelper),
            new PropertyMetadata(false));

    public static bool GetIsLineChartRevealTarget(DependencyObject obj) => (bool)obj.GetValue(IsLineChartRevealTargetProperty);
    public static void SetIsLineChartRevealTarget(DependencyObject obj, bool value) => obj.SetValue(IsLineChartRevealTargetProperty, value);

    public static readonly DependencyProperty IsVerticalBarProperty =
        DependencyProperty.RegisterAttached(
            "IsVerticalBar",
            typeof(bool),
            typeof(MotionHelper),
            new PropertyMetadata(false));

    public static bool GetIsVerticalBar(DependencyObject obj) => (bool)obj.GetValue(IsVerticalBarProperty);
    public static void SetIsVerticalBar(DependencyObject obj, bool value) => obj.SetValue(IsVerticalBarProperty, value);

    public static readonly DependencyProperty DonutSliceMetaProperty =
        DependencyProperty.RegisterAttached(
            "DonutSliceMeta",
            typeof(DonutSliceAnimationInfo),
            typeof(MotionHelper),
            new PropertyMetadata(null));

    public static DonutSliceAnimationInfo? GetDonutSliceMeta(DependencyObject obj) => (DonutSliceAnimationInfo?)obj.GetValue(DonutSliceMetaProperty);
    public static void SetDonutSliceMeta(DependencyObject obj, DonutSliceAnimationInfo? value) => obj.SetValue(DonutSliceMetaProperty, value);

    #endregion

    #region Unified Tab Entrance Engine

    internal static void PlayTabEntrance(DependencyObject root, bool isPrivacyModeEnabled, string? tabName = null)
    {
        if (root is null)
            return;

        // Stop all active count-up timers so rapid tab/sub-tab switches never leak a DispatcherTimer
        StopActiveAnimations(root: null);
        TabEntrancePlayCount++;
        LastAnimatedTabName = tabName;

        if (ShouldSkipAnimations)
        {
            SettleVisualTree(root);
            return;
        }

        var rootKey = root.GetHashCode();
        var tracked = new List<WeakReference<UIElement>>();
        ActiveAnimatedByRoot[rootKey] = tracked;

        void Track(UIElement el) => tracked.Add(new WeakReference<UIElement>(el));

        // 1. Tiered Card Cascade (KPI: 55ms stagger | Main: 150ms delay | Lower: 220ms+ delay)
        var (kpiCards, contentCards) = CollectTieredCards(root, maxTotal: 12);
        AnimateTieredCascade(kpiCards, contentCards, Track);

        // 2. Short Card Lists (only plain ItemsControl; never DataGrid/ListBox)
        AnimateShortLists(root, Track);

        // 3. Smooth KPI Numeric Count-Up (STRICTLY disabled in Privacy Mode)
        if (!isPrivacyModeEnabled && kpiCards.Count > 0)
            StartKpiCountUps(root, kpiCards);

        // 4. Clockwise Donut Sweep (520ms CubicEase EaseOut)
        AnimateDonutCanvases(root, Track);

        // 5. Line/Area Chart Reveal (520ms) + Progress Bars (60ms stagger) + Vertical Bars (60ms stagger)
        AnimateChartsAndBars(root, Track);
    }

    internal static void StopActiveAnimations(DependencyObject? root = null)
    {
        // Stop count-up timers and restore exact final texts (without corrupting privacy masks)
        for (var i = ActiveCountUps.Count - 1; i >= 0; i--)
        {
            var session = ActiveCountUps[i];
            if (root is not null && !ReferenceEquals(session.Root, root))
                continue;

            session.Timer.Stop();
            foreach (var (tb, finalText) in session.Items)
            {
                if (!tb.Text.Contains('•') && !string.Equals(tb.Text, finalText, StringComparison.Ordinal))
                    tb.Text = finalText;
            }
            ActiveCountUps.RemoveAt(i);
        }

        if (root is null)
        {
            foreach (var kv in ActiveAnimatedByRoot)
                SettleTrackedList(kv.Value);
            ActiveAnimatedByRoot.Clear();
            return;
        }

        var key = root.GetHashCode();
        if (ActiveAnimatedByRoot.TryGetValue(key, out var list))
        {
            SettleTrackedList(list);
            ActiveAnimatedByRoot.Remove(key);
        }
    }

    private static void SettleTrackedList(List<WeakReference<UIElement>> list)
    {
        foreach (var weak in list)
        {
            if (!weak.TryGetTarget(out var el))
                continue;

            SettleElement(el);
        }
    }

    private static void SettleElement(UIElement el)
    {
        el.BeginAnimation(UIElement.OpacityProperty, null);
        el.Opacity = 1d;

        if (el is FrameworkElement fe)
        {
            if (fe.Clip is RectangleGeometry clipGeo)
            {
                clipGeo.BeginAnimation(RectangleGeometry.RectProperty, null);
                fe.Clip = null;
            }
        }

        if (el.RenderTransform is TransformGroup tg &&
            tg.Children.Count >= 2 &&
            tg.Children[0] is ScaleTransform sc &&
            tg.Children[1] is TranslateTransform tr)
        {
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            tr.BeginAnimation(TranslateTransform.YProperty, null);
            sc.ScaleX = 1d;
            sc.ScaleY = 1d;
            tr.Y = 0d;
        }
        else if (el.RenderTransform is ScaleTransform singleScale)
        {
            singleScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            singleScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            singleScale.ScaleX = 1d;
            singleScale.ScaleY = 1d;
        }

        if (el is Shape shape && GetDonutSliceMeta(shape) is not null)
        {
            shape.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            shape.StrokeDashArray = null;
            shape.StrokeDashOffset = 0d;
        }
    }

    private static void SettleVisualTree(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        var visited = 0;

        while (queue.Count > 0 && visited < 400)
        {
            var current = queue.Dequeue();
            visited++;

            if (current is Border border && IsCascadeCard(border))
                SettleElement(border);
            else if (current is FrameworkElement fe && GetIsLineChartRevealTarget(fe))
                SettleElement(fe);
            else if (current is Shape shape && GetDonutSliceMeta(shape) is not null)
                SettleElement(shape);
            else if (current is Border bar && GetIsVerticalBar(bar))
                SettleElement(bar);

            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < childCount; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
        }
    }

    private static void AnimateTieredCascade(
        List<Border> kpiCards,
        List<Border> contentCards,
        Action<UIElement> track)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(380);

        for (var i = 0; i < kpiCards.Count; i++)
            AnimateCardEntrance(kpiCards[i], beginMs: i * 55, duration, ease, startY: 22d, track);

        for (var i = 0; i < contentCards.Count; i++)
        {
            var beginMs = i == 0
                ? 150
                : Math.Min(420, 220 + (i - 1) * 45);
            AnimateCardEntrance(contentCards[i], beginMs, duration, ease, startY: 22d, track);
        }
    }

    private static void AnimateCardEntrance(
        UIElement target,
        int beginMs,
        TimeSpan duration,
        IEasingFunction ease,
        double startY,
        Action<UIElement> track)
    {
        var (scale, translate) = EnsureMotionTransforms(target);
        target.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);

        var begin = TimeSpan.FromMilliseconds(beginMs);
        target.Opacity = 0d;
        scale.ScaleX = 0.99d;
        scale.ScaleY = 0.99d;
        translate.Y = startY;

        target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0d, 1d, duration) { BeginTime = begin, EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.99d, 1d, duration) { BeginTime = begin, EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.99d, 1d, duration) { BeginTime = begin, EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0d, duration) { BeginTime = begin, EasingFunction = ease });
        track(target);
    }

    private static void AnimateShortLists(DependencyObject root, Action<UIElement> track)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(280);
        var listControls = new List<ItemsControl>(6);

        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0 && listControls.Count < 8)
        {
            var current = queue.Dequeue();
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
                continue;

            // Strictly skip DataGrid, ListBox, ComboBox, Menu to protect virtualized scrolling at 60 FPS
            if (current.GetType() == typeof(ItemsControl) && current is ItemsControl ic)
            {
                listControls.Add(ic);
                continue;
            }

            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < childCount; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
        }

        foreach (var ic in listControls)
        {
            var count = Math.Min(6, ic.Items.Count);
            for (var i = 0; i < count; i++)
            {
                if (ic.ItemContainerGenerator.ContainerFromIndex(i) is not UIElement container)
                    continue;
                if (container.Visibility != Visibility.Visible)
                    continue;

                AnimateCardEntrance(container, beginMs: 180 + i * 35, duration, ease, startY: 12d, track);
            }
        }
    }

    private static void StartKpiCountUps(DependencyObject root, List<Border> kpiCards)
    {
        var items = new List<(TextBlock Target, CountUpToken Token)>();

        foreach (var card in kpiCards)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(card);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (current is UIElement ui && ui.Visibility != Visibility.Visible)
                    continue;

                if (current is TextBlock tb
                    && tb.FontSize >= 18d
                    && TryParseCountUpToken(tb.Text, out var token)
                    && token.TargetValue != 0m)
                {
                    items.Add((tb, token));
                }

                var childCount = VisualTreeHelper.GetChildrenCount(current);
                for (var i = 0; i < childCount; i++)
                    queue.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
        }

        if (items.Count == 0)
            return;

        const double durationMs = 400d;
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };

        var session = new CountUpSession(
            root,
            timer,
            items.ConvertAll(x => (x.Target, x.Token.OriginalText)));
        ActiveCountUps.Add(session);

        // Apply initial 65% frame right away for crisp visual flow
        foreach (var (tb, token) in items)
            tb.Text = FormatCountUpValue(token, token.TargetValue * 0.65m);

        timer.Tick += (_, _) =>
        {
            var t = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0d, 1d);
            // CubicEase EaseOut: 1 - (1 - t)^3
            var eased = 1d - Math.Pow(1d - t, 3d);

            if (t >= 1d)
            {
                timer.Stop();
                foreach (var (tb, token) in items)
                {
                    if (!tb.Text.Contains('•'))
                        tb.Text = token.OriginalText;
                }
                ActiveCountUps.Remove(session);
                return;
            }

            var factor = (decimal)(0.65d + 0.35d * eased);
            foreach (var (tb, token) in items)
            {
                if (!tb.Text.Contains('•'))
                    tb.Text = FormatCountUpValue(token, token.TargetValue * factor);
            }
        };

        timer.Start();
    }

    internal static bool TryParseCountUpToken(string? text, out CountUpToken token)
    {
        token = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (trimmed is "—" or "-"
            || trimmed.Contains('•')
            || trimmed.Contains('*')
            || trimmed.Contains('·')
            || trimmed.Contains('/'))
        {
            return false;
        }

        // Only allow pure numeric / currency / percentage tokens
        var prefix = string.Empty;
        var suffix = string.Empty;
        var s = trimmed;
        var signBeforePrefix = false;
        var includePlus = false;
        var isNegative = false;

        if (s.StartsWith('+'))
        {
            includePlus = true;
            signBeforePrefix = true;
            s = s[1..].TrimStart();
        }
        else if (s.StartsWith('-'))
        {
            isNegative = true;
            signBeforePrefix = true;
            s = s[1..].TrimStart();
        }

        if (s.StartsWith('₺') || s.StartsWith('$') || s.StartsWith('€') || s.StartsWith('£'))
        {
            prefix = s[..1];
            s = s[1..].TrimStart();
        }

        if (!signBeforePrefix)
        {
            if (s.StartsWith('+'))
            {
                includePlus = true;
                s = s[1..].TrimStart();
            }
            else if (s.StartsWith('-'))
            {
                isNegative = true;
                s = s[1..].TrimStart();
            }
        }

        // Trailing currency codes / symbols
        string[] allowedSuffixes = [" TRY", " USD", " EUR", " GBP", " CHF", " TL", "%", "₺", "$", "€", "£"];
        foreach (var candidate in allowedSuffixes)
        {
            if (s.EndsWith(candidate, StringComparison.OrdinalIgnoreCase))
            {
                suffix = s[^candidate.Length..];
                s = s[..^candidate.Length].TrimEnd();
                break;
            }
        }

        if (s.Length == 0 || s.Any(ch => !char.IsDigit(ch) && ch is not '.' and not ','))
            return false;

        var lastComma = s.LastIndexOf(',');
        var lastDot = s.LastIndexOf('.');
        CultureInfo culture;
        int decimalPlaces;
        bool hasGrouping;

        if (lastComma > lastDot)
        {
            culture = TrCulture;
            decimalPlaces = s.Length - lastComma - 1;
            hasGrouping = lastDot >= 0 || s.Contains('.');
        }
        else if (lastDot > lastComma && lastComma >= 0)
        {
            culture = EnCulture;
            decimalPlaces = s.Length - lastDot - 1;
            hasGrouping = true;
        }
        else if (lastDot >= 0)
        {
            var digitsAfterDot = s.Length - lastDot - 1;
            if (digitsAfterDot == 3 && s.Count(c => c == '.') >= 1 && s.Length > 4)
            {
                culture = TrCulture;
                decimalPlaces = 0;
                hasGrouping = true;
            }
            else
            {
                culture = EnCulture;
                decimalPlaces = digitsAfterDot;
                hasGrouping = false;
            }
        }
        else if (lastComma >= 0)
        {
            culture = TrCulture;
            decimalPlaces = s.Length - lastComma - 1;
            hasGrouping = false;
        }
        else
        {
            culture = TrCulture;
            decimalPlaces = 0;
            hasGrouping = false;
        }

        if (!decimal.TryParse(s, NumberStyles.Number, culture, out var magnitude))
            return false;

        var value = isNegative ? -magnitude : magnitude;
        token = new CountUpToken(prefix, suffix, value, Math.Clamp(decimalPlaces, 0, 6), culture, hasGrouping, includePlus, signBeforePrefix, trimmed);
        return true;
    }

    private static string FormatCountUpValue(CountUpToken token, decimal value)
    {
        var abs = Math.Abs(value);
        var fmt = token.HasGrouping
            ? $"N{token.DecimalPlaces}"
            : token.DecimalPlaces > 0 ? $"F{token.DecimalPlaces}" : "F0";
        var numStr = abs.ToString(fmt, token.FormatCulture);
        var sign = value < 0m ? "-" : (token.IncludePlusSign ? "+" : string.Empty);

        return token.SignBeforePrefix
            ? $"{sign}{token.Prefix}{numStr}{token.Suffix}"
            : $"{token.Prefix}{sign}{numStr}{token.Suffix}";
    }

    private static void AnimateDonutCanvases(DependencyObject root, Action<UIElement> track)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
                continue;

            if (current is System.Windows.Shapes.Path path && GetDonutSliceMeta(path) is { } meta && meta.ArcLengthPx > 0d && meta.StrokeThickness > 0d)
            {
                var dashLen = (meta.ArcLengthPx / meta.StrokeThickness) + 1.0d;
                path.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                path.StrokeDashArray = new DoubleCollection { dashLen, dashLen + 2.0d };
                path.StrokeDashOffset = dashLen;

                var beginMs = Math.Clamp(meta.StartFraction * 220d, 0d, 260d);
                var durMs = Math.Clamp(meta.SweepFraction * 520d, 190d, 520d);
                var anim = new DoubleAnimation(dashLen, 0d, TimeSpan.FromMilliseconds(durMs))
                {
                    BeginTime = TimeSpan.FromMilliseconds(beginMs),
                    EasingFunction = ease
                };
                var capturedPath = path;
                anim.Completed += (_, _) =>
                {
                    capturedPath.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                    capturedPath.StrokeDashArray = null;
                    capturedPath.StrokeDashOffset = 0d;
                };
                path.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
                track(path);
                continue;
            }

            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < childCount; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
        }
    }

    private static void AnimateChartsAndBars(DependencyObject root, Action<UIElement> track)
    {
        var progressBars = new List<ProgressBar>(16);
        var verticalBars = new List<Border>(24);

        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
                continue;

            if (current is FrameworkElement fe && GetIsLineChartRevealTarget(fe))
            {
                AnimateChartReveal(fe, durationMs: 520);
                track(fe);
            }
            else if (current is ProgressBar pb && !pb.IsIndeterminate && progressBars.Count < 16)
            {
                progressBars.Add(pb);
            }
            else if (current is Border bar && GetIsVerticalBar(bar) && verticalBars.Count < 36)
            {
                verticalBars.Add(bar);
            }

            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < childCount; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
        }

        for (var i = 0; i < progressBars.Count; i++)
            AnimateProgressBarIndicator(progressBars[i], beginDelayMs: Math.Min(620, 140 + i * 60), durationMs: 420);

        var barEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (var i = 0; i < verticalBars.Count; i++)
        {
            var bar = verticalBars[i];
            bar.RenderTransformOrigin = new Point(0.5d, 1.0d);
            if (bar.RenderTransform is not ScaleTransform st)
            {
                st = new ScaleTransform(1d, 0d);
                bar.RenderTransform = st;
            }
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleY = 0d;
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0d, 1d, TimeSpan.FromMilliseconds(440))
            {
                BeginTime = TimeSpan.FromMilliseconds(Math.Min(700, 140 + i * 60)),
                EasingFunction = barEase
            });
            track(bar);
        }
    }

    private static void AnimateProgressBarIndicator(ProgressBar pb, int beginDelayMs, int durationMs)
    {
        try
        {
            pb.ApplyTemplate();
            if (pb.Template?.FindName("PART_Indicator", pb) is not FrameworkElement indicator)
                return;

            indicator.RenderTransformOrigin = new Point(0d, 0.5d);
            if (indicator.RenderTransform is not ScaleTransform st)
            {
                st = new ScaleTransform(1d, 1d);
                indicator.RenderTransform = st;
            }

            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.ScaleX = 0d;
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0d, 1d, TimeSpan.FromMilliseconds(durationMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(beginDelayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
        catch
        {
            // Leave template intact if a custom ProgressBar omits PART_Indicator
        }
    }

    #endregion

    #region Legacy / Direct Helpers

    internal static void AnimateStaggeredCascade(DependencyObject root, int staggerMs = 55, int durationMs = 380)
    {
        if (root is null)
            return;

        var (kpiCards, contentCards) = CollectTieredCards(root, maxTotal: 12);
        var targets = new List<Border>(kpiCards.Count + contentCards.Count);
        targets.AddRange(kpiCards);
        targets.AddRange(contentCards);
        if (targets.Count == 0)
            return;

        if (ShouldSkipAnimations)
        {
            foreach (var card in targets)
                SettleElement(card);
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(durationMs);

        for (var i = 0; i < targets.Count; i++)
            AnimateCardEntrance(targets[i], i * staggerMs, duration, ease, startY: 22d, _ => { });
    }

    internal static void AnimateChartReveal(FrameworkElement chartElement, int durationMs = 520)
    {
        if (chartElement is null)
            return;

        if (ShouldSkipAnimations || chartElement.ActualWidth < 12d || chartElement.ActualHeight < 12d)
        {
            chartElement.Clip = null;
            return;
        }

        var w = chartElement.ActualWidth;
        var h = chartElement.ActualHeight;
        var clipRect = new RectangleGeometry(new Rect(0d, 0d, 0d, h));
        chartElement.Clip = clipRect;

        var anim = new RectAnimation(
            new Rect(0d, 0d, 0d, h),
            new Rect(0d, 0d, w, h),
            TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            if (ReferenceEquals(chartElement.Clip, clipRect))
                chartElement.Clip = null;
        };
        clipRect.BeginAnimation(RectangleGeometry.RectProperty, anim);
    }

    internal static (ScaleTransform Scale, TranslateTransform Translate) EnsureMotionTransforms(UIElement element)
    {
        if (element is FrameworkElement fe)
            fe.RenderTransformOrigin = new Point(0.5d, 0.5d);

        if (element.RenderTransform is TransformGroup group &&
            group.Children.Count >= 2 &&
            group.Children[0] is ScaleTransform existingScale &&
            group.Children[1] is TranslateTransform existingTranslate)
        {
            return (existingScale, existingTranslate);
        }

        var scale = new ScaleTransform(1d, 1d);
        var translate = new TranslateTransform(0d, 0d);
        var tg = new TransformGroup();
        tg.Children.Add(scale);
        tg.Children.Add(translate);
        element.RenderTransform = tg;
        return (scale, translate);
    }

    private static (List<Border> KpiCards, List<Border> ContentCards) CollectTieredCards(DependencyObject root, int maxTotal)
    {
        var kpiCards = new List<Border>(6);
        var contentCards = new List<Border>(8);
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);

        while (queue.Count > 0 && kpiCards.Count + contentCards.Count < maxTotal)
        {
            var current = queue.Dequeue();
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
                continue;

            if (current is Border border && IsCascadeCard(border))
            {
                if (string.Equals(border.Tag as string, "CascadeItem", StringComparison.Ordinal))
                    kpiCards.Add(border);
                else
                    contentCards.Add(border);
                // Do not descend into an already-cascaded card
                continue;
            }

            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < childCount; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
        }

        return (kpiCards, contentCards);
    }

    private static bool IsCascadeCard(Border border)
    {
        if (string.Equals(border.Tag as string, "CascadeItem", StringComparison.Ordinal))
            return true;

        return GetEnableCardHoverLift(border)
            && border.ActualHeight >= 52d
            && border.ActualWidth >= 110d;
    }

    private sealed record CountUpSession(
        DependencyObject Root,
        DispatcherTimer Timer,
        List<(TextBlock Target, string FinalText)> Items);

    #endregion
}
