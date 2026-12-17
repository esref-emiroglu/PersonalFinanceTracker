namespace PersonalFinanceTracker
{
    internal sealed class FinanceToolTip : ToolTip
    {
        private static readonly Color Surface = Color.FromArgb(24, 37, 57);
        private static readonly Color Border = Color.FromArgb(57, 76, 102);
        private static readonly Color Text = Color.FromArgb(239, 244, 250);
        private readonly Func<string?> getCurrentText;
        private readonly Font tooltipFont = new("Segoe UI", 9F, FontStyle.Regular);

        public FinanceToolTip(Func<string?> getCurrentText)
        {
            this.getCurrentText = getCurrentText;
            OwnerDraw = true;
            ShowAlways = true;
            InitialDelay = 250;
            ReshowDelay = 100;
            AutoPopDelay = 8000;
            Popup += ResizeTooltip;
            Draw += DrawTooltip;
        }

        private void ResizeTooltip(object? sender, PopupEventArgs e)
        {
            string text = getCurrentText() ?? string.Empty;
            Size measured = TextRenderer.MeasureText(text, tooltipFont, new Size(340, 1000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            e.ToolTipSize = new Size(Math.Clamp(measured.Width + 26, 210, 366), Math.Clamp(measured.Height + 20, 42, 260));
        }

        private void DrawTooltip(object? sender, DrawToolTipEventArgs e)
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Rectangle bounds = e.Bounds;
            bounds.Width--;
            bounds.Height--;
            int diameter = Math.Min(12, Math.Min(bounds.Width, bounds.Height));
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            using var surfaceBrush = new SolidBrush(Surface);
            using var borderPen = new Pen(Border, 1F);
            e.Graphics.FillPath(surfaceBrush, path);
            e.Graphics.DrawPath(borderPen, path);
            var textBounds = Rectangle.Inflate(e.Bounds, -13, -9);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, tooltipFont, textBounds, Text,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tooltipFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
