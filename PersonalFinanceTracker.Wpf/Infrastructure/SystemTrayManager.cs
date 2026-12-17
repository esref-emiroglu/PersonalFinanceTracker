using System.Runtime.InteropServices;

namespace PersonalFinanceTracker.Wpf;

/// <summary>
/// Manages the Windows desktop system tray icon (NotifyIcon) and quick-action context menu
/// without polluting WPF code files with WinForms/System.Drawing implicit namespaces.
/// </summary>
internal sealed class SystemTrayManager : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _notifyIcon;
    private readonly System.Windows.Forms.ContextMenuStrip _menu;
    private readonly System.Drawing.Icon _icon;
    private readonly IntPtr _hIcon;
    private bool _disposed;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    internal SystemTrayManager(
        Action onOpenWindow,
        Action onQuickTransaction,
        Action onTogglePrivacy,
        Action onBackupNow,
        Action onExitApp)
    {
        ArgumentNullException.ThrowIfNull(onOpenWindow);
        ArgumentNullException.ThrowIfNull(onQuickTransaction);
        ArgumentNullException.ThrowIfNull(onTogglePrivacy);
        ArgumentNullException.ThrowIfNull(onBackupNow);
        ArgumentNullException.ThrowIfNull(onExitApp);

        (_icon, _hIcon) = BuildTrayIcon();

        _menu = new System.Windows.Forms.ContextMenuStrip();
        _menu.Items.Add("Uygulamayı Aç", null, (_, _) => onOpenWindow());
        _menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _menu.Items.Add("Hızlı İşlem Ekle (Ctrl+N)", null, (_, _) => onQuickTransaction());
        _menu.Items.Add("Gizlilik Modu Aç/Kapat", null, (_, _) => onTogglePrivacy());
        _menu.Items.Add("Şimdi Yedek Al (Ctrl+B)", null, (_, _) => onBackupNow());
        _menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _menu.Items.Add("Çıkış", null, (_, _) => onExitApp());

        _notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "Kişisel Finans Takipçisi",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => onOpenWindow();
    }

    internal void ShowMinimizedTip()
    {
        if (_disposed) return;
        _notifyIcon.ShowBalloonTip(
            2200,
            "Kişisel Finans Sistem Tepsisinde",
            "Uygulama arka planda çalışmaya devam ediyor. Açmak için ikona çift tıklayın.",
            System.Windows.Forms.ToolTipIcon.Info);
    }

    private static (System.Drawing.Icon Icon, IntPtr HIcon) BuildTrayIcon()
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var bgBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(22, 65, 168));
            using var ringPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(56, 189, 248), 2.5f);
            g.FillEllipse(bgBrush, 1, 1, 29, 29);
            g.DrawEllipse(ringPen, 2, 2, 27, 27);

            using var font = new System.Drawing.Font("Segoe UI", 16f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            using var textBrush = new System.Drawing.SolidBrush(System.Drawing.Color.White);
            using var format = new System.Drawing.StringFormat
            {
                Alignment = System.Drawing.StringAlignment.Center,
                LineAlignment = System.Drawing.StringAlignment.Center
            };
            g.DrawString("₺", font, textBrush, new System.Drawing.RectangleF(0, 1, 32, 31), format);
        }

        var hIcon = bmp.GetHicon();
        var icon = System.Drawing.Icon.FromHandle(hIcon);
        return (icon, hIcon);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
        if (_hIcon != IntPtr.Zero)
            DestroyIcon(_hIcon);
    }
}
