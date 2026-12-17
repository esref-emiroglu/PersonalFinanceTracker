using System.Windows.Input;
using PersonalFinanceTracker.Core.Services;

namespace PersonalFinanceTracker.Core;

internal sealed class SettingsViewModel : ObservableObject
{
    private readonly IFinanceServices _services;
    private string _baseCurrency = AppSettings.Default.BaseCurrency;
    private int _defaultForecastMonths = AppSettings.Default.DefaultForecastMonths;
    private int _marketAutoRefreshMinutes = AppSettings.Default.MarketAutoRefreshMinutes;
    private bool _autoBackupBeforeWrite = AppSettings.Default.AutoBackupBeforeWrite;
    private bool _minimizeToTrayOnClose = AppSettings.Default.MinimizeToTrayOnClose;
    private bool _dailySilentBackupEnabled = AppSettings.Default.DailySilentBackupEnabled;
    private string _dateFormat = AppSettings.Default.DateFormat;
    private IReadOnlyList<CategoryRule> _customRules = [];
    private IReadOnlyList<DatabaseBackupInfo> _backups = [];
    private string _newRuleKeyword = string.Empty;
    private string _newRuleCategory = string.Empty;
    private string _newRuleTransactionType = "Tümü";
    private string _newRuleAutoTag = string.Empty;
    private string _statusMessage = string.Empty;
    private string _languageCode = AppSettings.Default.LanguageCode;
    private bool _isEncryptedBackupBusy;
    private bool _isAppLockEnabled;
    private int _lockIdleTimeoutMinutes = 15;
    private bool _isPrivacyModeEnabled;
    private bool _hasDemoWorkspace;
    private int? _demoWorkspaceId;
    private (string Path, string Password)? _pendingExport;
    private (string Path, string Password)? _pendingImport;
    private DatabaseHealthReport? _databaseHealth;
    private bool _isMaintenanceBusy;
    private string _lastOptimizationSummary = string.Empty;
    private AppThemeMode _themeMode = AppSettings.Default.ThemeMode;
    private bool _isCheckingUpdates;
    private AppUpdateCheckResult? _lastUpdateCheck;
    private string _updateStatusMessage = string.Empty;

