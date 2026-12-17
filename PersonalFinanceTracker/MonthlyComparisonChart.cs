using System.Globalization;

namespace PersonalFinanceTracker
{
    internal sealed record MonthlyComparisonPoint(string Label, decimal Income, decimal Expense);

    internal sealed class MonthlyComparisonChart : Control
    {
        private static readonly Color IncomeColor = Color.FromArgb(28, 190, 132);
        private static readonly Color ExpenseColor = Color.FromArgb(242, 111, 105);
        private static readonly Color GridColor = Color.FromArgb(31, 44, 64);
        private static readonly Color MutedText = Color.FromArgb(153, 168, 188);
        private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");
        private IReadOnlyList<MonthlyComparisonPoint> points = Array.Empty<MonthlyComparisonPoint>();
        private string? activeTooltip;
        private DateTime lastTooltipShownAt;
        private readonly FinanceToolTip hoverTip;

        public MonthlyComparisonChart()
        {
            hoverTip = new FinanceToolTip(() => activeTooltip);
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AccessibleRole = AccessibleRole.Chart;
            Cursor = Cursors.Default;
            MouseMove += ShowHoveredMonth;
            MouseLeave += (_, _) => HideTooltip();
        }

        public void SetPoints(IReadOnlyList<MonthlyComparisonPoint> value)
        {
            points = value ?? Array.Empty<MonthlyComparisonPoint>();
            HideTooltip();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.Clear(BackColor);

            RectangleF plot = GetPlotArea();
            if (plot.Width <= 0 || plot.Height <= 0) return;
            decimal maxValue = points.Count == 0 ? 1m : points.Max(point => Math.Max(point.Income, point.Expense));
            if (maxValue <= 0m) maxValue = 1m;

            using var gridPen = new Pen(GridColor, 1F);
            using var axisBrush = new SolidBrush(MutedText);
            using var axisFont = new Font("Segoe UI", 8F);
            using var axisFormat = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            for (int step = 0; step <= 4; step++)
            {
                float y = plot.Bottom - (plot.Height * step / 4F);
                e.Graphics.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                decimal value = maxValue * step / 4m;
                string label = FormatCompactCurrency(value);
                e.Graphics.DrawString(label, axisFont, axisBrush, new RectangleF(0, y - 9, plot.Left - 8, 18), axisFormat);
            }

            int legendStart = Math.Max((int)plot.Left, (int)plot.Right - 238);
            DrawLegendItem(e.Graphics, legendStart, 3, IncomeColor, "Gelir");
            DrawLegendItem(e.Graphics, legendStart + 76, 3, ExpenseColor, "Gider");
            DrawLegendItem(e.Graphics, legendStart + 156, 3, Color.FromArgb(105, 124, 147), "Veri yok");
            if (points.Count == 0)
            {
                DrawEmptyMessage(e.Graphics, plot);
                return;
            }

            float groupWidth = plot.Width / points.Count;
            float barWidth = Math.Min(24F, Math.Max(5F, groupWidth * 0.24F));
            using var incomeBrush = new SolidBrush(IncomeColor);
            using var expenseBrush = new SolidBrush(ExpenseColor);
            using var noDataBrush = new SolidBrush(Color.FromArgb(105, 124, 147));
            using var monthFont = new Font("Segoe UI", 8F, FontStyle.Regular);
            using var monthFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };

            for (int index = 0; index < points.Count; index++)
            {
                MonthlyComparisonPoint point = points[index];
                float center = plot.Left + groupWidth * (index + 0.5F);
                float incomeHeight = (float)(point.Income / maxValue) * plot.Height;
                float expenseHeight = (float)(point.Expense / maxValue) * plot.Height;
                if (point.Income == 0m && point.Expense == 0m)
                    e.Graphics.FillEllipse(noDataBrush, center - 3F, plot.Bottom - 3F, 6F, 6F);
                if (incomeHeight > 0)
                    e.Graphics.FillRectangle(incomeBrush, center - barWidth - 2F, plot.Bottom - incomeHeight, barWidth, incomeHeight);
                if (expenseHeight > 0)
                    e.Graphics.FillRectangle(expenseBrush, center + 2F, plot.Bottom - expenseHeight, barWidth, expenseHeight);

                e.Graphics.DrawString(point.Label, monthFont, axisBrush,
                    new RectangleF(center - groupWidth / 2F, plot.Bottom + 5, groupWidth, Math.Max(16, ClientSize.Height - plot.Bottom)), monthFormat);
            }

            if (points.All(point => point.Income == 0m && point.Expense == 0m))
                DrawEmptyMessage(e.Graphics, plot);
        }

        private RectangleF GetPlotArea()
        {
            float left = Math.Min(86, Math.Max(52, ClientSize.Width * 0.2F));
            float right = Math.Max(left + 30, ClientSize.Width - 12);
            float top = 27;
            float bottom = Math.Max(top + 25, ClientSize.Height - 34);
            return new RectangleF(left, top, right - left, bottom - top);
        }

