using System.Globalization;

namespace PersonalFinanceTracker
{
    internal sealed record CategorySpendingPoint(string Category, decimal Amount);

    /// <summary>Renders category expenses as a compact doughnut chart with a matching legend.</summary>
    internal sealed class CategorySpendingChart : Control
    {
        private static readonly Color[] Palette =
        {
            Color.FromArgb(45, 212, 163), Color.FromArgb(111, 154, 246), Color.FromArgb(155, 124, 246),
            Color.FromArgb(251, 113, 133), Color.FromArgb(245, 181, 77), Color.FromArgb(66, 190, 210),
            Color.FromArgb(222, 130, 245)
        };
        private static readonly Color Track = Color.FromArgb(31, 44, 64);
        private static readonly Color LabelColor = Color.FromArgb(190, 202, 218);
        private static readonly Color AmountColor = Color.FromArgb(222, 231, 242);
        private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");
        private IReadOnlyList<CategorySpendingPoint> points = Array.Empty<CategorySpendingPoint>();
        private List<CategorySpendingPoint> visiblePoints = new();
        private string? activeTooltip;
        private DateTime lastTooltipShownAt;
        private readonly FinanceToolTip hoverTip;
        private RectangleF ringBounds;
        private PointF ringCenter;
        private float ringRadius;
        private float ringThickness;

        public CategorySpendingChart()
        {
            hoverTip = new FinanceToolTip(() => activeTooltip);
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AccessibleRole = AccessibleRole.Chart;
            Cursor = Cursors.Default;
            MouseMove += ShowHoveredCategory;
            MouseLeave += (_, _) => HideTooltip();
        }

        public void SetPoints(IReadOnlyList<CategorySpendingPoint> value)
        {
            points = value ?? Array.Empty<CategorySpendingPoint>();
            HideTooltip();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.Clear(BackColor);
            visiblePoints = GetVisiblePoints();
            decimal total = points.Where(item => item.Amount > 0m).Sum(item => item.Amount);
            if (visiblePoints.Count == 0 || total <= 0m)
            {
                DrawEmptyMessage(e.Graphics);
                return;
            }

            bool compact = ClientSize.Width < 350;
            float diameter = Math.Min(compact ? ClientSize.Width - 40 : ClientSize.Height - 20, compact ? ClientSize.Height * 0.66F : ClientSize.Height - 20);
            diameter = Math.Max(90, diameter);
            float left = compact ? (ClientSize.Width - diameter) / 2F : 8F;
            float top = compact ? 4F : (ClientSize.Height - diameter) / 2F;
            ringBounds = new RectangleF(left, top, diameter, diameter);
            ringCenter = new PointF(ringBounds.Left + diameter / 2F, ringBounds.Top + diameter / 2F);
            ringRadius = diameter / 2F;
            ringThickness = Math.Max(14F, diameter * 0.20F);

            using var trackPen = new Pen(Track, ringThickness);
            e.Graphics.DrawArc(trackPen, ringBounds, 0, 360);
            float angle = -90F;
            for (int i = 0; i < visiblePoints.Count; i++)
            {
                float sweep = (float)(visiblePoints[i].Amount / total * 360m);
                using var segmentPen = new Pen(Palette[i % Palette.Length], ringThickness) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
                e.Graphics.DrawArc(segmentPen, ringBounds, angle, Math.Max(0.5F, sweep - 1.2F));
                angle += sweep;
            }

            using var centerValueFont = new Font("Segoe UI", diameter < 120 ? 9F : 10F, FontStyle.Bold);
            using var centerCaptionFont = new Font("Segoe UI", 7.5F);
            using var primaryBrush = new SolidBrush(Color.FromArgb(239, 244, 250));
            using var mutedBrush = new SolidBrush(Color.FromArgb(153, 168, 188));
            using var centerFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            e.Graphics.DrawString(FormatCompact(total), centerValueFont, primaryBrush, new RectangleF(ringCenter.X - ringRadius + 8, ringCenter.Y - 14, diameter - 16, 20), centerFormat);
            e.Graphics.DrawString("toplam gider", centerCaptionFont, mutedBrush, new RectangleF(ringCenter.X - ringRadius + 8, ringCenter.Y + 4, diameter - 16, 16), centerFormat);

            float legendLeft = compact ? 8 : ringBounds.Right + 14;
            float legendTop = compact ? ringBounds.Bottom + 6 : Math.Max(5, (ClientSize.Height - visiblePoints.Count * 34) / 2F);
            float legendWidth = Math.Max(40, ClientSize.Width - legendLeft - 4);
            using var labelFont = new Font("Segoe UI", 8.3F);
            using var amountFont = new Font("Segoe UI", 7.7F, FontStyle.Bold);
            using var labelBrush = new SolidBrush(LabelColor);
            using var amountBrush = new SolidBrush(AmountColor);
            using var textFormat = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            using var rightFormat = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            float rowHeight = Math.Min(34F, Math.Max(23F, (ClientSize.Height - legendTop - 2) / visiblePoints.Count));
            for (int i = 0; i < visiblePoints.Count; i++)
            {
                float y = legendTop + i * rowHeight;
                using var swatch = new SolidBrush(Palette[i % Palette.Length]);
                e.Graphics.FillEllipse(swatch, legendLeft, y + rowHeight / 2 - 4, 8, 8);
                e.Graphics.DrawString(visiblePoints[i].Category, labelFont, labelBrush, new RectangleF(legendLeft + 14, y, legendWidth * 0.53F, rowHeight), textFormat);
                decimal share = visiblePoints[i].Amount / total * 100m;
                string amount = $"{share.ToString("N0", TurkishCulture)}%  ·  {FormatMoney(visiblePoints[i].Amount, true)}";
                e.Graphics.DrawString(amount, amountFont, amountBrush, new RectangleF(legendLeft + legendWidth * 0.54F, y, legendWidth * 0.46F, rowHeight), rightFormat);
            }
        }

