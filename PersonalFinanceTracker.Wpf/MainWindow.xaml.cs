using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using PersonalFinanceTracker.Core.Infrastructure;

namespace PersonalFinanceTracker.Wpf;
public partial class MainWindow : Window
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Color[] Palette =
    {
        Color.FromRgb(79, 110, 247),
        Color.FromRgb(34, 197, 94),
        Color.FromRgb(217, 119, 6),
        Color.FromRgb(239, 68, 68),
        Color.FromRgb(107, 114, 128),
        Color.FromRgb(20, 184, 166)
    };
    private readonly IFinanceServices _services;
    private readonly DashboardViewModel _dashboardViewModel;
    private readonly AlertCenterViewModel _alertCenterViewModel;
    private readonly WorkspaceContext _workspaceContext;
    private readonly PageNavigationHistory<string> _pageHistory = new("overview");
    private readonly FinanceDatabase _database;
    private readonly WorkspaceStore _workspaceStore;
    private readonly System.Windows.Threading.DispatcherTimer _idleLockTimer;
    private readonly System.Windows.Threading.DispatcherTimer _dailyBackupTimer;
    private readonly EventHandler _dailyBackupTickHandler;
    private readonly SizeChangedEventHandler _windowSizeChangedHandler;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private HwndSource? _hwndSource;
    private MouseEventHandler? _cashflowMouseLeaveHandler;
    private int _dailyBackupCheckRunning;
    private SystemTrayManager? _trayManager;
    private DateTime _lastUserActivityUtc = DateTime.UtcNow;
    private bool _isExplicitExit;
    private bool _loadingWorkspacePicker;
    private bool _sidebarCollapsed;
    private string? _lastAnimatedPage;
    private long _tabEntranceSeq;
    private UIElement? _lastEntranceRoot;
    private List<(string Name, decimal Value)> _lastCategoryData = [];

    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    public MainWindow() : this(FinanceServiceContainer.CreateDefault()) { }

    internal MainWindow(FinanceDatabase database)
        : this(FinanceServiceContainer.CreateForDatabase(database)) { }

    internal MainWindow(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        try
        {
            var prefs = _services.AppPreferenceStore.Load();
            ThemeManager.ApplyTheme(prefs.ThemeMode);
            LocalizationManager.ApplyLanguage(prefs.LanguageCode);
        }
        catch
        {
            ThemeManager.ApplyTheme(AppThemeMode.Dark);
            LocalizationManager.ApplyLanguage("tr-TR");
        }
        _database = _services.Database;
        _workspaceContext = _services.WorkspaceContext;
        _workspaceStore = _services.WorkspaceStore;
        _dashboardViewModel = _services.GetRequiredService<DashboardViewModel>();
        _alertCenterViewModel = _services.GetRequiredService<AlertCenterViewModel>();
        InitializeComponent();
        // The header is the single test-safety indicator; keep the legacy sidebar slot hidden.
        TestModeBanner.Visibility = Visibility.Collapsed;
        HeaderTestMode.Visibility = FinanceDatabase.TestDatabaseOverrideRequested ? Visibility.Visible : Visibility.Collapsed;
        CashflowPeriodBox.SelectedIndex = 1;
        MonthLabel.Text = DateTime.Today.ToString("MMMM yyyy", Tr);
        LoadWorkspacePicker();
        UpdateWindowTitle();
        _workspaceContext.Changed += WorkspaceChanged;
        _services.AppSecurityService.PrivacyModeChanged += OnPrivacyModeChanged;
        _services.NavigationContext.TransactionsDrillDownRequested += OnTransactionsDrillDownRequested;
        _services.NavigationContext.MonthlySummaryRequested += OnMonthlySummaryRequested;
        ThemeManager.ThemeChanged += OnThemeChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;

        _idleLockTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _idleLockTimer.Tick += IdleLockTimer_Tick;

        _dailyBackupTickHandler = (_, _) => _ = RunDailySilentBackupCheckAsync(_lifetimeCts.Token);
        _dailyBackupTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _dailyBackupTimer.Tick += _dailyBackupTickHandler;

        if (!_database.IsTestDatabase)
        {
            _trayManager = new SystemTrayManager(
                onOpenWindow: () => Dispatcher.BeginInvoke(RestoreFromTray),
                onQuickTransaction: () => Dispatcher.BeginInvoke(() => { RestoreFromTray(); QuickNewTransaction(); }),
                onTogglePrivacy: () => Dispatcher.BeginInvoke(() => _services.AppSecurityService.TogglePrivacyMode()),
                onBackupNow: () => Dispatcher.BeginInvoke(CreateQuickBackup),
                onExitApp: () => Dispatcher.BeginInvoke(ExitFromTray));
        }

        PreviewMouseMove += (_, _) => _lastUserActivityUtc = DateTime.UtcNow;
        PreviewMouseDown += (_, _) => _lastUserActivityUtc = DateTime.UtcNow;
        Loaded += (_, _) =>
        {
            SyncSecurityUi();
            if (_services.AppSecurityService.LoadStatus().IsLockEnabled)
                ShowLockScreen();
            _idleLockTimer.Start();
            if (!_database.IsTestDatabase)
            {
                _dailyBackupTimer.Start();
                _ = RunDailySilentBackupCheckAsync(_lifetimeCts.Token);
            }
            LoadDashboard();
            _lastAnimatedPage ??= _pageHistory.Current;
            StartBreathingAurora();
            MoveActiveNavPill(_pageHistory.Current, animate: false);
        };
        Activated += (_, _) => StartBreathingAurora();
        Deactivated += (_, _) => StopBreathingAurora();
        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            StopBreathingAurora();
            MotionHelper.StopActiveAnimations();
            _lifetimeCts.Cancel();
            _lifetimeCts.Dispose();
            _idleLockTimer.Stop();
            _idleLockTimer.Tick -= IdleLockTimer_Tick;
            _dailyBackupTimer.Stop();
            _dailyBackupTimer.Tick -= _dailyBackupTickHandler;
            _trayManager?.Dispose();
            _trayManager = null;
            if (_cashflowMouseLeaveHandler is not null && CashflowCanvas is not null)
            {
                CashflowCanvas.MouseLeave -= _cashflowMouseLeaveHandler;
                _cashflowMouseLeaveHandler = null;
            }
            if (_hwndSource is not null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            DetachAllChildViews();
            SizeChanged -= _windowSizeChangedHandler;
            PreviewKeyDown -= MainWindow_PreviewKeyDown;
            _workspaceContext.Changed -= WorkspaceChanged;
            _services.AppSecurityService.PrivacyModeChanged -= OnPrivacyModeChanged;
            _services.NavigationContext.TransactionsDrillDownRequested -= OnTransactionsDrillDownRequested;
            _services.NavigationContext.MonthlySummaryRequested -= OnMonthlySummaryRequested;
            ThemeManager.ThemeChanged -= OnThemeChanged;
            LocalizationManager.LanguageChanged -= OnLanguageChanged;
        };
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        _windowSizeChangedHandler = (_, _) => { if (IsLoaded) DrawCashflow(); };
        SizeChanged += _windowSizeChangedHandler;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        if (WindowStartupLocation == WindowStartupLocation.CenterScreen)
        {
            var workArea = SystemParameters.WorkArea;
            if (workArea.Width > 0 && workArea.Height > 0)
            {
                Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 16));
                Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 16));
            }
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            _hwndSource = HwndSource.FromHwnd(handle);
            _hwndSource?.AddHook(WndProc);
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (IsLoaded)
            Dispatcher.BeginInvoke(() => { UpdateLayout(); DrawCashflow(); });
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            handled = ApplyMonitorWorkAreaMinMax(hwnd, lParam);
        }
        return IntPtr.Zero;
    }

    private static bool ApplyMonitorWorkAreaMinMax(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            return false;

        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return false;

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var rcWork = monitorInfo.rcWork;
        var rcMonitor = monitorInfo.rcMonitor;
        mmi.ptMaxPosition.X = Math.Abs(rcWork.Left - rcMonitor.Left);
        mmi.ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMonitor.Top);
        mmi.ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
        mmi.ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);
        Marshal.StructureToPtr(mmi, lParam, true);
        return true;
    }

    private void LoadWorkspacePicker(int? selectWorkspaceId = null)
    {
        WorkspaceCatalog catalog;
        try
        {
            catalog = _workspaceStore.LoadCatalog();
        }
        catch (Exception ex)
        {
            catalog = new WorkspaceCatalog(false,
                [new WorkspaceRecord(WorkspaceSchemaMigrator.DefaultWorkspaceId, "Kişisel Finanslarım", WorkspaceType.Personal, DateTime.UtcNow)],
                $"Çalışma alanı bilgisi okunamadı: {ex.Message}");
        }

        _workspaceContext.Load(catalog);
        _loadingWorkspacePicker = true;
        WorkspacePicker.ItemsSource = catalog.Workspaces;
        var selected = selectWorkspaceId.HasValue
            ? catalog.Workspaces.FirstOrDefault(workspace => workspace.Id == selectWorkspaceId.Value)
            : catalog.Workspaces.FirstOrDefault(workspace => workspace.Id == _workspaceContext.WorkspaceId);
        WorkspacePicker.SelectedItem = selected ?? catalog.Workspaces.FirstOrDefault();
        WorkspacePicker.IsEnabled = catalog.IsWorkspaceFeatureEnabled;
        NewWorkspaceButton.IsEnabled = EditWorkspaceButton.IsEnabled = catalog.IsWorkspaceFeatureEnabled;
        WorkspaceStatusText.Text = catalog.StatusMessage;
        _loadingWorkspacePicker = false;
    }

    private void WorkspacePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingWorkspacePicker
            || WorkspacePicker.SelectedItem is not WorkspaceRecord selected
            || WorkspacePicker.SelectedValue is not int selectedId
            || selected.Id != selectedId)
            return;

        _workspaceContext.Select(selected);
    }

    private void WorkspaceChanged()
    {
        _pageHistory.Reset(_pageHistory.Current);
        UpdateNavigationButtons();
        UpdateWindowTitle();
        RefreshWorkspaceData();
    }

    private void UpdateWindowTitle()
    {
        var page = PageLabel(_pageHistory.Current);
        var culture = string.Equals(LocalizationManager.CurrentLanguageCode, "en-US", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.GetCultureInfo("en-US")
            : Tr;
        var rootBreadcrumb = LocalizationManager.GetString("Str.HeaderBreadcrumb", "KİŞİSEL FİNANS YÖNETİMİ");
        Title = $"Personal Finance · {page} · {_workspaceContext.Selected.Name}";
        HeaderPageTitle.Text = page;
        HeaderBreadcrumb.Text = $"{rootBreadcrumb}  ·  {page.ToUpper(culture)}";
        HeaderWorkspaceName.Text = _workspaceContext.Selected.Name;
        HeaderWorkspaceName.ToolTip = _workspaceContext.Selected.Name;
        UpdateNavigationButtons();
    }

    private static string PageLabel(string page) => page switch
    {
        "transactions" => LocalizationManager.GetString("Str.Nav.Transactions", "İşlemler"),
        "accounts" => LocalizationManager.GetString("Str.Nav.Accounts", "Hesaplar"),
        "loans" => LocalizationManager.GetString("Str.Nav.Loans", "Krediler & Borç/Alacak"),
        "investments" => LocalizationManager.GetString("Str.Nav.Investments", "Yatırımlar"),
        "budgets" => LocalizationManager.GetString("Str.Nav.Budgets", "Bütçeler"),
        "savings-goals" => LocalizationManager.GetString("Str.Nav.Goals", "Birikim Hedefleri"),
        "reports" => LocalizationManager.GetString("Str.Nav.Reports", "Raporlar"),
        "recurring" => LocalizationManager.GetString("Str.Nav.Recurring", "Düzenli İşlemler"),
        "calendar" => LocalizationManager.GetString("Str.Nav.Calendar", "Ödeme Takvimi"),
        "settings" => LocalizationManager.GetString("Str.Nav.Settings", "Ayarlar & Yedekler"),
        _ => LocalizationManager.GetString("Str.Nav.Overview", "Genel Bakış")
    };

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = _pageHistory.CanGoBack;
        ForwardButton.IsEnabled = _pageHistory.CanGoForward;
    }

    private readonly Dictionary<string, long> _tabDataVersions = new(StringComparer.OrdinalIgnoreCase);
    internal int TabRefreshCount { get; private set; }

    private void RefreshWorkspaceData()
    {
        _services.DataVersion.MarkDirty("workspace-refresh");
        _tabDataVersions.Clear();
        var currentPage = _pageHistory.Current;
        RefreshPageContent(currentPage);
        RefreshAlertCenter();
    }

    private void RefreshPageContent(string page)
    {
        switch (page)
        {
            case "transactions":
                if (TransactionsPage.Content is TransactionsView transactions) { transactions.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "accounts":
                if (AccountsPage.Content is AccountsView accounts) { accounts.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "loans":
                if (LoansPage.Content is LoansAndDebtsView loans) { loans.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "investments":
                if (InvestmentsPage.Content is InvestmentsView investments) { investments.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "budgets":
                if (BudgetsPage.Content is BudgetsView budgets) { budgets.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "savings-goals":
                if (SavingsGoalsPage.Content is SavingsGoalsView goals) { goals.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "reports":
                if (ReportsPage.Content is ReportsView reports) { reports.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "recurring":
                if (RecurringPlansPage.Content is RecurringPlansView recurring) { recurring.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "calendar":
                if (PaymentCalendarPage.Content is PaymentCalendarView calendar) { calendar.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            case "settings":
                if (SettingsPage.Content is SettingsView settings) { settings.Refresh(); TabRefreshCount++; _tabDataVersions[page] = _services.DataVersion.CurrentVersion; }
                break;
            default:
                LoadDashboard();
                TabRefreshCount++;
                _tabDataVersions["overview"] = _services.DataVersion.CurrentVersion;
                break;
        }
    }

    private void WorkspaceActions_Click(object sender, RoutedEventArgs e)
        => WorkspaceActionsPopup.IsOpen = !WorkspaceActionsPopup.IsOpen;

    private void NewWorkspace_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceActionsPopup.IsOpen = false;
        if (!_workspaceContext.IsWorkspaceFeatureEnabled)
        {
            WorkspaceStatusText.Text = "Çalışma alanı oluşturmak için veritabanı geçişi gerekir. Eski şema korunarak kişisel kayıtlar kullanılmaya devam ediyor.";
            return;
        }

        var dialog = new WorkspaceEntryWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var id = _workspaceStore.Create(dialog.WorkspaceName, dialog.WorkspaceType);
            LoadWorkspacePicker(id);
            if (WorkspacePicker.SelectedItem is WorkspaceRecord created)
                _workspaceContext.Select(created);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Çalışma alanı oluşturulamadı.\n\n{ex.Message}", "Çalışma Alanı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void EditWorkspace_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceActionsPopup.IsOpen = false;
        if (!_workspaceContext.IsWorkspaceFeatureEnabled)
        {
            WorkspaceStatusText.Text = "Çalışma alanı düzenlemek için veritabanı geçişi gerekir. Eski şemada tek kişisel çalışma alanı davranışı sürer.";
            return;
        }

        var dialog = new WorkspaceEntryWindow(_workspaceContext.Selected) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            _workspaceStore.UpdateName(_workspaceContext.WorkspaceId, dialog.WorkspaceName);
            LoadWorkspacePicker(_workspaceContext.WorkspaceId);
            if (WorkspacePicker.SelectedItem is WorkspaceRecord updated)
                _workspaceContext.Select(updated);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Çalışma alanı adı güncellenemedi.\n\n{ex.Message}", "Çalışma Alanı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Transactions_Click(object sender, RoutedEventArgs e) => NavigateTo("transactions");
    private void Overview_Click(object sender, RoutedEventArgs e) => NavigateTo("overview");
    private void Budgets_Click(object sender, RoutedEventArgs e) => NavigateTo("budgets");
    private void Reports_Click(object sender, RoutedEventArgs e) => NavigateTo("reports");
    private void SavingsGoals_Click(object sender, RoutedEventArgs e) => NavigateTo("savings-goals");
    private void Accounts_Click(object sender, RoutedEventArgs e) => NavigateTo("accounts");
    private void Loans_Click(object sender, RoutedEventArgs e) => NavigateTo("loans");
    private void Investments_Click(object sender, RoutedEventArgs e) => NavigateTo("investments");
    private void RecurringPlans_Click(object sender, RoutedEventArgs e) => NavigateTo("recurring");
    private void PaymentCalendar_Click(object sender, RoutedEventArgs e) => NavigateTo("calendar");
    private void Settings_Click(object sender, RoutedEventArgs e) => NavigateTo("settings");
    private void CommandPalette_Click(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        _lastUserActivityUtc = DateTime.UtcNow;
        if (LockScreenOverlay is not null && LockScreenOverlay.Visibility == Visibility.Visible)
            return;

        var mods = System.Windows.Input.Keyboard.Modifiers;
        if (e.Key == System.Windows.Input.Key.Escape && mods == System.Windows.Input.ModifierKeys.None)
        {
            if (AlertCenterPopup?.IsOpen == true)
            {
                AlertCenterPopup.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (WorkspaceActionsPopup?.IsOpen == true)
            {
                WorkspaceActionsPopup.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (InvestmentsPage.Visibility == Visibility.Visible && InvestmentsPage.Content is InvestmentsView iv && iv.TryCloseOpenDrawer())
            {
                e.Handled = true;
                return;
            }
            if (LoansPage.Visibility == Visibility.Visible && LoansPage.Content is LoansAndDebtsView lv && lv.TryCloseOpenDrawer())
            {
                e.Handled = true;
                return;
            }
        }

        if (e.Key == System.Windows.Input.Key.F1
            || (mods == System.Windows.Input.ModifierKeys.Control && e.Key == System.Windows.Input.Key.OemQuestion))
        {
            e.Handled = true;
            OpenShortcutsGuide();
            return;
        }

        if (mods == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift))
        {
            if (e.Key == System.Windows.Input.Key.P)
            {
                e.Handled = true;
                _services.AppSecurityService.TogglePrivacyMode();
                return;
            }

            if (e.Key == System.Windows.Input.Key.T)
            {
                e.Handled = true;
                NavigateTo("calendar");
                return;
            }
        }

        if (mods != System.Windows.Input.ModifierKeys.Control)
            return;

        switch (e.Key)
        {
            case System.Windows.Input.Key.L:
                e.Handled = true;
                if (_services.AppSecurityService.LoadStatus().IsLockEnabled)
                    ShowLockScreen();
                else
                    StatusText.Text = "Uygulama kilidi kapalı. Ayarlar > Uygulama Kilidi bölümünden PIN/parola belirleyebilirsiniz.";
                break;
            case System.Windows.Input.Key.K:
                e.Handled = true;
                OpenCommandPalette();
                break;
            case System.Windows.Input.Key.N:
                e.Handled = true;
                QuickNewTransaction();
                break;
            case System.Windows.Input.Key.B:
                e.Handled = true;
                CreateQuickBackup();
                break;
            case System.Windows.Input.Key.D1:
            case System.Windows.Input.Key.NumPad1:
                e.Handled = true; NavigateTo("overview"); break;
            case System.Windows.Input.Key.D2:
            case System.Windows.Input.Key.NumPad2:
                e.Handled = true; NavigateTo("transactions"); break;
            case System.Windows.Input.Key.D3:
            case System.Windows.Input.Key.NumPad3:
                e.Handled = true; NavigateTo("accounts"); break;
            case System.Windows.Input.Key.D4:
            case System.Windows.Input.Key.NumPad4:
                e.Handled = true; NavigateTo("loans"); break;
            case System.Windows.Input.Key.D5:
            case System.Windows.Input.Key.NumPad5:
                e.Handled = true; NavigateTo("investments"); break;
            case System.Windows.Input.Key.D6:
            case System.Windows.Input.Key.NumPad6:
                e.Handled = true; NavigateTo("budgets"); break;
            case System.Windows.Input.Key.D7:
            case System.Windows.Input.Key.NumPad7:
                e.Handled = true; NavigateTo("savings-goals"); break;
            case System.Windows.Input.Key.D8:
            case System.Windows.Input.Key.NumPad8:
                e.Handled = true; NavigateTo("reports"); break;
            case System.Windows.Input.Key.D9:
            case System.Windows.Input.Key.NumPad9:
                e.Handled = true; NavigateTo("recurring"); break;
            case System.Windows.Input.Key.D0:
            case System.Windows.Input.Key.NumPad0:
                e.Handled = true; NavigateTo("settings"); break;
        }
    }

    private void ShortcutsHelp_Click(object sender, RoutedEventArgs e) => OpenShortcutsGuide();

    private void OpenShortcutsGuide()
    {
        var dialog = new KeyboardShortcutsWindow { Owner = this };
        ShowDialogWithBackdrop(dialog);
    }

    private bool? ShowDialogWithBackdrop(Window dialog)
    {
        ModalBackdropOverlay.Visibility = Visibility.Visible;
        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            ModalBackdropOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void QuickNewTransaction_Click(object sender, RoutedEventArgs e) => QuickNewTransaction();

    private void QuickNewTransaction()
    {
        try
        {
            var txVm = _services.GetRequiredService<TransactionsViewModel>();
            txVm.Refresh();
            var customRules = _services.CreateCategoryRuleStore().LoadCustomRules();
            var dialog = new TransactionEntryWindow(
                txVm.AllTransactions.Select(x => x.Category),
                accounts: txVm.LoadEligibleAccounts(),
                pdfParser: _services.PdfReceiptParserService,
                customRules: customRules,
                historicalTransactions: txVm.AllTransactions,
                categorySuggestionService: _services.SmartCategorySuggestionService,
                languageCode: _services.LocalizationService.CurrentLanguageCode)
            {
                Owner = this
            };
            if (ShowDialogWithBackdrop(dialog) != true || dialog.Result is null) return;
            var createdId = txVm.AddTransaction(dialog.Result);
            if (dialog.EnteredTags.Count > 0)
                txVm.SetTransactionTags(createdId, dialog.EnteredTags);
            if (dialog.EnteredSplits.Count > 0)
                txVm.SetTransactionSplits(createdId, dialog.EnteredSplits);
            foreach (var filePath in dialog.PendingAttachmentPaths)
                txVm.AttachReceipt(createdId, filePath);
            RefreshWorkspaceData();
            StatusText.Text = $"Hızlı işlem eklendi: {dialog.Result.Description} ({dialog.Result.Amount:C2})";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Hızlı işlem kaydedilemedi.\n\n{ex.Message}", "Hızlı İşlem (Ctrl+N)", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CreateQuickBackup()
    {
        try
        {
            var backup = _services.BackupRestoreService.CreateManualBackup();
            RefreshAlertCenter();
            StatusText.Text = $"Doğrulanmış SQLite yedeği oluşturuldu: {backup.FileName}";
            if (SettingsPage.Content is SettingsView settingsView)
                settingsView.Refresh();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Yedek alınamadı.\n\n{ex.Message}", "Hızlı Yedekleme (Ctrl+B)", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AlertBell_Click(object sender, RoutedEventArgs e)
    {
        RefreshAlertCenter();
        AlertCenterPopup.IsOpen = !AlertCenterPopup.IsOpen;
    }

    private void MarkAllAlertsRead_Click(object sender, RoutedEventArgs e)
    {
        _alertCenterViewModel.MarkAllAsRead();
        SyncAlertCenterUi();
    }

    private void MarkAlertRead_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AlertPresentationRow row }) return;
        _alertCenterViewModel.MarkAsRead(row.Alert.AlertKey);
        SyncAlertCenterUi();
    }

    private void SnoozeAlert_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AlertPresentationRow row }) return;
        _alertCenterViewModel.SnoozeAlert(row.Alert.AlertKey, TimeSpan.FromDays(1));
        SyncAlertCenterUi();
    }

    private void AlertAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AlertPresentationRow row }) return;
        var alert = row.Alert;
        AlertCenterPopup.IsOpen = false;
        _alertCenterViewModel.MarkAsRead(alert.AlertKey);

        if (string.Equals(alert.ActionKey, "alert:backup-now", StringComparison.Ordinal))
        {
            CreateQuickBackup();
            return;
        }

        NavigateTo(alert.TargetPage);

        if (string.Equals(alert.ActionKey, "alert:post-due-plans", StringComparison.Ordinal))
        {
            try
            {
                var recVm = _services.GetRequiredService<RecurringPlansViewModel>();
                var posted = recVm.PostDuePlans();
                if (posted > 0)
                {
                    RefreshWorkspaceData();
                    StatusText.Text = $"{posted} vadesi gelmiş düzenli işlem gerçek kayda dönüştürüldü.";
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Planlar işlenemedi: {ex.Message}";
            }
        }
        else
        {
            SyncAlertCenterUi();
        }
    }

    private void RefreshAlertCenter()
    {
        _alertCenterViewModel.Refresh();
        SyncAlertCenterUi();
    }

    private void SyncAlertCenterUi()
    {
        if (AlertBadgeBorder is null || AlertBadgeText is null || AlertPopupList is null) return;
        var unread = _alertCenterViewModel.UnreadCount;
        AlertBadgeText.Text = unread > 9 ? "9+" : unread.ToString(Tr);
        AlertBadgeBorder.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        AlertBadgeBorder.Background = _alertCenterViewModel.CriticalCount > 0
            ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
            : new SolidColorBrush(Color.FromRgb(245, 158, 11));

        AlertPopupSummaryText.Text = _alertCenterViewModel.StatusMessage;
        var rows = _alertCenterViewModel.Alerts.Select(a =>
        {
            var (accent, bg, fg, label) = a.Severity switch
            {
                AlertSeverity.Critical => (new SolidColorBrush(Color.FromRgb(229, 72, 112)), new SolidColorBrush(Color.FromRgb(58, 25, 43)), new SolidColorBrush(Color.FromRgb(253, 164, 175)), "Kritik"),
                AlertSeverity.Warning => (new SolidColorBrush(Color.FromRgb(245, 158, 11)), new SolidColorBrush(Color.FromRgb(64, 46, 16)), new SolidColorBrush(Color.FromRgb(253, 224, 71)), "Uyarı"),
                _ => (new SolidColorBrush(Color.FromRgb(56, 189, 248)), new SolidColorBrush(Color.FromRgb(19, 40, 74)), new SolidColorBrush(Color.FromRgb(147, 197, 253)), "Bilgi")
            };
            return new AlertPresentationRow(a, a.Title, a.Message, a.ActionLabel, label, accent, bg, fg);
        }).ToList();

        AlertPopupList.ItemsSource = rows;
        AlertEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record AlertPresentationRow(
        ProactiveAlert Alert,
        string Title,
        string Message,
        string ActionLabel,
        string SeverityLabel,
        Brush AccentBrush,
        Brush PillBackground,
        Brush PillForeground);

    internal CommandPaletteWindow CreateCommandPaletteWindow()
        => new(_services.GlobalSearchService) { Owner = this };

    private void OpenCommandPalette()
    {
        var palette = CreateCommandPaletteWindow();
        if (palette.ShowDialog() != true || palette.SelectedResult is null)
            return;

        ExecuteCommandPaletteItem(palette.SelectedResult);
    }

    private void ExecuteCommandPaletteItem(CommandPaletteItem item)
    {
        if (string.Equals(item.ActionKey, "action:backup", StringComparison.Ordinal))
        {
            try
            {
                var backup = _services.BackupRestoreService.CreateManualBackup();
                StatusText.Text = $"Doğrulanmış SQLite yedeği oluşturuldu: {backup.FileName}";
                if (SettingsPage.Content is SettingsView settingsView)
                    settingsView.Refresh();
            }
            catch (Exception ex)
            {
                ThemedMessageDialog.Show(this, $"Yedek alınamadı.\n\n{ex.Message}", "Yedekleme", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return;
        }

        NavigateTo(item.TargetPage);

        if (!string.IsNullOrWhiteSpace(item.ActionKey)
            && item.ActionKey.StartsWith("tag:", StringComparison.OrdinalIgnoreCase)
            && TransactionsPage.Content is TransactionsView transactionsView)
        {
            transactionsView.SelectTagFilter(item.ActionKey["tag:".Length..]);
            return;
        }

        if (string.Equals(item.ActionKey, "action:refresh-prices", StringComparison.Ordinal)
            && InvestmentsPage.Content is InvestmentsView investmentsView)
        {
            _ = investmentsView.RefreshMarketDataAsync();
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isExplicitExit || _database.IsTestDatabase || _trayManager is null)
            return;

        try
        {
            if (_services.AppPreferenceStore.Load().MinimizeToTrayOnClose)
            {
                e.Cancel = true;
                Hide();
                _trayManager.ShowMinimizedTip();
            }
        }
        catch
        {
            // Never block closing on preference read error
        }
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitFromTray()
    {
        _isExplicitExit = true;
        Close();
    }

    private async Task RunDailySilentBackupCheckAsync(CancellationToken cancellationToken)
    {
        if (_database.IsTestDatabase || cancellationToken.IsCancellationRequested)
            return;

        if (Interlocked.Exchange(ref _dailyBackupCheckRunning, 1) == 1)
            return;

        try
        {
            var created = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var prefs = _services.AppPreferenceStore.Load();
                if (!prefs.DailySilentBackupEnabled)
                    return null;
                return _services.BackupRestoreService.EnsureDailyBackupIfDue();
            }, cancellationToken);

            if (created is not null && !cancellationToken.IsCancellationRequested)
            {
                RefreshAlertCenter();
                if (SettingsPage.Content is SettingsView settingsView)
                    settingsView.Refresh();
                StatusText.Text = $"Günlük sessiz yedek alındı: {created.FileName}";
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed before background backup check completed
        }
        catch
        {
            // Silent background check must never crash the UI
        }
        finally
        {
            Interlocked.Exchange(ref _dailyBackupCheckRunning, 0);
        }
    }

    private void DetachAllChildViews()
    {
        if (TransactionsPage.Content is TransactionsView transactions)
        {
            transactions.RecordsChanged -= RefreshWorkspaceData;
            transactions.DetachEvents();
        }
        if (AccountsPage.Content is AccountsView accounts)
        {
            accounts.RecordsChanged -= RefreshWorkspaceData;
            accounts.DetachEvents();
        }
        if (LoansPage.Content is LoansAndDebtsView loans)
        {
            loans.RecordsChanged -= RefreshWorkspaceData;
            loans.DetachEvents();
        }
        if (InvestmentsPage.Content is InvestmentsView investments)
        {
            investments.RecordsChanged -= RefreshWorkspaceData;
            investments.DetachEvents();
        }
        if (BudgetsPage.Content is BudgetsView budgets)
        {
            budgets.RecordsChanged -= RefreshWorkspaceData;
            budgets.DetachEvents();
        }
        if (SavingsGoalsPage.Content is SavingsGoalsView goals)
        {
            goals.RecordsChanged -= RefreshWorkspaceData;
            goals.DetachEvents();
        }
        if (ReportsPage.Content is ReportsView reports)
        {
            reports.RecordsChanged -= RefreshWorkspaceData;
            reports.DetachEvents();
        }
        if (RecurringPlansPage.Content is RecurringPlansView recurring)
        {
            recurring.RecordsChanged -= RefreshWorkspaceData;
            recurring.DetachEvents();
        }
        if (PaymentCalendarPage.Content is PaymentCalendarView calendar)
        {
            calendar.RecordsChanged -= RefreshWorkspaceData;
            calendar.DetachEvents();
        }
        if (SettingsPage.Content is SettingsView settings)
        {
            settings.DatabaseRestored -= HandleDatabaseRestored;
            settings.PreferencesChanged -= RefreshWorkspaceData;
            settings.SecuritySettingsChanged -= SyncSecurityUi;
            settings.DemoWorkspaceChanged -= HandleDemoWorkspaceChanged;
            settings.DetachEvents();
        }
    }

    private void HandleDatabaseRestored()
    {
        DetachAllChildViews();
        TransactionsPage.Content = null;
        AccountsPage.Content = null;
        LoansPage.Content = null;
        InvestmentsPage.Content = null;
        BudgetsPage.Content = null;
        SavingsGoalsPage.Content = null;
        ReportsPage.Content = null;
        RecurringPlansPage.Content = null;
        PaymentCalendarPage.Content = null;
        SettingsPage.Content = null;

        _tabDataVersions.Clear();
        _services.DataVersion.MarkDirty("database-restored");
        LoadWorkspacePicker(_workspaceContext.WorkspaceId);
        SyncSecurityUi();
        LoadDashboard();
        _tabDataVersions["overview"] = _services.DataVersion.CurrentVersion;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_pageHistory.TryGoBack(out var page)) ShowPage(page);
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (_pageHistory.TryGoForward(out var page)) ShowPage(page);
    }

    private void NavigateTo(string page)
    {
        if (!_pageHistory.Navigate(page)) return;
        ShowPage(page);
    }

    private void ShowPage(string page)
    {
        var pageControl = page switch
        {
            "transactions" => (UIElement)TransactionsPage, "accounts" => AccountsPage,
            "loans" => LoansPage, "investments" => InvestmentsPage,
            "budgets" => BudgetsPage, "savings-goals" => SavingsGoalsPage,
            "reports" => ReportsPage, "recurring" => RecurringPlansPage,
            "calendar" => PaymentCalendarPage, "settings" => SettingsPage, _ => OverviewPage
        };
        HideAllExcept(pageControl);
        SetNavigationSelection(page);
        UpdateWindowTitle();

        try
        {
            var dataVersion = _services.DataVersion.CurrentVersion;
            var isStale = !_tabDataVersions.TryGetValue(page, out var loadedVersion) || loadedVersion != dataVersion;

            switch (page)
            {
                case "overview":
                    if (isStale)
                    {
                        LoadDashboard();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "transactions":
                    if (TransactionsPage.Content is not TransactionsView transactions)
                    {
                        transactions = new TransactionsView(_services);
                        transactions.RecordsChanged += RefreshWorkspaceData;
                        TransactionsPage.Content = transactions;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        transactions.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "accounts":
                    if (AccountsPage.Content is not AccountsView accounts)
                    {
                        accounts = new AccountsView(_services);
                        accounts.RecordsChanged += RefreshWorkspaceData;
                        AccountsPage.Content = accounts;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        accounts.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "loans":
                    if (LoansPage.Content is not LoansAndDebtsView loans)
                    {
                        loans = new LoansAndDebtsView(_services);
                        loans.RecordsChanged += RefreshWorkspaceData;
                        LoansPage.Content = loans;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        loans.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "investments":
                    if (InvestmentsPage.Content is not InvestmentsView investments)
                    {
                        investments = new InvestmentsView(_services);
                        investments.RecordsChanged += RefreshWorkspaceData;
                        InvestmentsPage.Content = investments;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        investments.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "budgets":
                    if (BudgetsPage.Content is not BudgetsView budgets)
                    {
                        budgets = new BudgetsView(_services);
                        budgets.RecordsChanged += RefreshWorkspaceData;
                        BudgetsPage.Content = budgets;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        budgets.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "savings-goals":
                    if (SavingsGoalsPage.Content is not SavingsGoalsView goals)
                    {
                        goals = new SavingsGoalsView(_services);
                        goals.RecordsChanged += RefreshWorkspaceData;
                        SavingsGoalsPage.Content = goals;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        goals.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "reports":
                    if (ReportsPage.Content is not ReportsView reports)
                    {
                        reports = new ReportsView(_services);
                        reports.RecordsChanged += RefreshWorkspaceData;
                        ReportsPage.Content = reports;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        reports.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "recurring":
                    if (RecurringPlansPage.Content is not RecurringPlansView recurring)
                    {
                        recurring = new RecurringPlansView(_services);
                        recurring.RecordsChanged += RefreshWorkspaceData;
                        RecurringPlansPage.Content = recurring;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        recurring.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "calendar":
                    if (PaymentCalendarPage.Content is not PaymentCalendarView calendar)
                    {
                        calendar = new PaymentCalendarView(_services);
                        calendar.RecordsChanged += RefreshWorkspaceData;
                        PaymentCalendarPage.Content = calendar;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        calendar.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
                case "settings":
                    if (SettingsPage.Content is not SettingsView settings)
                    {
                        settings = new SettingsView(_services);
                        settings.DatabaseRestored += HandleDatabaseRestored;
                        settings.PreferencesChanged += RefreshWorkspaceData;
                        settings.SecuritySettingsChanged += SyncSecurityUi;
                        settings.DemoWorkspaceChanged += HandleDemoWorkspaceChanged;
                        SettingsPage.Content = settings;
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    else if (isStale)
                    {
                        settings.Refresh();
                        TabRefreshCount++;
                        _tabDataVersions[page] = _services.DataVersion.CurrentVersion;
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"{PageLabel(page)} ekranı açılamadı.\n\nAyrıntı: {ex.Message}", PageLabel(page), MessageBoxButton.OK, MessageBoxImage.Error);
            _pageHistory.Reset("overview");
            ShowPage("overview");
            return;
        }

        AnimateContentHostTransition(page, pageControl);
    }

    private void AnimateContentHostTransition(string page, UIElement pageControl)
    {
        if (ContentHost is null || ContentHostTransform is null)
            return;

        if (string.Equals(_lastAnimatedPage, page, StringComparison.Ordinal))
            return;

        var isFirstPage = _lastAnimatedPage is null;
        _lastAnimatedPage = page;
        var seq = ++_tabEntranceSeq;

        MotionHelper.StopActiveAnimations(_lastEntranceRoot);

        ContentHost.BeginAnimation(OpacityProperty, null);
        ContentHostTransform.BeginAnimation(TranslateTransform.YProperty, null);
        ContentHost.Opacity = 1d;
        ContentHostTransform.Y = 0d;

        var activeView = pageControl is ContentControl { Content: UIElement inner } ? inner : pageControl;
        _lastEntranceRoot = activeView;

        // Keep unshown startup frame at crisp settled opacity/offset
        if (isFirstPage || !IsLoaded)
            return;

        if (MotionHelper.ShouldSkipAnimations)
        {
            MotionHelper.PlayTabEntrance(activeView, _services.AppSecurityService.IsPrivacyModeEnabled, page);
            return;
        }

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (seq != _tabEntranceSeq)
                return;
            var currentTarget = pageControl is ContentControl { Content: UIElement content } ? content : pageControl;
            _lastEntranceRoot = currentTarget;
            MotionHelper.PlayTabEntrance(currentTarget, _services.AppSecurityService.IsPrivacyModeEnabled, page);
        }));
    }

    private void StartBreathingAurora()
    {
        if (AuroraBackdrop is not null)
            AuroraBackdrop.Visibility = ThemeManager.IsLightActive ? Visibility.Collapsed : Visibility.Visible;

        if (MotionHelper.ShouldSkipAnimations || ThemeManager.IsLightActive || !IsLoaded || WindowState == WindowState.Minimized)
        {
            StopBreathingAurora();
            return;
        }

        if (AuroraLayer1 is null || AuroraLayer2 is null || AuroraLayer3 is null || AuroraLayer4 is null)
            return;

        AnimateAuroraLayer(AuroraLayer1, AuroraTransform1, 0.36, 0.56, -18, 22, -10, 14, 11.5);
        AnimateAuroraLayer(AuroraLayer2, AuroraTransform2, 0.34, 0.52, 16, -20, 8, -12, 13.0);
        AnimateAuroraLayer(AuroraLayer3, AuroraTransform3, 0.26, 0.42, -14, 18, 12, -10, 14.0);
        AnimateAuroraLayer(AuroraLayer4, AuroraTransform4, 0.22, 0.38, 14, -16, -10, 12, 15.0);
    }

    private static void AnimateAuroraLayer(
        UIElement layer,
        TranslateTransform transform,
        double fromOpacity,
        double toOpacity,
        double fromX,
        double toX,
        double fromY,
        double toY,
        double seconds)
    {
        var ease = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
        var duration = TimeSpan.FromSeconds(seconds);

        layer.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(fromOpacity, toOpacity, duration)
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = ease
        });
        transform.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(fromX, toX, duration)
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = ease
        });
        transform.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(fromY, toY, duration)
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = ease
        });
    }

    private void StopBreathingAurora()
    {
        if (AuroraLayer1 is null || AuroraLayer2 is null || AuroraLayer3 is null || AuroraLayer4 is null)
            return;

        AuroraLayer1.BeginAnimation(OpacityProperty, null);
        AuroraLayer1.Opacity = 0.48;
        AuroraLayer2.BeginAnimation(OpacityProperty, null);
        AuroraLayer2.Opacity = 0.44;
        AuroraLayer3.BeginAnimation(OpacityProperty, null);
        AuroraLayer3.Opacity = 0.34;
        AuroraLayer4.BeginAnimation(OpacityProperty, null);
        AuroraLayer4.Opacity = 0.30;

        foreach (var tr in new[] { AuroraTransform1, AuroraTransform2, AuroraTransform3, AuroraTransform4 })
        {
            if (tr is null) continue;
            tr.BeginAnimation(TranslateTransform.XProperty, null);
            tr.BeginAnimation(TranslateTransform.YProperty, null);
            tr.X = 0d;
            tr.Y = 0d;
        }
    }

    private void SetNavigationSelection(string page)
    {
        Set(OverviewNavButton, page == "overview");
        Set(TransactionsNavButton, page == "transactions");
        Set(AccountsNavButton, page == "accounts");
        Set(LoansNavButton, page == "loans");
        Set(InvestmentsNavButton, page == "investments");
        Set(BudgetsNavButton, page == "budgets");
        Set(SavingsGoalsNavButton, page == "savings-goals");
        Set(ReportsNavButton, page == "reports");
        Set(RecurringPlansNavButton, page == "recurring");
        Set(PaymentCalendarNavButton, page == "calendar");
        Set(SettingsNavButton, page == "settings");
        MoveActiveNavPill(page, animate: IsLoaded && !MotionHelper.ShouldSkipAnimations);

        static void Set(Button button, bool selected)
        {
            button.Tag = selected ? "Active" : null;
        }
    }

    private Button ResolveNavButton(string page) => page switch
    {
        "transactions" => TransactionsNavButton,
        "accounts" => AccountsNavButton,
        "loans" => LoansNavButton,
        "investments" => InvestmentsNavButton,
        "budgets" => BudgetsNavButton,
        "savings-goals" => SavingsGoalsNavButton,
        "reports" => ReportsNavButton,
        "recurring" => RecurringPlansNavButton,
        "calendar" => PaymentCalendarNavButton,
        "settings" => SettingsNavButton,
        _ => OverviewNavButton
    };

    private void MoveActiveNavPill(string page, bool animate)
    {
        if (ActiveNavPill is null || ActiveNavPillTransform is null || SidebarNavHost is null)
            return;

        var targetBtn = ResolveNavButton(page);
        if (targetBtn is null || targetBtn.Visibility != Visibility.Visible)
            return;

        try
        {
            if (targetBtn.ActualHeight <= 0 || SidebarNavHost.ActualHeight <= 0)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => MoveActiveNavPill(page, animate: false)));
                return;
            }

            var topLeft = targetBtn.TranslatePoint(new Point(0, 0), SidebarNavHost);
            ActiveNavPill.Height = targetBtn.ActualHeight;

            if (!animate)
            {
                ActiveNavPillTransform.BeginAnimation(TranslateTransform.YProperty, null);
                ActiveNavPillTransform.Y = topLeft.Y;
                return;
            }

            var slide = new System.Windows.Media.Animation.DoubleAnimation(topLeft.Y, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new System.Windows.Media.Animation.BackEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut,
                    Amplitude = 0.20
                }
            };
            ActiveNavPillTransform.BeginAnimation(TranslateTransform.YProperty, slide);
        }
        catch (InvalidOperationException)
        {
            // Layout not yet connected during early initialization
        }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        // WM_GETMINMAXINFO constrains the maximized bounds cleanly to rcWork at any DPI, so zero extra outer inset is needed.
        RootShellGrid.Margin = new Thickness(0);
        if (MaximizeIconPath is not null)
        {
            MaximizeIconPath.Data = Geometry.Parse(maximized
                ? "M7,9 H15 V17 H7 Z M10,9 V6 H18 V14 H15"
                : "M5,5 H19 V19 H5 Z");
        }
        if (WindowState == WindowState.Minimized)
            StopBreathingAurora();
        else
            StartBreathingAurora();
        if (MaximizeRestoreButton is not null)
            MaximizeRestoreButton.ToolTip = maximized ? "Önceki Boyuta Döndür" : "Ekranı Kapla";
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeRestoreWindow_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
        => Close();

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        SidebarColumn.Width = new GridLength(_sidebarCollapsed ? 68 : 215);
        BrandText.Visibility = WorkspacePanel.Visibility = SidebarFooter.Visibility =
            GeneralSectionLabel.Visibility = ManagementSectionLabel.Visibility =
                _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarToggleButton.Content = CreateVectorIcon(
            _sidebarCollapsed ? "Icon.ChevronRight" : "Icon.ChevronLeft", 14,
            (Brush)FindResource("Theme.Muted"));
        SidebarToggleButton.ToolTip = _sidebarCollapsed ? "Menüyü genişlet" : "Menüyü daralt";
        RefreshSidebarNavContent();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => MoveActiveNavPill(_pageHistory.Current, animate: false)));
    }

    private void RefreshSidebarNavContent()
    {
        var nav = new (Button Button, string IconKey, string Label)[]
        {
            (OverviewNavButton, "Icon.Overview", LocalizationManager.GetString("Str.Nav.Overview", "Genel Bakış")),
            (TransactionsNavButton, "Icon.Transactions", LocalizationManager.GetString("Str.Nav.Transactions", "İşlemler")),
            (AccountsNavButton, "Icon.Accounts", LocalizationManager.GetString("Str.Nav.Accounts", "Hesaplar")),
            (LoansNavButton, "Icon.Budgets", LocalizationManager.GetString("Str.Nav.Loans", "Krediler & Borç")),
            (InvestmentsNavButton, "Icon.TrendingUp", LocalizationManager.GetString("Str.Nav.Investments", "Yatırımlar")),
            (BudgetsNavButton, "Icon.Budgets", LocalizationManager.GetString("Str.Nav.Budgets", "Bütçeler")),
            (SavingsGoalsNavButton, "Icon.Goals", LocalizationManager.GetString("Str.Nav.Goals", "Birikim Hedefleri")),
            (ReportsNavButton, "Icon.Reports", LocalizationManager.GetString("Str.Nav.Reports", "Raporlar")),
            (RecurringPlansNavButton, "Icon.Recurring", LocalizationManager.GetString("Str.Nav.Recurring", "Düzenli İşlemler")),
            (PaymentCalendarNavButton, "Icon.Calendar", LocalizationManager.GetString("Str.Nav.Calendar", "Ödeme Takvimi")),
            (SettingsNavButton, "Icon.Customize", LocalizationManager.GetString("Str.Nav.Settings", "Ayarlar & Yedekler"))
        };
        foreach (var item in nav)
        {
            item.Button.Content = BuildNavContent(item.Button, item.IconKey, item.Label, _sidebarCollapsed);
            item.Button.HorizontalContentAlignment = _sidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            item.Button.ToolTip = _sidebarCollapsed ? item.Label : null;
            item.Button.Padding = _sidebarCollapsed ? new Thickness(0, 10, 0, 10) : new Thickness(12, 10, 12, 10);
        }
    }

    private FrameworkElement BuildNavContent(Button owner, string iconKey, string label, bool collapsed)
    {
        var icon = CreateVectorIcon(iconKey, collapsed ? 17 : 16, owner);
        if (collapsed) return icon;
        icon.Margin = new Thickness(0, 0, 11, 0);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private Viewbox CreateVectorIcon(string resourceKey, double size, object foregroundSource)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = (Geometry)FindResource(resourceKey),
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        if (foregroundSource is Brush brush)
        {
            path.Stroke = brush;
        }
        else if (foregroundSource is FrameworkElement element)
        {
            path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = element });
        }

        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    private void HideAllExcept(UIElement page)
    {
        OverviewPage.Visibility = page == OverviewPage ? Visibility.Visible : Visibility.Collapsed;
        TransactionsPage.Visibility = page == TransactionsPage ? Visibility.Visible : Visibility.Collapsed;
        AccountsPage.Visibility = page == AccountsPage ? Visibility.Visible : Visibility.Collapsed;
        LoansPage.Visibility = page == LoansPage ? Visibility.Visible : Visibility.Collapsed;
        InvestmentsPage.Visibility = page == InvestmentsPage ? Visibility.Visible : Visibility.Collapsed;
        BudgetsPage.Visibility = page == BudgetsPage ? Visibility.Visible : Visibility.Collapsed;
        SavingsGoalsPage.Visibility = page == SavingsGoalsPage ? Visibility.Visible : Visibility.Collapsed;
        ReportsPage.Visibility = page == ReportsPage ? Visibility.Visible : Visibility.Collapsed;
        RecurringPlansPage.Visibility = page == RecurringPlansPage ? Visibility.Visible : Visibility.Collapsed;
        PaymentCalendarPage.Visibility = page == PaymentCalendarPage ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == SettingsPage ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reminder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PaymentReminder reminder })
        {
            PaymentCalendar_Click(sender, e);
            if (PaymentCalendarPage.Content is PaymentCalendarView calendar)
                calendar.OpenOccurrence(reminder.Occurrence.PlanId, reminder.Occurrence.ScheduledDate);
        }
    }
    private void Soon_Click(object sender, RoutedEventArgs e) => ThemedMessageDialog.Show(this, "Bu bölüm sonraki aşamada hazırlanacak.", "Yakında", MessageBoxButton.OK, MessageBoxImage.Information);
    private void LoadDashboard()
    {
        _dashboardViewModel.Refresh();
        RenderFromDashboardViewModel();
        RefreshAlertCenter();
    }

    private void RenderFromDashboardViewModel()
    {
        var vm = _dashboardViewModel;
        BalanceText.Text = Money(vm.CumulativeNetBalance);
        IncomeText.Text = Money(vm.TotalIncome);
        ExpenseText.Text = Money(vm.TotalExpense);
        MonthNetText.Text = Money(vm.CurrentMonthNet);

        var savingsRate = vm.TotalIncome > 0m ? (vm.TotalIncome - vm.TotalExpense) / vm.TotalIncome * 100m : 0m;
        var netPositive = vm.CumulativeNetBalance >= 0m;
        BalancePillBorder.Background = (Brush)FindResource(netPositive ? "Theme.AccentSurface" : "Theme.ExpenseSurface");
        BalancePillText.Foreground = (Brush)FindResource(netPositive ? "Theme.AccentHover" : "Theme.Expense");
        BalancePillText.Text = vm.TotalIncome > 0m ? $"%{(savingsRate >= 0m ? savingsRate : 0m):0} Tasarruf" : "Net";
        BalanceSubText.Text = $"{vm.ActiveAccounts.Count} aktif hesap · kümülatif bakiye";

        var txIncomeCount = vm.Transactions.Count(t => string.Equals(t.Type, "Gelir", StringComparison.OrdinalIgnoreCase));
        var txExpenseCount = vm.Transactions.Count(t => string.Equals(t.Type, "Gider", StringComparison.OrdinalIgnoreCase));
        IncomePillText.Text = $"↗ {txIncomeCount} giriş";
        IncomeSubText.Text = vm.InvestmentSummary is { HoldingCount: > 0 } ? $"Portföy: {vm.InvestmentSummary.HoldingCount} pozisyon" : "Tüm dönem toplam gelir";
        ExpensePillText.Text = $"↘ {txExpenseCount} çıkış";
        ExpenseSubText.Text = vm.CategoryExpenses.Count > 0 ? $"En yüksek: {vm.CategoryExpenses[0].Category}" : "Tüm dönem toplam gider";

        var monthPositive = vm.CurrentMonthNet >= 0m;
        MonthNetPillBorder.Background = (Brush)FindResource(monthPositive ? "Theme.IncomeSurface" : "Theme.ExpenseSurface");
        MonthNetPillText.Foreground = (Brush)FindResource(monthPositive ? "Theme.Income" : "Theme.Expense");
        MonthNetPillText.Text = monthPositive ? "Artıda" : "Ekside";
        MonthNetText.Foreground = (Brush)FindResource(monthPositive ? "Theme.TextPrimary" : "Theme.Expense");

        var recent = vm.RecentTransactions.Select(x => new RecentDashboardRow(
            x.Type, x.Description, $"{x.Category} · {x.Date.ToString("dd MMM", Tr)}",
            (x.Type == "Gelir" ? "+" : "-") + Money(x.Amount),
            x.Type == "Gelir" ? "↗" : "↘",
            x.Type == "Gelir" ? (Brush)FindResource("Theme.Income") : (Brush)FindResource("Theme.Expense"),
            x.Type == "Gelir" ? (Brush)FindResource("Theme.IncomeSurface") : (Brush)FindResource("Theme.ExpenseSurface"))).ToList();
        RecentGrid.ItemsSource = recent;
        RecentEmptyText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DrawCategories(vm.CategoryExpenses.Select(c => (c.Category, c.Amount)).ToList());

        var goalRows = vm.Goals.Select(x => new GoalRow(
            x.Name,
            "Biriken: " + Money(x.Saved),
            Money(x.Target),
            Money(Math.Max(0m, x.Target - x.Saved)),
            x.Target <= 0 ? 0 : (double)Math.Clamp(x.Saved / x.Target * 100m, 0, 100))).ToList();
        GoalsList.ItemsSource = goalRows;
        GoalsEmptyState.Visibility = goalRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DrawCashflow();

        var reminders = vm.ReminderSummary.UpcomingReminders
            .Select(x => new PaymentReminder(x, x.EffectiveDate.ToString("dd MMM", Tr), x.PlanName, x.Category, Money(x.Amount),
                $"{x.PlanName}, {x.EffectiveDate.ToString("d MMMM yyyy", Tr)}, {Money(x.Amount)} ödeme ayrıntılarını aç"))
            .ToList();
        ReminderSummaryText.Text = vm.ReminderSummary.SummaryText;
        ReminderList.ItemsSource = reminders;
        ReminderEmptyText.Visibility = reminders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (vm.HasLoadError)
        {
            AccountSummaryList.ItemsSource = BudgetSummaryList.ItemsSource = InvestmentSummaryList.ItemsSource = null;
            AccountSummaryEmptyState.Visibility = BudgetSummaryEmpty.Visibility = InvestmentSummaryEmptyState.Visibility = Visibility.Visible;
            InvestmentSummaryContent.Visibility = Visibility.Collapsed;
            StatusText.Text = vm.StatusMessage;
            return;
        }

        var accounts = vm.ActiveAccounts
            .Select(account => new AccountSummaryRow(
                account.Name,
                account.Type switch
                {
                    FinancialAccountType.Cash => "Nakit · " + account.CurrencyCode,
                    FinancialAccountType.Bank => "Banka · " + account.CurrencyCode,
                    _ => "Kart borcu · " + account.CurrencyCode
                },
                FormatCurrency(account.Type == FinancialAccountType.CreditCard ? account.Debt : account.Balance, account.CurrencyCode),
                account.Type == FinancialAccountType.CreditCard
                    ? $"Limit {FormatCurrency(account.CreditLimit, account.CurrencyCode)} · Kullanılabilir {FormatCurrency(account.AvailableCredit, account.CurrencyCode)}"
                    : string.IsNullOrWhiteSpace(account.BankName) ? account.CurrencyCode + " hesabı" : account.BankName,
                account.Type == FinancialAccountType.CreditCard ? "▱" : account.Type == FinancialAccountType.Bank ? "▥" : "◉",
                account.Type == FinancialAccountType.CreditCard ? (Brush)FindResource("Theme.Expense") : account.Type == FinancialAccountType.Bank ? (Brush)FindResource("Theme.Info") : (Brush)FindResource("Theme.Success"),
                AccountSurface(account.Type),
                $"{account.Name}, {account.Type switch { FinancialAccountType.Cash => "nakit hesabı", FinancialAccountType.Bank => "banka hesabı", _ => "kredi kartı borcu" }}, {FormatCurrency(account.Type == FinancialAccountType.CreditCard ? account.Debt : account.Balance, account.CurrencyCode)}"))
            .ToList();

        AccountSummaryList.ItemsSource = accounts;
        AccountSummaryCaption.Text = accounts.Count == 0
            ? "Bu çalışma alanındaki aktif hesaplar"
            : $"Aktif hesaplar · {accounts.Count} gösteriliyor · kart borcu varlık bakiyesine eklenmez";
        AccountSummaryEmptyText.Text = vm.SupportsAccountsSchema
            ? "Bu çalışma alanında aktif hesap yok."
            : "Hesap özeti için şema 2 desteği gerekir.";
        AccountSummaryEmptyState.Visibility = accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var budgets = vm.CurrentMonthBudgets
            .Select(budget =>
            {
                var ratio = budget.LimitAmount > 0 ? budget.SpentAmount / budget.LimitAmount : 0m;
                var percent = Math.Clamp((double)(ratio * 100m), 0d, 100d);
                var accent = ratio >= 1m ? (Brush)FindResource("Theme.Danger")
                    : ratio >= 0.7m ? (Brush)FindResource("Theme.Warning")
                    : (Brush)FindResource("Theme.AccentPrimary");
                var usage = ratio >= 1m ? $"{ratio.ToString("P0", Tr)} · aşıldı" : ratio.ToString("P0", Tr);
                return new BudgetSummaryRow(budget.Category, Money(budget.SpentAmount), Money(budget.LimitAmount), Money(budget.LimitAmount - budget.SpentAmount), usage, percent, accent);
            })
            .ToList();

        BudgetSummaryList.ItemsSource = budgets;
        BudgetSummaryEmpty.Text = "Bu ay için kayıtlı bütçe yok.";
        BudgetSummaryEmpty.Visibility = budgets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (vm.InvestmentSummary is null)
        {
            InvestmentSummaryList.ItemsSource = null;
            InvestmentSummaryContent.Visibility = Visibility.Collapsed;
            InvestmentSummaryEmptyState.Visibility = Visibility.Visible;
            InvestmentSummaryCaption.Text = "Bu çalışma alanındaki yatırım pozisyonları";
        }
        else
        {
            var inv = vm.InvestmentSummary;
            var portfolio = inv.Portfolio;
            var activeCurrency = inv.ActiveCurrency;
            InvestmentSummaryContent.Visibility = Visibility.Visible;
            InvestmentSummaryEmptyState.Visibility = Visibility.Collapsed;
            InvestmentSummaryCaption.Text = $"{inv.HoldingCount} pozisyon · {string.Join(", ", inv.Currencies)}";

            OverviewInvestmentValueText.Text = FormatCurrency(portfolio.TotalMarketValue, activeCurrency);
            if (portfolio.ByCurrency.Count > 1 || (inv.ConsolidatedTry is { ConvertedCurrencyCount: > 0 } consolidatedSingle && !string.Equals(consolidatedSingle.BaseCurrency, activeCurrency, StringComparison.OrdinalIgnoreCase)))
            {
                var others = portfolio.ByCurrency
                    .Where(c => !c.CurrencyCode.Equals(activeCurrency, StringComparison.OrdinalIgnoreCase))
                    .Select(c => FormatCurrency(c.TotalMarketValue, c.CurrencyCode))
                    .ToList();
                var consolidatedSuffix = inv.ConsolidatedTry is { ConvertedCurrencyCount: > 0 } consolidated
                    && (portfolio.ByCurrency.Count > 1 || !string.Equals(consolidated.BaseCurrency, activeCurrency, StringComparison.OrdinalIgnoreCase))
                    ? $" · Konsolide ≈ {FormatCurrency(consolidated.ConsolidatedAmount, consolidated.BaseCurrency)}"
                    : string.Empty;
                OverviewInvestmentCurrencyNote.Text = others.Count > 0
                    ? $"{activeCurrency} · Ayrıca: {string.Join(" · ", others)}{consolidatedSuffix}"
                    : $"{activeCurrency}{consolidatedSuffix}";
            }
            else
            {
                OverviewInvestmentCurrencyNote.Text = $"{activeCurrency} güncel piyasa değeri";
            }

            var profitSign = portfolio.TotalProfitLoss > 0m ? "+" : string.Empty;
            OverviewInvestmentProfitText.Text = $"{profitSign}{FormatCurrency(portfolio.TotalProfitLoss, activeCurrency)}";
            OverviewInvestmentReturnText.Text = $"{profitSign}{portfolio.TotalReturnPercent:0.#}%";
            OverviewInvestmentBreakdownText.Text = $"{portfolio.HoldingCount} varlık · {portfolio.ProfitableCount} kârda · {portfolio.LossCount} zararda";

            if (portfolio.TotalProfitLoss >= 0m)
            {
                var inc = (Brush)FindResource("Theme.Income");
                OverviewInvestmentProfitText.Foreground = inc;
                OverviewInvestmentReturnPill.Background = (Brush)FindResource("Theme.IncomeSurface");
                OverviewInvestmentReturnText.Foreground = inc;
            }
            else
            {
                var exp = (Brush)FindResource("Theme.Expense");
                OverviewInvestmentProfitText.Foreground = exp;
                OverviewInvestmentReturnPill.Background = (Brush)FindResource("Theme.ExpenseSurface");
                OverviewInvestmentReturnText.Foreground = exp;
            }

            InvestmentSummaryList.ItemsSource = inv.TopHoldings
                .Select(h =>
                {
                    var pos = h.ProfitLoss >= 0m;
                    var sign = h.ProfitLoss > 0m ? "+" : string.Empty;
                    var accent = (Brush)new BrushConverter().ConvertFromString(InvestmentAssetTypes.ToAccentHex(h.AssetType))!;
                    var pillBg = (Brush)FindResource(pos ? "Theme.IncomeSurface" : "Theme.ExpenseSurface");
                    var pillFg = (Brush)FindResource(pos ? "Theme.Income" : "Theme.Expense");
                    return new InvestmentSummaryRow(
                        h.Symbol,
                        h.Name,
                        FormatCurrency(h.MarketValue, h.CurrencyCode),
                        $"{sign}{h.ReturnPercent:0.#}%",
                        $"{sign}{FormatCurrency(h.ProfitLoss, h.CurrencyCode)}",
                        accent,
                        pillBg,
                        pillFg,
                        pillFg);
                })
                .ToList();

            DrawDashboardPortfolioGrowth(inv.PortfolioHistory);
        }

        if (DashboardHealthScoreText is not null && vm.HealthScore is { } health)
        {
            DashboardHealthScoreText.Text = health.HasInsufficientData
                ? "Sağlık Skoru: —/100 (Veri bekleniyor)"
                : $"Sağlık Skoru: {health.OverallScore}/100 ({health.GradeLabel}) · {health.EmergencyRunwayMonths:0.#} ay fon";
        }
        else if (DashboardHealthScoreText is not null)
        {
            DashboardHealthScoreText.Text = "Sağlık Skoru: —/100";
        }

        if (OnboardingCard is not null)
        {
            OnboardingCard.Visibility = vm.IsWorkspaceEmpty && _workspaceContext.Selected.Id > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            OnboardingExploreDemoButton.IsEnabled = _workspaceContext.IsWorkspaceFeatureEnabled;
        }

        RenderDashboardSmartInsights(vm);

        StatusText.Text = vm.StatusMessage;
        _tabDataVersions["overview"] = _services.DataVersion.CurrentVersion;

        static Brush AccountSurface(FinancialAccountType type) =>
            AccountSurfaceHelper(type);
    }

    private void RenderDashboardSmartInsights(DashboardViewModel vm)
    {
        if (DashboardSmartInsightsCard is null || DashboardSmartCardsList is null || DashboardDiscoveredSubsList is null)
            return;

        var smart = vm.SmartInsights;
        if (smart is null || (smart.Cards.Count == 0 && smart.DiscoveredSubscriptions.Count == 0))
        {
            DashboardSmartInsightsCard.Visibility = Visibility.Collapsed;
            return;
        }

        DashboardSmartInsightsCard.Visibility = Visibility.Visible;
        var privacy = _services.AppSecurityService.IsPrivacyModeEnabled;
        DashboardSmartInsightsCaption.Text = $"{smart.Anomalies.Count} anomali · {smart.DiscoveredSubscriptions.Count} keşfedilen abonelik · yerel analiz";

        DashboardSmartCardsList.ItemsSource = smart.Cards.Take(3).Select(c => new DashboardInsightCardVm(
            c.Title,
            privacy ? $"{c.CategoryTag} sinyali (Gizlilik Modu açık)" : c.Detail,
            c.Severity switch
            {
                FinancialInsightSeverity.Positive => (Brush)FindResource("Theme.Income"),
                FinancialInsightSeverity.Critical => (Brush)FindResource("Theme.Expense"),
                FinancialInsightSeverity.Warning => (Brush)FindResource("Theme.Warning"),
                _ => (Brush)FindResource("Theme.ElectricBlue")
            })).ToList();

        var subRows = smart.DiscoveredSubscriptions.Take(3).Select(s => new DashboardDiscoveredSubVm(
            s,
            $"{s.Description} ({s.Category})",
            $"Ort. {Money(s.AverageAmount)} · ~{s.AverageIntervalDays} gün aralık ({s.OccurrenceCount} tekrar)")).ToList();
        DashboardDiscoveredSubsList.ItemsSource = subRows;
        DashboardNoSubsText.Visibility = subRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DashboardConvertSubscription_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DiscoveredSubscription sub })
            return;

        try
        {
            _dashboardViewModel.ConvertDiscoveredSubscription(sub);
            RefreshWorkspaceData();
            StatusText.Text = $"'{sub.Description}' düzenli plana dönüştürüldü.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Düzenli plan oluşturulamadı.\n\n{ex.Message}",
                "Abonelik Dönüştürme", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnboardingAddAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var selectedCur = (OnboardingCurrencyCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();
            if (!string.IsNullOrWhiteSpace(selectedCur))
            {
                var prefs = _services.AppPreferenceStore.Load();
                _services.AppPreferenceStore.Save(prefs with { BaseCurrency = selectedCur });
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Baz para birimi güncellenemedi: {ex.Message}";
        }

        NavigateTo("accounts");
    }

    private void OnboardingExploreDemo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var demoId = _services.CreateDemoWorkspaceSeeder().SeedOrResetDemoWorkspace();
            HandleDemoWorkspaceChanged(demoId);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Demo çalışma alanı oluşturulamadı.\n\n{ex.Message}",
                "Demo Çalışma Alanı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void HandleDemoWorkspaceChanged(int? createdDemoWorkspaceId)
    {
        var targetId = createdDemoWorkspaceId ?? WorkspaceSchemaMigrator.DefaultWorkspaceId;
        LoadWorkspacePicker(targetId);
        if (WorkspacePicker.SelectedItem is WorkspaceRecord selected)
            _workspaceContext.Select(selected);
        else
            RefreshWorkspaceData();
    }

    private void OnPrivacyModeChanged()
    {
        MotionHelper.StopActiveAnimations();
        SyncSecurityUi();
        RefreshWorkspaceData();
    }

    private void SyncSecurityUi()
    {
        var privacy = _services.AppSecurityService.IsPrivacyModeEnabled;
        if (PrivacyModeButton is not null)
        {
            PrivacyModeButton.Background = (Brush)FindResource(privacy ? "Theme.AccentPrimary" : "Theme.ButtonBg");
            PrivacyModeButton.Foreground = (Brush)FindResource(privacy ? "Theme.PrimaryButtonFg" : "Theme.ButtonFg");
            PrivacyModeButton.ToolTip = privacy
                ? "Gizlilik Modu AÇIK (Ctrl+Shift+P ile kapat)"
                : "Gizlilik Modu: Tutarları Maskele (Ctrl+Shift+P)";
        }

        if (LockAppButton is not null)
        {
            var lockEnabled = _services.AppSecurityService.LoadStatus().IsLockEnabled;
            LockAppButton.Visibility = lockEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void PrivacyMode_Click(object sender, RoutedEventArgs e)
        => _services.AppSecurityService.TogglePrivacyMode();

    private void LockApp_Click(object sender, RoutedEventArgs e)
    {
        if (_services.AppSecurityService.LoadStatus().IsLockEnabled)
            ShowLockScreen();
    }

    private void ShowLockScreen()
    {
        if (LockScreenOverlay is null) return;
        LockPasswordBox.Password = string.Empty;
        LockErrorText.Visibility = Visibility.Collapsed;
        LockScreenOverlay.Visibility = Visibility.Visible;
        AlertCenterPopup.IsOpen = false;
        LockPasswordBox.Focus();
        System.Windows.Input.Keyboard.Focus(LockPasswordBox);
    }

    private void UnlockButton_Click(object sender, RoutedEventArgs e) => TryUnlock();

    private void LockPasswordBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            TryUnlock();
        }
    }

    private void TryUnlock()
    {
        var result = _services.AppSecurityService.VerifySecret(LockPasswordBox.Password);
        if (result.Succeeded)
        {
            LockPasswordBox.Password = string.Empty;
            LockErrorText.Visibility = Visibility.Collapsed;
            LockScreenOverlay.Visibility = Visibility.Collapsed;
            _lastUserActivityUtc = DateTime.UtcNow;
            return;
        }

        LockErrorText.Text = result.Message;
        LockErrorText.Visibility = Visibility.Visible;
        LockPasswordBox.Password = string.Empty;
        LockPasswordBox.Focus();
    }

    private void IdleLockTimer_Tick(object? sender, EventArgs e)
    {
        if (LockScreenOverlay is null || LockScreenOverlay.Visibility == Visibility.Visible)
            return;

        var status = _services.AppSecurityService.LoadStatus();
        if (!status.IsLockEnabled || status.IdleTimeoutMinutes <= 0)
            return;

        if ((DateTime.UtcNow - _lastUserActivityUtc).TotalMinutes >= status.IdleTimeoutMinutes)
            ShowLockScreen();
    }

    private sealed record DashboardInsightCardVm(string Title, string Detail, Brush AccentBrush);
    private sealed record DashboardDiscoveredSubVm(DiscoveredSubscription Subscription, string Title, string Detail);

    private void DrawDashboardPortfolioGrowth(IReadOnlyList<PortfolioSnapshot>? history)
    {
        if (OverviewPortfolioGrowthStrip is null || OverviewPortfolioChartCanvas is null) return;
        OverviewPortfolioChartCanvas.Children.Clear();
        if (history is null || history.Count == 0)
        {
            OverviewPortfolioGrowthStrip.Visibility = Visibility.Collapsed;
            return;
        }

        OverviewPortfolioGrowthStrip.Visibility = Visibility.Visible;
        var latest = history[^1];
        var first = history[0];
        if (history.Count >= 2 && first.TotalMarketValue > 0m)
        {
            var delta = latest.TotalMarketValue - first.TotalMarketValue;
            var pct = (delta / first.TotalMarketValue) * 100m;
            var sign = delta > 0m ? "+" : string.Empty;
            OverviewPortfolioGrowthText.Text = $"{FormatCurrency(latest.TotalMarketValue, latest.BaseCurrency)} ({sign}{pct:0.#}%)";
        }
        else
        {
            OverviewPortfolioGrowthText.Text = FormatCurrency(latest.TotalMarketValue, latest.BaseCurrency);
        }

        var w = OverviewPortfolioChartCanvas.ActualWidth > 40 ? OverviewPortfolioChartCanvas.ActualWidth : 440d;
        const double h = 42d;
        const double padX = 6d;
        const double padY = 5d;
        var usableW = Math.Max(40d, w - padX * 2d);
        var usableH = Math.Max(14d, h - padY * 2d);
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
            var x = history.Count == 1 ? padX + usableW / 2d : padX + (usableW * i / (history.Count - 1));
            var yVal = padY + usableH - ((double)(history[i].TotalMarketValue - minVal) / span) * usableH;
            var yCost = padY + usableH - ((double)(history[i].TotalCost - minVal) / span) * usableH;
            valuePts.Add(new Point(x, yVal));
            costPts.Add(new Point(x, yCost));
        }

        var portfolioStroke = (Brush)FindResource("Theme.ChartPortfolioStroke");
        var portfolioFill = (Brush)FindResource("Theme.ChartPortfolioFill");

        if (history.Count >= 2)
        {
            var areaPts = new PointCollection { new Point(valuePts[0].X, padY + usableH) };
            foreach (var pt in valuePts) areaPts.Add(pt);
            areaPts.Add(new Point(valuePts[^1].X, padY + usableH));
            OverviewPortfolioChartCanvas.Children.Add(new Polygon
            {
                Points = areaPts,
                Fill = portfolioFill
            });
            OverviewPortfolioChartCanvas.Children.Add(new Polyline
            {
                Points = costPts,
                Stroke = (Brush)FindResource("Theme.TextMuted"),
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 3, 2 }
            });
            OverviewPortfolioChartCanvas.Children.Add(new Polyline
            {
                Points = valuePts,
                Stroke = portfolioStroke,
                StrokeThickness = 2.0
            });
        }

        var lastPt = valuePts[^1];
        var dot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = portfolioStroke
        };
        Canvas.SetLeft(dot, lastPt.X - 3d);
        Canvas.SetTop(dot, lastPt.Y - 3d);
        OverviewPortfolioChartCanvas.Children.Add(dot);
    }

    private static Brush AccountSurfaceHelper(FinancialAccountType type)
    {
        var (start, middle, end) = type switch
        {
            FinancialAccountType.CreditCard => (Color.FromRgb(38, 35, 50), Color.FromRgb(29, 27, 38), Color.FromRgb(21, 20, 28)),
            FinancialAccountType.Bank => (Color.FromRgb(28, 37, 52), Color.FromRgb(22, 29, 41), Color.FromRgb(17, 22, 30)),
            _ => (Color.FromRgb(20, 40, 31), Color.FromRgb(16, 31, 25), Color.FromRgb(13, 24, 20))
        };
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        brush.GradientStops.Add(new GradientStop(start, 0));
        brush.GradientStops.Add(new GradientStop(middle, .52));
        brush.GradientStops.Add(new GradientStop(end, 1));
        brush.Freeze();
        return brush;
    }

    private string FormatCurrency(decimal amount, string currency) =>
        _services.AppSecurityService.IsPrivacyModeEnabled
            ? _services.AppSecurityService.FormatMoney(amount, currency)
            : currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
                ? Money(amount)
                : $"{amount.ToString("N2", Tr)} {currency}";

    private string Money(decimal n) =>
        _services.AppSecurityService.IsPrivacyModeEnabled
            ? _services.AppSecurityService.FormatMoney(n, "TRY")
            : n.ToString("C2", Tr);

    private sealed record PaymentReminder(RecurringOccurrence Occurrence, string DateLabel, string Name, string Category, string Amount, string AccessibilityName);
    private sealed record AccountSummaryRow(string Name, string Type, string Balance, string Secondary, string Icon, Brush Accent, Brush Surface, string AccessibilityName);
    private sealed record RecentDashboardRow(string Type, string Description, string Detail, string Amount, string Icon, Brush Accent, Brush IconSurface);
    private sealed record BudgetSummaryRow(string Category, string Spent, string Limit, string Remaining, string Usage, double Progress, Brush Accent);
    private void CashflowPeriodBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            var monthCount = CashflowPeriodBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var selectedMonths)
                ? selectedMonths : 6;
            _dashboardViewModel.CashflowPeriodMonths = monthCount;
            DrawCashflow();
        }
    }

    private void CashflowCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsLoaded) DrawCashflow();
    }

    private void DrawCashflow()
    {
        if (CashflowCanvas.ActualWidth < 20 || CashflowCanvas.ActualHeight < 40) return;
        CashflowCanvas.Children.Clear();
        var width = CashflowCanvas.ActualWidth;
        var height = CashflowCanvas.ActualHeight;
        var monthCount = CashflowPeriodBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var selectedMonths)
            ? selectedMonths : 6;
        if (_dashboardViewModel.CashflowPeriodMonths != monthCount)
            _dashboardViewModel.CashflowPeriodMonths = monthCount;
        var sums = _dashboardViewModel.CashflowTrend;
        var periodLabel = $"son {monthCount} ay";
        var incomeTotal = sums.Sum(x => x.Income);
        var expenseTotal = sums.Sum(x => x.Expense);
        AutomationProperties.SetName(CashflowCanvas,
            $"Nakit akışı çizgi grafiği, {periodLabel}. Gelir toplamı {Money(incomeTotal)}, gider toplamı {Money(expenseTotal)}.");
        AutomationProperties.SetHelpText(CashflowCanvas,
            "Yatay eksen ayları, dikey eksen Türk lirası tutarlarını gösterir. Noktaların araç ipuçlarında aylık tutarlar bulunur.");
        var maximum = sums.SelectMany(x => new[] { x.Income, x.Expense }).DefaultIfEmpty().Max();
        if (maximum <= 0)
        {
            var empty = new TextBlock { Text = $"{periodLabel} gelir veya gider kaydı yok", Foreground = (Brush)FindResource("Theme.TextSecondary"),
                FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
            Canvas.SetLeft(empty, Math.Max(8, width / 2 - 155)); Canvas.SetTop(empty, Math.Max(8, height / 2 - 10));
            CashflowCanvas.Children.Add(empty);
            return;
        }

        var axisMaximum = NiceAxisMaximum(maximum * 1.12m);
        const double left = 56, right = 12, top = 12, bottomPadding = 28;
        var bottom = height - bottomPadding;
        var plotHeight = bottom - top;
        var plotWidth = Math.Max(1, width - left - right);
        var step = plotWidth / Math.Max(1, sums.Count);
        var incomeAnchors = new PointCollection();
        var expenseAnchors = new PointCollection();
        var axisLines = new List<Line>();
        var axisLabels = new List<TextBlock>();
        for (var tick = 0; tick <= 4; tick++)
        {
            var y = top + plotHeight * tick / 4d;
            var value = axisMaximum * (4 - tick) / 4m;
            var gridLine = new Line
            {
                X1 = left, Y1 = y, X2 = width - right, Y2 = y,
                Stroke = (Brush)FindResource("Theme.ChartGrid"),
                StrokeThickness = 1,
                Opacity = tick == 4 ? 0.55 : 0.28
            };
            if (tick < 4) gridLine.StrokeDashArray = new DoubleCollection { 3, 5 };
            axisLines.Add(gridLine);
            var label = new TextBlock { Text = ShortAmount(value), Foreground = (Brush)FindResource("Theme.TextMuted"),
                FontSize = 10, Width = left - 10, TextAlignment = TextAlignment.Right };
            AutomationProperties.SetName(label, $"Aylık grafik ekseni: {Money(value)}");
            Canvas.SetLeft(label, 0); Canvas.SetTop(label, y - 7); axisLabels.Add(label);
        }
        for (var index = 0; index < sums.Count; index++)
        {
            var item = sums[index];
            var center = left + step * (index + .5);
            var incomeY = bottom - (double)(item.Income / axisMaximum) * plotHeight;
            var expenseY = bottom - (double)(item.Expense / axisMaximum) * plotHeight;
            incomeAnchors.Add(new Point(center, incomeY));
            expenseAnchors.Add(new Point(center, expenseY));
        }

        var incomeSpline = SmoothSpline(incomeAnchors, top, bottom);
        var expenseSpline = SmoothSpline(expenseAnchors, top, bottom);

        AddArea(incomeSpline, (Brush)FindResource("Theme.ChartIncomeFill"));
        AddArea(expenseSpline, (Brush)FindResource("Theme.ChartExpenseFill"));
        foreach (var axisLine in axisLines) CashflowCanvas.Children.Add(axisLine);
        foreach (var axisLabel in axisLabels) CashflowCanvas.Children.Add(axisLabel);
        AddLine(incomeSpline, (Brush)FindResource("Theme.Income"), "Gelir serisi");
        AddLine(expenseSpline, (Brush)FindResource("Theme.Expense"), "Gider serisi");

        // Hover-only vertical crosshair & compact theme-aware tooltip (hidden on initial render)
        var crosshairLine = new Line
        {
            X1 = 0, X2 = 0, Y1 = top, Y2 = bottom,
            Stroke = (Brush)FindResource("Theme.TextMuted"),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 3, 3 },
            Opacity = 0.65,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        var hoverMonthText = new TextBlock { Foreground = (Brush)FindResource("Theme.TextMuted"), FontSize = 10, FontWeight = FontWeights.SemiBold };
        var hoverIncomeText = new TextBlock { Foreground = (Brush)FindResource("Theme.Income"), FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        var hoverExpenseText = new TextBlock { Foreground = (Brush)FindResource("Theme.Expense"), FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        var hoverNetText = new TextBlock { Foreground = (Brush)FindResource("Theme.ToolTipFg"), FontSize = 11, FontWeight = FontWeights.Medium, Margin = new Thickness(0, 2, 0, 0) };
        System.Windows.Documents.Typography.SetNumeralAlignment(hoverIncomeText, FontNumeralAlignment.Tabular);
        System.Windows.Documents.Typography.SetNumeralAlignment(hoverExpenseText, FontNumeralAlignment.Tabular);
        System.Windows.Documents.Typography.SetNumeralAlignment(hoverNetText, FontNumeralAlignment.Tabular);

        var hoverTooltip = new Border
        {
            Background = (Brush)FindResource("Theme.ToolTipBg"),
            BorderBrush = (Brush)FindResource("Theme.ToolTipBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 10, ShadowDepth = 2, Opacity = 0.25 },
            Child = new StackPanel
            {
                Children = { hoverMonthText, hoverIncomeText, hoverExpenseText, hoverNetText }
            }
        };

        void ShowHoverForIndex(int index)
        {
            var item = sums[index];
            var anchorX = incomeAnchors[index].X;
            var anchorY = Math.Min(incomeAnchors[index].Y, expenseAnchors[index].Y);
            crosshairLine.X1 = anchorX;
            crosshairLine.X2 = anchorX;
            crosshairLine.Visibility = Visibility.Visible;

            var net = item.Income - item.Expense;
            hoverMonthText.Text = item.Month.ToString("MMMM yyyy", Tr);
            hoverIncomeText.Text = $"Gelir: {Money(item.Income)}";
            hoverExpenseText.Text = $"Gider: {Money(item.Expense)}";
            hoverNetText.Text = $"Net: {(net >= 0m ? "+" : "-")}{Money(Math.Abs(net))}";

            hoverTooltip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var tipLeft = Math.Clamp(anchorX - hoverTooltip.DesiredSize.Width / 2d, left + 4d, Math.Max(left + 4d, width - right - hoverTooltip.DesiredSize.Width - 4d));
            var tipTop = anchorY - hoverTooltip.DesiredSize.Height - 10d;
            if (tipTop < top) tipTop = anchorY + 12d;
            Canvas.SetLeft(hoverTooltip, tipLeft);
            Canvas.SetTop(hoverTooltip, tipTop);
            hoverTooltip.Visibility = Visibility.Visible;
        }

        void HideHover()
        {
            crosshairLine.Visibility = Visibility.Collapsed;
            hoverTooltip.Visibility = Visibility.Collapsed;
        }

        if (_cashflowMouseLeaveHandler is not null)
            CashflowCanvas.MouseLeave -= _cashflowMouseLeaveHandler;
        _cashflowMouseLeaveHandler = (_, _) => HideHover();
        CashflowCanvas.MouseLeave += _cashflowMouseLeaveHandler;

        for (var index = 0; index < sums.Count; index++)
        {
            var item = sums[index];
            var capturedIndex = index;
            var bandLeft = left + step * index;
            var hoverBand = new Rectangle
            {
                Width = Math.Max(1d, step),
                Height = Math.Max(1d, plotHeight),
                Fill = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            hoverBand.MouseEnter += (_, _) => ShowHoverForIndex(capturedIndex);
            hoverBand.MouseLeftButtonUp += (_, _) => DrillDownDashboardMonth(item.Month, null);
            Canvas.SetLeft(hoverBand, bandLeft);
            Canvas.SetTop(hoverBand, top);
            CashflowCanvas.Children.Add(hoverBand);

            AddPoint(incomeAnchors[index].X, incomeAnchors[index].Y, (Brush)FindResource("Theme.Income"), $"{item.Month.ToString("MMMM yyyy", Tr)}\nGelir: {Money(item.Income)}\n(Tıklayarak bu ayın işlemlerine gidin)", item.Month, "Gelir", capturedIndex);
            AddPoint(expenseAnchors[index].X, expenseAnchors[index].Y, (Brush)FindResource("Theme.Expense"), $"{item.Month.ToString("MMMM yyyy", Tr)}\nGider: {Money(item.Expense)}\n(Tıklayarak bu ayın işlemlerine gidin)", item.Month, "Gider", capturedIndex);
            var monthDate = item.Month;
            var monthLabel = new TextBlock { Text = item.Month.ToString("MMM", Tr), Foreground = (Brush)FindResource("Theme.TextMuted"), FontSize = 10.5, FontWeight = FontWeights.Medium, Width = step, TextAlignment = TextAlignment.Center, Cursor = Cursors.Hand, ToolTip = $"{item.Month.ToString("MMMM yyyy", Tr)} işlemlerini filtrele" };
            monthLabel.MouseLeftButtonUp += (_, _) => DrillDownDashboardMonth(monthDate, null);
            Canvas.SetLeft(monthLabel, bandLeft); Canvas.SetTop(monthLabel, bottom + 6); CashflowCanvas.Children.Add(monthLabel);
        }

        CashflowCanvas.Children.Add(crosshairLine);
        CashflowCanvas.Children.Add(hoverTooltip);

        static PointCollection SmoothSpline(PointCollection anchors, double minY, double maxY)
        {
            if (anchors.Count < 3) return anchors;
            var result = new PointCollection();
            const int segments = 10;
            for (var i = 0; i < anchors.Count - 1; i++)
            {
                var p0 = anchors[Math.Max(0, i - 1)];
                var p1 = anchors[i];
                var p2 = anchors[i + 1];
                var p3 = anchors[Math.Min(anchors.Count - 1, i + 2)];
                for (var s = 0; s < segments; s++)
                {
                    var t = s / (double)segments;
                    var t2 = t * t;
                    var t3 = t2 * t;
                    var x = 0.5 * ((2 * p1.X) + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3);
                    var y = 0.5 * ((2 * p1.Y) + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);
                    result.Add(new Point(x, Math.Clamp(y, minY, maxY)));
                }
            }
            result.Add(anchors[^1]);
            return result;
        }

        void AddArea(PointCollection points, Brush fill)
        {
            if (points.Count < 2) return;
            var figure = new PathFigure { StartPoint = new Point(points[0].X, bottom), IsClosed = true, IsFilled = true };
            figure.Segments.Add(new LineSegment(points[0], true));
            figure.Segments.Add(new PolyLineSegment(points.Skip(1), true));
            figure.Segments.Add(new LineSegment(new Point(points[^1].X, bottom), true));
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            geometry.Freeze();
            var area = new System.Windows.Shapes.Path { Data = geometry, Fill = fill, IsHitTestVisible = false };
            CashflowCanvas.Children.Add(area);
        }

        void AddLine(PointCollection points, Brush brush, string label)
        {
            if (points.Count < 2) return;
            var line = new Polyline { Points = points, Stroke = brush, StrokeThickness = 1.75, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, ToolTip = label, IsHitTestVisible = false };
            CashflowCanvas.Children.Add(line);
        }

        void AddPoint(double x, double y, Brush brush, string tip, DateTime month, string? txType, int hoverIndex)
        {
            var marker = new Ellipse { Width = 6, Height = 6, Fill = (Brush)FindResource("Theme.CardBg"), Stroke = brush, StrokeThickness = 1.75, Cursor = Cursors.Hand };
            marker.MouseEnter += (_, _) => ShowHoverForIndex(hoverIndex);
            marker.MouseLeftButtonUp += (_, _) => DrillDownDashboardMonth(month, txType);
            AutomationProperties.SetName(marker, tip.Replace("\n", ", "));
            Canvas.SetLeft(marker, x - 3); Canvas.SetTop(marker, y - 3); CashflowCanvas.Children.Add(marker);
        }

        static decimal NiceAxisMaximum(decimal value)
        {
            var magnitude = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)value)));
            var normalized = value / magnitude;
            var factor = normalized <= 1 ? 1m : normalized <= 2 ? 2m : normalized <= 5 ? 5m : 10m;
            return factor * magnitude;
        }

        static string ShortAmount(decimal value) => value == 0 ? "0" : value >= 1_000_000_000m
            ? $"{(value / 1_000_000_000m).ToString("0.#", Tr)} mlr"
            : value >= 1_000_000m ? $"{(value / 1_000_000m).ToString("0.#", Tr)} mn"
            : value >= 1_000m ? $"{(value / 1_000m).ToString("0.#", Tr)} bin"
            : value.ToString("N0", Tr);
    }
    private void DrawCategories(List<(string Name,decimal Value)> data)
    {
        _lastCategoryData = data;
        DonutCanvas.Children.Clear(); var total=data.Sum(x=>x.Value); DonutTotal.Text=Money(total);
        AutomationProperties.SetName(DonutCanvas, total > 0
            ? $"Harcama kategorileri halka grafiği. Toplam gider {Money(total)}. {string.Join("; ", data.Take(5).Select(x => $"{x.Name}: {Money(x.Value)}"))}"
            : "Harcama kategorileri grafiği. Bu çalışma alanında gider kaydı yok.");
        AutomationProperties.SetHelpText(DonutCanvas, "Grafikteki her renk bir gider kategorisini temsil eder. Kategori adı, tutarı ve oranı yan listededir.");
        if(total<=0){DonutTotal.Text="Veri yok";CategoryList.ItemsSource=null;CategoryEmptyText.Visibility=Visibility.Visible;return;} CategoryEmptyText.Visibility=Visibility.Collapsed;

        // Subtle background ring track
        var track = new Ellipse { Width = 104, Height = 104, Stroke = (Brush)FindResource("Theme.ProgressBg"), StrokeThickness = 12 };
        Canvas.SetLeft(track, 16); Canvas.SetTop(track, 16);
        DonutCanvas.Children.Add(track);

        var shown=data.Take(5).ToList();if(data.Count>5)shown.Add(("Diğer",data.Skip(5).Sum(x=>x.Value)));double angle=-90;
        var gap = shown.Count > 1 ? 3.5d : 0d;
        for(int i=0;i<shown.Count;i++)
        {
            double fullSweep=(double)(shown[i].Value/total*359.5m);
            double sweep = Math.Max(1.0, fullSweep - gap);
            double arcStart = angle + gap / 2d;
            var geo=new StreamGeometry();
            using(var c=geo.Open())
            {
                Point start=At(68,68,52,arcStart);
                c.BeginFigure(start,false,false);
                double remaining=sweep;
                double cursor=arcStart;
                while(remaining>0.01)
                {
                    double segment=Math.Min(remaining,179.0);
                    Point end=At(68,68,52,cursor+segment);
                    c.ArcTo(end,new Size(52,52),0,segment>180,SweepDirection.Clockwise,true,false);
                    cursor+=segment;
                    remaining-=segment;
                }
            }
            angle+=fullSweep;
            geo.Freeze();
            var sliceName = shown[i].Name;
            var p=new System.Windows.Shapes.Path{Data=geo,Stroke=new SolidColorBrush(Palette[i%Palette.Length]),StrokeThickness=12,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Cursor=Cursors.Hand,ToolTip=$"{shown[i].Name}: {Money(shown[i].Value)} ({shown[i].Value/total:P0})\nTıklayarak İşlemler ekranında filtreleyin"};
            MotionHelper.SetDonutSliceMeta(p, new DonutSliceAnimationInfo(52d * sweep * Math.PI / 180d, 12d, (arcStart + 90d) / 360d, sweep / 360d));
            p.MouseLeftButtonUp += (_, _) => DrillDownDashboardCategory(sliceName);
            DonutCanvas.Children.Add(p);
        }
        CategoryList.ItemsSource=shown.Select((x,i)=>new CategoryRow(new SolidColorBrush(Palette[i%Palette.Length]),x.Name,Money(x.Value),(double)(x.Value/total*100m))).ToList();
        static Point At(double x,double y,double r,double a){double rad=a*Math.PI/180;return new Point(x+r*Math.Cos(rad),y+r*Math.Sin(rad));}
    }

    private void DashboardCategoryRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CategoryRow row })
        {
            DrillDownDashboardCategory(row.Name);
        }
    }

    private void DrillDownDashboardCategory(string categoryName)
    {
        var request = string.Equals(categoryName, "Diğer", StringComparison.OrdinalIgnoreCase)
            ? new TransactionFilterRequest(TransactionType: "Gider")
            : new TransactionFilterRequest(Category: categoryName, TransactionType: "Gider");
        _services.NavigationContext.RequestTransactionsDrillDown(request);
    }

    private void DrillDownDashboardMonth(DateTime month, string? txType)
    {
        var monthStart = new DateTime(month.Year, month.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        _services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
            TransactionType: txType,
            FromDate: monthStart,
            ToDate: monthEnd));
    }

    private void OnTransactionsDrillDownRequested(object? sender, TransactionFilterRequest request)
    {
        if (_pageHistory.Current != "transactions")
            NavigateTo("transactions");
        else
            ShowPage("transactions");

        if (TransactionsPage.Content is TransactionsView tv)
        {
            var pending = _services.NavigationContext.ConsumePendingTransactionFilter();
            tv.ApplyFilterRequest(pending ?? request);
        }
    }

    private void OnMonthlySummaryRequested(object? sender, MonthlySummaryRequest request)
    {
        if (_pageHistory.Current != "reports")
            NavigateTo("reports");
        else
            ShowPage("reports");

        if (ReportsPage.Content is ReportsView rv)
        {
            var pending = _services.NavigationContext.ConsumePendingMonthlySummary() ?? request;
            rv.SwitchToMonthlySummaryTab(pending.Year, pending.Month);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        SyncSecurityUi();
        SetNavigationSelection(_pageHistory.Current);
        DrawCashflow();
        DrawCategories(_lastCategoryData);
        StartBreathingAurora();
    }

    private void OnLanguageChanged(object? sender, string _)
    {
        var culture = string.Equals(LocalizationManager.CurrentLanguageCode, "en-US", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.GetCultureInfo("en-US")
            : Tr;
        MonthLabel.Text = DateTime.Today.ToString("MMMM yyyy", culture);
        UpdateWindowTitle();
        RefreshSidebarNavContent();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => MoveActiveNavPill(_pageHistory.Current, animate: false)));
        RefreshWorkspaceData();
    }
    private sealed record CategoryRow(Brush Swatch,string Name,string Amount,double Progress);
    private sealed record InvestmentSummaryRow(string Symbol, string Name, string MarketValueText, string ReturnText, string ProfitLossText, Brush AccentBrush, Brush PillBackground, Brush PillForeground, Brush ProfitBrush);
    private sealed record GoalRow(string Name, string SavedText, string TargetText, string RemainingText, double Progress);
}