        private void ShowHoveredMonth(object? sender, MouseEventArgs e)
        {
            RectangleF plot = GetPlotArea();
            if (points.Count == 0 || e.X < plot.Left || e.X > plot.Right || e.Y < plot.Top || e.Y > plot.Bottom)
            {
                HideTooltip();
                return;
            }

            float groupWidth = plot.Width / points.Count;
            if (groupWidth <= 0) { HideTooltip(); return; }
            int index = Math.Clamp((int)((e.X - plot.Left) / groupWidth), 0, points.Count - 1);
            MonthlyComparisonPoint point = points[index];
            float center = plot.Left + groupWidth * (index + 0.5F);
            float barWidth = Math.Min(24F, Math.Max(5F, groupWidth * 0.24F));
            float incomeHeight = point.Income <= 0 ? 0 : (float)(point.Income / GetMaximum() * (decimal)plot.Height);
            float expenseHeight = point.Expense <= 0 ? 0 : (float)(point.Expense / GetMaximum() * (decimal)plot.Height);
            RectangleF incomeBar = new(center - barWidth - 2F, plot.Bottom - incomeHeight, barWidth, Math.Max(incomeHeight, point.Income > 0 ? 2F : 0F));
            RectangleF expenseBar = new(center + 2F, plot.Bottom - expenseHeight, barWidth, Math.Max(expenseHeight, point.Expense > 0 ? 2F : 0F));

            bool noTransactions = point.Income == 0m && point.Expense == 0m;
            string kind = incomeBar.Contains(e.Location) ? "Gelir" : expenseBar.Contains(e.Location) ? "Gider" : noTransactions ? "Veri yok" : "";
            if (kind.Length == 0) { HideTooltip(); return; }
            string label = point.Label.Replace('\n', ' ');
            string message = $"{label}\nGelir: {FormatMoney(point.Income)}\nGider: {FormatMoney(point.Expense)}\nNet: {FormatMoney(point.Income - point.Expense)}";
            if (noTransactions) message += "\nBu dönem için kayıt yok.";
            else message += $"\nİşaretlenen: {kind}";
            ShowTooltip(message, e.Location);
        }

        private decimal GetMaximum()
        {
            decimal maximum = points.Count == 0 ? 1m : points.Max(point => Math.Max(point.Income, point.Expense));
            return maximum <= 0 ? 1m : maximum;
        }

        private void ShowTooltip(string message, Point location)
        {
            if (message == activeTooltip && DateTime.UtcNow - lastTooltipShownAt < TimeSpan.FromSeconds(7)) return;
            activeTooltip = message;
            lastTooltipShownAt = DateTime.UtcNow;
            int x = Math.Clamp(location.X + 14, 0, Math.Max(0, ClientSize.Width - 230));
            int y = Math.Clamp(location.Y - 70, 0, Math.Max(0, ClientSize.Height - 90));
            hoverTip.Show(message, this, new Point(x, y), 8000);
        }

        private void HideTooltip()
        {
            if (activeTooltip is null) return;
            hoverTip.Hide(this);
            activeTooltip = null;
        }

        private static string FormatCompactCurrency(decimal value)
        {
            decimal absolute = Math.Abs(value);
            if (absolute >= 1_000_000_000m) return (value / 1_000_000_000m).ToString("0.#", TurkishCulture) + " mlr TL";
            if (absolute >= 1_000_000m) return (value / 1_000_000m).ToString("0.#", TurkishCulture) + " mn TL";
            if (absolute >= 10_000m) return (value / 1_000m).ToString("0.#", TurkishCulture) + " bin TL";
            return FormatMoney(value, 0);
        }

        private static string FormatMoney(decimal value, int decimals = 2) => $"{value.ToString(decimals == 0 ? "N0" : "N2", TurkishCulture)} TL";

        private static void DrawEmptyMessage(Graphics graphics, RectangleF plot)
        {
            using var font = new Font("Segoe UI", 9F, FontStyle.Regular);
            using var brush = new SolidBrush(MutedText);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString("Bu dönemde işlem bulunmuyor", font, brush,
                new RectangleF(plot.Left, plot.Top + plot.Height / 2F - 10, plot.Width, 20), format);
        }

        private static void DrawLegendItem(Graphics graphics, int x, int y, Color color, string text)
        {
            using var brush = new SolidBrush(color);
            using var font = new Font("Segoe UI", 8F, FontStyle.Regular);
            using var textBrush = new SolidBrush(Color.FromArgb(190, 202, 218));
            graphics.FillRectangle(brush, x, y + 5, 10, 10);
            graphics.DrawString(text, font, textBrush, x + 15, y + 2);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hoverTip.Dispose();
            base.Dispose(disposing);
        }
    }
}