        private List<CategorySpendingPoint> GetVisiblePoints()
        {
            List<CategorySpendingPoint> sorted = points.Where(item => item.Amount > 0m).OrderByDescending(item => item.Amount).ToList();
            int capacity = Math.Max(1, Math.Min(7, (ClientSize.Height - 12) / 25));
            if (sorted.Count <= capacity) return sorted;
            List<CategorySpendingPoint> visible = sorted.Take(capacity - 1).ToList();
            visible.Add(new CategorySpendingPoint($"Diğer ({sorted.Count - visible.Count})", sorted.Skip(visible.Count).Sum(item => item.Amount)));
            return visible;
        }

        private void ShowHoveredCategory(object? sender, MouseEventArgs e)
        {
            if (visiblePoints.Count == 0 || ringRadius <= 0) { HideTooltip(); return; }
            float dx = e.X - ringCenter.X;
            float dy = e.Y - ringCenter.Y;
            float distance = MathF.Sqrt(dx * dx + dy * dy);
            if (Math.Abs(distance - (ringRadius - ringThickness / 2F)) > ringThickness / 2F + 8F) { HideTooltip(); return; }
            float pointerAngle = MathF.Atan2(dy, dx) * 180F / MathF.PI + 90F;
            if (pointerAngle < 0) pointerAngle += 360F;
            decimal total = points.Where(item => item.Amount > 0m).Sum(item => item.Amount);
            float accumulated = 0;
            for (int i = 0; i < visiblePoints.Count; i++)
            {
                float sweep = (float)(visiblePoints[i].Amount / total * 360m);
                if (pointerAngle >= accumulated && pointerAngle < accumulated + sweep)
                {
                    CategorySpendingPoint point = visiblePoints[i];
                    decimal share = point.Amount / total * 100m;
                    string message = $"{point.Category}\nHarcama: {FormatMoney(point.Amount)}\nToplam harcamadaki payı: %{share.ToString("N1", TurkishCulture)}";
                    if (point.Category.StartsWith("Diğer (", StringComparison.Ordinal)) message += "\nGrafikte birleştirilmiş kategoriler";
                    ShowTooltip(message, e.Location);
                    return;
                }
                accumulated += sweep;
            }
            HideTooltip();
        }

        private void ShowTooltip(string message, Point location)
        {
            if (message == activeTooltip && DateTime.UtcNow - lastTooltipShownAt < TimeSpan.FromSeconds(7)) return;
            activeTooltip = message;
            lastTooltipShownAt = DateTime.UtcNow;
            int x = Math.Clamp(location.X + 14, 0, Math.Max(0, ClientSize.Width - 230));
            int y = Math.Clamp(location.Y - 58, 0, Math.Max(0, ClientSize.Height - 78));
            hoverTip.Show(message, this, new Point(x, y), 8000);
        }

        private void HideTooltip()
        {
            if (activeTooltip is null) return;
            hoverTip.Hide(this);
            activeTooltip = null;
        }

        private void DrawEmptyMessage(Graphics graphics)
        {
            using var font = new Font("Segoe UI", 9.5F);
            using var iconFont = new Font("Segoe UI", 22F);
            using var brush = new SolidBrush(Color.FromArgb(153, 168, 188));
            using var titleBrush = new SolidBrush(Color.FromArgb(190, 202, 218));
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString("◌", iconFont, titleBrush, new RectangleF(0, ClientSize.Height / 2F - 36, ClientSize.Width, 32), format);
            graphics.DrawString("Henüz gider kaydı yok", font, brush, new RectangleF(0, ClientSize.Height / 2F, ClientSize.Width, 24), format);
        }

        private static string FormatCompact(decimal value)
        {
            if (value >= 1_000_000m) return (value / 1_000_000m).ToString("0.#", TurkishCulture) + " mn";
            if (value >= 10_000m) return (value / 1_000m).ToString("0.#", TurkishCulture) + " bin";
            return value.ToString("N0", TurkishCulture);
        }

        private static string FormatMoney(decimal amount, bool compact = false)
        {
            if (compact && amount >= 1_000_000m) return (amount / 1_000_000m).ToString("0.#", TurkishCulture) + " mn TL";
            if (compact && amount >= 10_000m) return (amount / 1_000m).ToString("0.#", TurkishCulture) + " bin TL";
            return $"{amount.ToString(compact ? "N0" : "N2", TurkishCulture)} TL";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hoverTip.Dispose();
            base.Dispose(disposing);
        }
    }
}