    internal SettingsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        RefreshCommand = new RelayCommand(Refresh);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        AddRuleCommand = new RelayCommand(() => AddCustomRule());
        DeleteRuleCommand = new RelayCommand<int>(DeleteCustomRule);
        CreateBackupCommand = new RelayCommand(() => CreateBackup());
        RestoreBackupCommand = new RelayCommand<string>(path =>
        {
            if (!string.IsNullOrWhiteSpace(path))
                RestoreBackup(path);
        });
        PruneBackupsCommand = new RelayCommand(() => PruneBackups());
        ExportEncryptedBackupCommand = new AsyncRelayCommand(async () =>
        {
            if (_pendingExport is { } req)
            {
                _pendingExport = null;
                await ExportEncryptedBackupAsync(req.Path, req.Password);
            }
        });
        ImportEncryptedBackupCommand = new AsyncRelayCommand(async () =>
        {
            if (_pendingImport is { } req)
            {
                _pendingImport = null;
                await ImportEncryptedBackupAsync(req.Path, req.Password);
            }
        });
        OptimizeDatabaseCommand = new AsyncRelayCommand(() => OptimizeDatabaseAsync(), () => !_isMaintenanceBusy);
        CheckForUpdatesCommand = new AsyncRelayCommand(() => CheckForUpdatesAsync(), () => !_isCheckingUpdates);
        _updateStatusMessage = $"Mevcut sürüm: v{_services.AppUpdateService.CurrentVersion}";
    }

    public event Action? PreferencesChanged;
    public event Action? DatabaseRestored;
    public event Action? SecuritySettingsChanged;
    public event Action<int?>? DemoWorkspaceChanged;
    public event Action<AppThemeMode>? ThemeModeChanged;
    public event Action<string>? LanguageChanged;

    public IReadOnlyList<string> SupportedBaseCurrencies => AppSettings.SupportedBaseCurrencies;
    public IReadOnlyList<int> SupportedForecastMonths { get; } = [3, 6, 12];
    public IReadOnlyList<int> SupportedMarketAutoRefreshMinutes => AppSettings.SupportedMarketAutoRefreshMinutes;
    public IReadOnlyList<int> SupportedIdleTimeoutMinutes { get; } = [0, 5, 15, 30];
    public IReadOnlyList<AppThemeMode> SupportedThemeModes { get; } = [AppThemeMode.Dark, AppThemeMode.Light, AppThemeMode.System];
    public IReadOnlyList<string> SupportedLanguages => AppSettings.SupportedLanguages;
    public string CurrentAppVersion => _services.AppUpdateService.CurrentVersion;
    public int BuiltInRuleCount => CategoryRuleStore.BuiltInRules.Count;
    public string DatabasePath => _services.Database.PathName;
    public string BackupDirectoryPath => _services.BackupRestoreService.BackupDirectory;
    public bool IsTestDatabase => _services.Database.IsTestDatabase;

    public string BaseCurrency
    {
        get => _baseCurrency;
        set => SetProperty(ref _baseCurrency, value);
    }

    public int DefaultForecastMonths
    {
        get => _defaultForecastMonths;
        set => SetProperty(ref _defaultForecastMonths, value);
    }

    public int MarketAutoRefreshMinutes
    {
        get => _marketAutoRefreshMinutes;
        set => SetProperty(ref _marketAutoRefreshMinutes, value is 5 or 15 ? value : 0);
    }

    public bool AutoBackupBeforeWrite
    {
        get => _autoBackupBeforeWrite;
        set => SetProperty(ref _autoBackupBeforeWrite, value);
    }

    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set => SetProperty(ref _minimizeToTrayOnClose, value);
    }

    public bool DailySilentBackupEnabled
    {
        get => _dailySilentBackupEnabled;
        set => SetProperty(ref _dailySilentBackupEnabled, value);
    }

    public string DateFormat
    {
        get => _dateFormat;
        set => SetProperty(ref _dateFormat, value);
    }

    public IReadOnlyList<CategoryRule> CustomRules
    {
        get => _customRules;
        private set => SetProperty(ref _customRules, value);
    }

    public IReadOnlyList<DatabaseBackupInfo> Backups
    {
        get => _backups;
        private set => SetProperty(ref _backups, value);
    }

    public string NewRuleKeyword
    {
        get => _newRuleKeyword;
        set => SetProperty(ref _newRuleKeyword, value ?? string.Empty);
    }

    public string NewRuleCategory
    {
        get => _newRuleCategory;
        set => SetProperty(ref _newRuleCategory, value ?? string.Empty);
    }

    public string NewRuleTransactionType
    {
        get => _newRuleTransactionType;
        set => SetProperty(ref _newRuleTransactionType, value ?? "Tümü");
    }

    public string NewRuleAutoTag
    {
        get => _newRuleAutoTag;
        set => SetProperty(ref _newRuleAutoTag, value ?? string.Empty);
    }

    public string LanguageCode
    {
        get => _languageCode;
        set => SetProperty(ref _languageCode, LocalizationService.NormalizeLanguageCode(value));
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsEncryptedBackupBusy
    {
        get => _isEncryptedBackupBusy;
        private set
        {
            if (SetProperty(ref _isEncryptedBackupBusy, value))
            {
                ExportEncryptedBackupCommand.RaiseCanExecuteChanged();
                ImportEncryptedBackupCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsAppLockEnabled
    {
        get => _isAppLockEnabled;
        private set => SetProperty(ref _isAppLockEnabled, value);
    }

    public int LockIdleTimeoutMinutes
    {
        get => _lockIdleTimeoutMinutes;
        set => SetProperty(ref _lockIdleTimeoutMinutes, Math.Max(0, value));
    }

    public bool IsPrivacyModeEnabled
    {
        get => _isPrivacyModeEnabled;
        private set => SetProperty(ref _isPrivacyModeEnabled, value);
    }

    public bool HasDemoWorkspace
    {
        get => _hasDemoWorkspace;
        private set => SetProperty(ref _hasDemoWorkspace, value);
    }

    public int? DemoWorkspaceId
    {
        get => _demoWorkspaceId;
        private set => SetProperty(ref _demoWorkspaceId, value);
    }

    public DatabaseHealthReport? DatabaseHealth
    {
        get => _databaseHealth;
        private set => SetProperty(ref _databaseHealth, value);
    }

    public bool IsMaintenanceBusy
    {
        get => _isMaintenanceBusy;
        private set
        {
            if (SetProperty(ref _isMaintenanceBusy, value))
                OptimizeDatabaseCommand.RaiseCanExecuteChanged();
        }
    }

    public string LastOptimizationSummary
    {
        get => _lastOptimizationSummary;
        private set => SetProperty(ref _lastOptimizationSummary, value);
    }

    public AppThemeMode ThemeMode
    {
        get => _themeMode;
        set => SetProperty(ref _themeMode, value);
    }

    public bool IsCheckingUpdates
    {
        get => _isCheckingUpdates;
        private set
        {
            if (SetProperty(ref _isCheckingUpdates, value))
                CheckForUpdatesCommand.RaiseCanExecuteChanged();
        }
    }

    public AppUpdateCheckResult? LastUpdateCheck
    {
        get => _lastUpdateCheck;
        private set => SetProperty(ref _lastUpdateCheck, value);
    }

    public string UpdateStatusMessage
    {
        get => _updateStatusMessage;
        private set => SetProperty(ref _updateStatusMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand AddRuleCommand { get; }
    public RelayCommand<int> DeleteRuleCommand { get; }
    public ICommand CreateBackupCommand { get; }
    public RelayCommand<string> RestoreBackupCommand { get; }
    public ICommand PruneBackupsCommand { get; }
    public AsyncRelayCommand ExportEncryptedBackupCommand { get; }
    public AsyncRelayCommand ImportEncryptedBackupCommand { get; }
    public AsyncRelayCommand OptimizeDatabaseCommand { get; }
    public AsyncRelayCommand CheckForUpdatesCommand { get; }

    public void Refresh()
    {
        var settings = _services.AppPreferenceStore.Load();
        BaseCurrency = settings.BaseCurrency;
        DefaultForecastMonths = settings.DefaultForecastMonths;
        MarketAutoRefreshMinutes = settings.MarketAutoRefreshMinutes;
        AutoBackupBeforeWrite = settings.AutoBackupBeforeWrite;
        MinimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
        DailySilentBackupEnabled = settings.DailySilentBackupEnabled;
        DateFormat = settings.DateFormat;
        ThemeMode = settings.ThemeMode;
        LanguageCode = settings.LanguageCode;
        _services.LocalizationService.SetLanguage(settings.LanguageCode);

        CustomRules = _services.CreateCategoryRuleStore().LoadCustomRules();
        Backups = _services.BackupRestoreService.ListBackups(maxCount: 50, verifyIntegrity: true);

        var secStatus = _services.AppSecurityService.LoadStatus();
        IsAppLockEnabled = secStatus.IsLockEnabled;
        LockIdleTimeoutMinutes = secStatus.IdleTimeoutMinutes;
        IsPrivacyModeEnabled = _services.AppSecurityService.IsPrivacyModeEnabled;

        var seeder = _services.CreateDemoWorkspaceSeeder();
        DemoWorkspaceId = seeder.FindDemoWorkspaceId();
        HasDemoWorkspace = DemoWorkspaceId.HasValue;

        try
        {
            DatabaseHealth = _services.DatabaseMaintenanceService.InspectHealth();
        }
        catch
        {
            DatabaseHealth = null;
        }

        StatusMessage = $"{Backups.Count} doğrulanmış/taranmış yedek · {CustomRules.Count} özel kategori kuralı ({BuiltInRuleCount} yerleşik kural aktif).";
    }

    public void EnableOrChangeAppLock(string newSecret, int idleTimeoutMinutes, string? currentSecret = null)
    {
        _services.AppSecurityService.EnableOrChangeLock(newSecret, idleTimeoutMinutes, currentSecret);
        Refresh();
        StatusMessage = idleTimeoutMinutes == 0
            ? "Uygulama kilidi etkinleştirildi (otomatik hareketsizlik kilidi kapalı)."
            : $"Uygulama kilidi etkinleştirildi ({idleTimeoutMinutes} dk hareketsizlikte kilitlenir).";
        SecuritySettingsChanged?.Invoke();
    }

    public void DisableAppLock(string currentSecret)
    {
        _services.AppSecurityService.DisableLock(currentSecret);
        Refresh();
        StatusMessage = "Uygulama kilidi devre dışı bırakıldı.";
        SecuritySettingsChanged?.Invoke();
    }

    public void UpdateLockIdleTimeout(int idleTimeoutMinutes)
    {
        _services.AppSecurityService.UpdateIdleTimeout(idleTimeoutMinutes);
        Refresh();
        StatusMessage = idleTimeoutMinutes == 0
            ? "Hareketsizlik kilidi kapatıldı."
            : $"Hareketsizlik kilidi {idleTimeoutMinutes} dakika olarak kaydedildi.";
        SecuritySettingsChanged?.Invoke();
    }

    public bool TogglePrivacyMode()
    {
        var enabled = _services.AppSecurityService.TogglePrivacyMode();
        IsPrivacyModeEnabled = enabled;
        StatusMessage = enabled
            ? "Gizlilik Modu açık: tüm parasal tutarlar maskeleniyor."
            : "Gizlilik Modu kapatıldı: gerçek tutarlar gösteriliyor.";
        return enabled;
    }

    public int CreateOrResetDemoWorkspace()
    {
        var id = _services.CreateDemoWorkspaceSeeder().SeedOrResetDemoWorkspace();
        Refresh();
        StatusMessage = $"İzole '{DemoWorkspaceSeeder.DemoWorkspaceName}' çalışma alanı oluşturuldu (kişisel alanınız korundu).";
        DemoWorkspaceChanged?.Invoke(id);
        return id;
    }

    public bool RemoveDemoWorkspace()
    {
        var removed = _services.CreateDemoWorkspaceSeeder().RemoveDemoWorkspace();
        Refresh();
        StatusMessage = removed
            ? $"'{DemoWorkspaceSeeder.DemoWorkspaceName}' çalışma alanı tamamen temizlendi."
            : "Silinecek bir Demo çalışma alanı bulunamadı.";
        DemoWorkspaceChanged?.Invoke(null);
        return removed;
    }

    public void SaveSettings()
    {
        var normalizedLang = LocalizationService.NormalizeLanguageCode(LanguageCode);
        var settings = new AppSettings(BaseCurrency, AutoBackupBeforeWrite, DefaultForecastMonths, DateFormat, MinimizeToTrayOnClose, DailySilentBackupEnabled, ThemeMode, normalizedLang, MarketAutoRefreshMinutes);
        _services.AppPreferenceStore.Save(settings);
        _services.LocalizationService.SetLanguage(normalizedLang);
        Refresh();
        StatusMessage = $"Tercihler kaydedildi (Baz para birimi: {BaseCurrency}, Projeksiyon: {DefaultForecastMonths} ay, Tema: {ThemeMode}, Dil: {normalizedLang}).";
        PreferencesChanged?.Invoke();
        ThemeModeChanged?.Invoke(ThemeMode);
        LanguageChanged?.Invoke(normalizedLang);
    }

    public void SetLanguageCode(string languageCode)
    {
        var normalized = LocalizationService.NormalizeLanguageCode(languageCode);
        LanguageCode = normalized;
        var current = _services.AppPreferenceStore.Load();
        _services.AppPreferenceStore.Save(current with { LanguageCode = normalized });
        _services.LocalizationService.SetLanguage(normalized);
        StatusMessage = string.Equals(normalized, LocalizationService.EnglishLanguageCode, StringComparison.Ordinal)
            ? "Language switched to English (en-US)."
            : "Arayüz dili Türkçe (tr-TR) olarak uygulandı.";
        LanguageChanged?.Invoke(normalized);
        PreferencesChanged?.Invoke();
    }

    public void SetThemeMode(AppThemeMode mode)
    {
        ThemeMode = mode;
        var current = _services.AppPreferenceStore.Load();
        _services.AppPreferenceStore.Save(current with { ThemeMode = mode });
        StatusMessage = mode switch
        {
            AppThemeMode.Light => "Açık tema (Light) uygulandı ve kaydedildi.",
            AppThemeMode.System => "Sistem teması (Windows) uygulandı ve kaydedildi.",
            _ => "Koyu tema (Midnight Cobalt) uygulandı ve kaydedildi."
        };
        ThemeModeChanged?.Invoke(mode);
        PreferencesChanged?.Invoke();
    }

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        IsCheckingUpdates = true;
        UpdateStatusMessage = "GitHub Releases üzerinden yeni sürüm kontrol ediliyor...";
        try
        {
            var result = await _services.AppUpdateService.CheckForUpdatesAsync(cancellationToken);
            LastUpdateCheck = result;
            UpdateStatusMessage = result.Message;
            StatusMessage = result.Message;
            return result;
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    public int AddCustomRule()
    {
        string? txType = string.Equals(NewRuleTransactionType, "Gelir", StringComparison.OrdinalIgnoreCase)
            ? "Gelir"
            : string.Equals(NewRuleTransactionType, "Gider", StringComparison.OrdinalIgnoreCase)
                ? "Gider"
                : null;

        var id = _services.CreateCategoryRuleStore().AddRule(new CategoryRuleInput(
            NewRuleKeyword,
            NewRuleCategory,
            txType,
            Priority: 100,
            AutoTag: string.IsNullOrWhiteSpace(NewRuleAutoTag) ? null : NewRuleAutoTag.Trim()));

        var addedKeyword = NewRuleKeyword.Trim();
        var addedCategory = NewRuleCategory.Trim();
        NewRuleKeyword = string.Empty;
        NewRuleCategory = string.Empty;
        NewRuleTransactionType = "Tümü";
        NewRuleAutoTag = string.Empty;

        Refresh();
        StatusMessage = $"Özel kategori kuralı eklendi: '{addedKeyword}' → {addedCategory}.";
        return id;
    }

    public void DeleteCustomRule(int ruleId)
    {
        _services.CreateCategoryRuleStore().DeleteRule(ruleId);
        Refresh();
        StatusMessage = "Özel kategori kuralı silindi.";
    }

    public DatabaseBackupInfo CreateBackup()
    {
        var backup = _services.BackupRestoreService.CreateManualBackup();
        Refresh();
        StatusMessage = $"Doğrulanmış SQLite yedeği alındı: {backup.FileName}";
        return backup;
    }

    public BackupRestoreResult RestoreBackup(string backupPath)
    {
        var result = _services.BackupRestoreService.RestoreFromBackup(backupPath);
        Refresh();
        StatusMessage = $"Veritabanı yedekten geri yüklendi ({System.IO.Path.GetFileName(result.RestoredFromPath)}). Önceki durum otomatik yedeklendi.";
        DatabaseRestored?.Invoke();
        return result;
    }

    public int PruneBackups(int keepNewest = 20)
    {
        var deleted = _services.BackupRestoreService.PruneOldBackups(keepNewest);
        Refresh();
        StatusMessage = deleted == 0
            ? $"Silinecek eski yedek bulunmuyor (en yeni {keepNewest} yedek korunuyor)."
            : $"{deleted} eski yedek temizlendi; en yeni {keepNewest} yedek korundu.";
        return deleted;
    }

    public void QueueEncryptedExport(string destinationPath, string password)
        => _pendingExport = (destinationPath, password);

    public void QueueEncryptedImport(string packagePath, string password)
        => _pendingImport = (packagePath, password);

    public async Task<EncryptedBackupExportResult> ExportEncryptedBackupAsync(
        string destinationPath,
        string password,
        CancellationToken cancellationToken = default)
    {
        IsEncryptedBackupBusy = true;
        StatusMessage = "Veritabanı AES-256-GCM ile şifrelenip sıkıştırılıyor...";
        try
        {
            var result = await _services.EncryptedBackupService
                .ExportEncryptedBackupAsync(destinationPath, password, cancellationToken);
            Refresh();
            StatusMessage = $"Şifreli taşınabilir yedek kaydedildi ({System.IO.Path.GetFileName(result.OutputPath)} · PBKDF2 {result.Iterations:N0}).";
            return result;
        }
        finally
        {
            IsEncryptedBackupBusy = false;
        }
    }

    public async Task<EncryptedBackupImportResult> ImportEncryptedBackupAsync(
        string packagePath,
        string password,
        CancellationToken cancellationToken = default)
    {
        IsEncryptedBackupBusy = true;
        StatusMessage = "Şifreli yedek doğrulanıyor, çözülüyor ve atomik olarak geri yükleniyor...";
        try
        {
            var result = await _services.EncryptedBackupService
                .ImportEncryptedBackupAsync(packagePath, password, cancellationToken);
            Refresh();
            StatusMessage = $"Şifreli yedek başarıyla geri yüklendi ({System.IO.Path.GetFileName(result.PackagePath)}). Önceki durum otomatik yedeklendi.";
            DatabaseRestored?.Invoke();
            return result;
        }
        finally
        {
            IsEncryptedBackupBusy = false;
        }
    }

    public async Task<DatabaseOptimizationResult> OptimizeDatabaseAsync(CancellationToken cancellationToken = default)
    {
        IsMaintenanceBusy = true;
        StatusMessage = "Veritabanı indeksleri kontrol ediliyor, yetim kayıtlar temizleniyor ve VACUUM uygulanıyor...";
        try
        {
            var result = await _services.DatabaseMaintenanceService.OptimizeAndCleanAsync(cancellationToken);
            Refresh();
            LastOptimizationSummary =
                $"{result.CreatedIndexCount} indeks · {result.CleanedOrphanRows} yetim satır · {result.CleanedOrphanFiles} yetim ek temizlendi · " +
                $"Boyut: {Math.Max(1, result.SizeBeforeBytes / 1024d):0.#} KB → {Math.Max(1, result.SizeAfterBytes / 1024d):0.#} KB · Bütünlük: {result.PostIntegrityStatus}";
            StatusMessage = $"Veritabanı optimize edildi ({LastOptimizationSummary}).";
            return result;
        }
        finally
        {
            IsMaintenanceBusy = false;
        }
    }
}
