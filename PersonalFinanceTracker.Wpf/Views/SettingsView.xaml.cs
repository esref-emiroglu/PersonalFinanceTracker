using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PersonalFinanceTracker.Core.Services;

namespace PersonalFinanceTracker.Wpf;

public partial class SettingsView : UserControl
{
    private readonly SettingsViewModel _viewModel;
    private bool _syncingUi;

    public SettingsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal SettingsView(IFinanceServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _viewModel = new SettingsViewModel(services);
        _viewModel.PreferencesChanged += OnVmPreferencesChanged;
        _viewModel.DatabaseRestored += OnVmDatabaseRestored;
        _viewModel.SecuritySettingsChanged += OnVmSecuritySettingsChanged;
        _viewModel.DemoWorkspaceChanged += OnVmDemoWorkspaceChanged;
        _viewModel.ThemeModeChanged += OnVmThemeModeChanged;
        _viewModel.LanguageChanged += OnVmLanguageChanged;
        DataContext = _viewModel;
        InitializeComponent();

        foreach (var cur in _viewModel.SupportedBaseCurrencies)
            BaseCurrencyCombo.Items.Add(cur);
        foreach (var months in _viewModel.SupportedForecastMonths)
            ForecastMonthsCombo.Items.Add(new ForecastOption(months, $"{months} ay"));
        ThemeModeCombo.Items.Add(new ThemeOption(AppThemeMode.Dark, "Koyu (Nötr Grafit)"));
        ThemeModeCombo.Items.Add(new ThemeOption(AppThemeMode.Light, "Açık (Sıcak Taş)"));
        ThemeModeCombo.Items.Add(new ThemeOption(AppThemeMode.System, "Sistem (Windows)"));
        LanguageCombo.Items.Add(new LanguageOption("tr-TR", "Türkçe (tr-TR)"));
        LanguageCombo.Items.Add(new LanguageOption("en-US", "English (en-US)"));
        foreach (var mins in _viewModel.SupportedMarketAutoRefreshMinutes)
            MarketAutoRefreshCombo.Items.Add(new AutoRefreshOption(mins, mins == 0 ? "Kapalı" : $"{mins} dk"));

        Refresh();
    }

    private void OnVmPreferencesChanged() => PreferencesChanged?.Invoke();
    private void OnVmDatabaseRestored() => DatabaseRestored?.Invoke();
    private void OnVmSecuritySettingsChanged() => SecuritySettingsChanged?.Invoke();
    private void OnVmDemoWorkspaceChanged(int? id) => DemoWorkspaceChanged?.Invoke(id);
    private static void OnVmThemeModeChanged(AppThemeMode mode) => ThemeManager.ApplyTheme(mode);
    private static void OnVmLanguageChanged(string code) => LocalizationManager.ApplyLanguage(code);

    internal void DetachEvents()
    {
        _viewModel.PreferencesChanged -= OnVmPreferencesChanged;
        _viewModel.DatabaseRestored -= OnVmDatabaseRestored;
        _viewModel.SecuritySettingsChanged -= OnVmSecuritySettingsChanged;
        _viewModel.DemoWorkspaceChanged -= OnVmDemoWorkspaceChanged;
        _viewModel.ThemeModeChanged -= OnVmThemeModeChanged;
        _viewModel.LanguageChanged -= OnVmLanguageChanged;
    }

    public event Action? PreferencesChanged;
    public event Action? DatabaseRestored;
    public event Action? SecuritySettingsChanged;
    public event Action<int?>? DemoWorkspaceChanged;

    public void Refresh()
    {
        _viewModel.Refresh();
        SyncFromViewModel();
    }

    private void SyncFromViewModel()
    {
        _syncingUi = true;
        try
        {
            DatabasePathText.Text = _viewModel.DatabasePath;
            BackupPathText.Text = _viewModel.BackupDirectoryPath;

            if (_viewModel.IsTestDatabase)
            {
                DbModeBadge.Background = Brushes.Transparent;
                DbModeBadge.BorderBrush = Brushes.Transparent;
                DbModeDot.Fill = (Brush)FindResource("Theme.Warning");
                DbModeText.Text = "TEST VERİTABANI";
                DbModeText.Foreground = (Brush)FindResource("Theme.TextSecondary");
            }
            else
            {
                DbModeBadge.Background = Brushes.Transparent;
                DbModeBadge.BorderBrush = Brushes.Transparent;
                DbModeDot.Fill = (Brush)FindResource("Theme.Income");
                DbModeText.Text = "YEREL VERİTABANI";
                DbModeText.Foreground = (Brush)FindResource("Theme.TextSecondary");
            }

            BaseCurrencyCombo.SelectedItem = _viewModel.BaseCurrency;
            ForecastMonthsCombo.SelectedItem = ForecastMonthsCombo.Items.OfType<ForecastOption>()
                .FirstOrDefault(o => o.Months == _viewModel.DefaultForecastMonths)
                ?? ForecastMonthsCombo.Items.OfType<ForecastOption>().FirstOrDefault();
            if (ThemeModeCombo is not null)
            {
                ThemeModeCombo.SelectedItem = ThemeModeCombo.Items.OfType<ThemeOption>()
                    .FirstOrDefault(o => o.Mode == _viewModel.ThemeMode)
                    ?? ThemeModeCombo.Items.OfType<ThemeOption>().FirstOrDefault();
            }
            if (LanguageCombo is not null)
            {
                LanguageCombo.SelectedItem = LanguageCombo.Items.OfType<LanguageOption>()
                    .FirstOrDefault(o => string.Equals(o.Code, _viewModel.LanguageCode, StringComparison.OrdinalIgnoreCase))
                    ?? LanguageCombo.Items.OfType<LanguageOption>().FirstOrDefault();
            }
            if (MarketAutoRefreshCombo is not null)
            {
                MarketAutoRefreshCombo.SelectedItem = MarketAutoRefreshCombo.Items.OfType<AutoRefreshOption>()
                    .FirstOrDefault(o => o.Minutes == _viewModel.MarketAutoRefreshMinutes)
                    ?? MarketAutoRefreshCombo.Items.OfType<AutoRefreshOption>().FirstOrDefault();
            }
            AutoBackupCheck.IsChecked = _viewModel.AutoBackupBeforeWrite;
            if (MinimizeToTrayCheck is not null)
                MinimizeToTrayCheck.IsChecked = _viewModel.MinimizeToTrayOnClose;
            if (DailySilentBackupCheck is not null)
                DailySilentBackupCheck.IsChecked = _viewModel.DailySilentBackupEnabled;
            if (AppVersionText is not null)
                AppVersionText.Text = $"v{_viewModel.CurrentAppVersion}";
            if (UpdateStatusText is not null && !string.IsNullOrWhiteSpace(_viewModel.UpdateStatusMessage))
                UpdateStatusText.Text = _viewModel.UpdateStatusMessage;
            if (OpenReleaseUrlButton is not null)
            {
                var hasUrl = _viewModel.LastUpdateCheck is { Status: UpdateCheckStatus.UpdateAvailable, ReleaseUrl: { Length: > 0 } };
                OpenReleaseUrlButton.Visibility = hasUrl ? Visibility.Visible : Visibility.Collapsed;
                OpenReleaseUrlButton.Tag = _viewModel.LastUpdateCheck?.ReleaseUrl;
            }

        BackupsGrid.ItemsSource = _viewModel.Backups;
        BackupsGrid.Visibility = _viewModel.Backups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        BackupsEmptyText.Visibility = _viewModel.Backups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RulesSubtitleText.Text = $"CSV ekstre ve PDF faturada özel kurallar ({_viewModel.BuiltInRuleCount} yerleşik kurala ek olarak) önceliklidir";
        RulesGrid.ItemsSource = _viewModel.CustomRules.Select(r => new RuleRowVm(
            r.Id,
            r.Keyword,
            r.Category,
            string.IsNullOrWhiteSpace(r.AutoTag) ? "—" : (r.AutoTag.StartsWith('#') ? r.AutoTag : "#" + r.AutoTag),
            string.IsNullOrWhiteSpace(r.TransactionType) ? "Tümü" : r.TransactionType,
            r.Priority)).ToList();
        RulesGrid.Visibility = _viewModel.CustomRules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RulesEmptyText.Visibility = _viewModel.CustomRules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (AppLockBadgeText is not null)
        {
            if (_viewModel.IsAppLockEnabled)
            {
                AppLockBadge.Background = (Brush)FindResource("Theme.IncomeSurface");
                AppLockBadge.BorderBrush = (Brush)FindResource("Theme.Income");
                AppLockBadgeText.Text = "KİLİT AKTİF";
                AppLockBadgeText.Foreground = (Brush)FindResource("Theme.Income");
                SetAppLockButton.Content = "PIN / Parola Değiştir";
                DisableAppLockButton.IsEnabled = true;
            }
            else
            {
                AppLockBadge.Background = (Brush)FindResource("Theme.PillBg");
                AppLockBadge.BorderBrush = (Brush)FindResource("Theme.PillBorder");
                AppLockBadgeText.Text = "KİLİT KAPALI";
                AppLockBadgeText.Foreground = (Brush)FindResource("Theme.TextSecondary");
                SetAppLockButton.Content = "PIN / Parola Belirle";
                DisableAppLockButton.IsEnabled = false;
            }

            TogglePrivacySettingsButton.Content = _viewModel.IsPrivacyModeEnabled
                ? "Gizlilik Modu: AÇIK (Kapat)"
                : "Gizlilik Modu: KAPALI (Aç)";

            var targetMinutes = _viewModel.LockIdleTimeoutMinutes.ToString();
            LockIdleCombo.SelectedItem = LockIdleCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag?.ToString(), targetMinutes, StringComparison.Ordinal))
                ?? LockIdleCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();

            CreateDemoButton.Content = _viewModel.HasDemoWorkspace
                ? "Demo Alanını Sıfırla / Yenile"
                : "Demo Çalışma Alanı Oluştur";
            RemoveDemoButton.IsEnabled = _viewModel.HasDemoWorkspace;
            DemoStatusText.Text = _viewModel.HasDemoWorkspace
                ? $"'{DemoWorkspaceSeeder.DemoWorkspaceName}' çalışma alanı aktif (kişisel alanınızdan izole). İstediğiniz zaman yenileyebilir veya tamamen silebilirsiniz."
                : "Mevcut kişisel alanınıza dokunmadan 6 aylık gerçekçi örnek hesaplar, taksitler, yatırımlar ve bütçelerle izole bir 'Demo Portföyü' oluşturun.";
        }

        if (DbHealthBadgeText is not null && _viewModel.DatabaseHealth is { } health)
        {
            DbHealthBadgeText.Text = health.IsHealthy ? "SAĞLIKLI (OK)" : health.IntegrityStatus.ToUpperInvariant();
            DbHealthBadge.Background = (Brush)FindResource(health.IsHealthy ? "Theme.IncomeSurface" : "Theme.DangerBg");
            DbHealthBadge.BorderBrush = (Brush)FindResource(health.IsHealthy ? "Theme.Income" : "Theme.Expense");
            DbHealthBadgeText.Foreground = (Brush)FindResource(health.IsHealthy ? "Theme.Income" : "Theme.Expense");

            var sizeDisplay = health.FileSizeBytes >= 1024 * 1024
                ? $"{health.FileSizeBytes / 1048576d:0.##} MB"
                : $"{Math.Max(1, health.FileSizeBytes / 1024d):0.#} KB";
            DbSizeAndFragText.Text = $"{sizeDisplay} · %{health.FragmentationPercent:0.#} boşluk";
            DbIndexStatusText.Text = $"{health.ExistingRecommendedIndexCount} hazır · {health.MissingRecommendedIndexCount} eksik";
            DbOrphanStatusText.Text = $"{health.TotalOrphanItems} yetim ({health.OrphanAttachmentFiles} dosya)";
            DbTopTablesText.Text = health.TableCounts.Count == 0
                ? "Tablo yok"
                : string.Join(" · ", health.TableCounts.Take(3).Select(t => $"{t.TableName}: {t.RowCount:N0}"));
            if (!string.IsNullOrWhiteSpace(_viewModel.LastOptimizationSummary))
                DbMaintenanceNoteText.Text = $"Son bakım: {_viewModel.LastOptimizationSummary}";
        }

            StatusText.Text = _viewModel.StatusMessage;
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void ThemeModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || ThemeModeCombo.SelectedItem is not ThemeOption option)
            return;

        try
        {
            _viewModel.SetThemeMode(option.Mode);
            ThemeManager.ApplyTheme(option.Mode);
            StatusText.Text = _viewModel.StatusMessage;
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Tema uygulanamadı.\n\n{ex.Message}",
                "Tema Modu", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || LanguageCombo.SelectedItem is not LanguageOption option)
            return;

        try
        {
            _viewModel.SetLanguageCode(option.Code);
            LocalizationManager.ApplyLanguage(option.Code);
            StatusText.Text = _viewModel.StatusMessage;
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Dil değiştirilemedi.\n\n{ex.Message}",
                "Dil / Language", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.BaseCurrency = BaseCurrencyCombo.SelectedItem?.ToString() ?? AppSettings.Default.BaseCurrency;
            _viewModel.DefaultForecastMonths = (ForecastMonthsCombo.SelectedItem as ForecastOption)?.Months ?? 6;
            if (ThemeModeCombo?.SelectedItem is ThemeOption themeOption)
                _viewModel.ThemeMode = themeOption.Mode;
            if (LanguageCombo?.SelectedItem is LanguageOption languageOption)
                _viewModel.LanguageCode = languageOption.Code;
            if (MarketAutoRefreshCombo?.SelectedItem is AutoRefreshOption refreshOption)
                _viewModel.MarketAutoRefreshMinutes = refreshOption.Minutes;
            _viewModel.AutoBackupBeforeWrite = AutoBackupCheck.IsChecked ?? true;
            _viewModel.MinimizeToTrayOnClose = MinimizeToTrayCheck?.IsChecked ?? false;
            _viewModel.DailySilentBackupEnabled = DailySilentBackupCheck?.IsChecked ?? false;
            _viewModel.SaveSettings();
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Tercihler kaydedilemedi.\n\n{ex.Message}",
                "Ayarlar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.CreateBackup();
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yedek oluşturulamadı.\n\n{ex.Message}",
                "Yedekleme", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PruneBackups_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.PruneBackups(20);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Eski yedekler temizlenemedi.\n\n{ex.Message}",
                "Yedekleme", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DatabaseBackupInfo backup })
            return;

        var confirm = ThemedMessageDialog.Show(
            Window.GetWindow(this),
            $"Veritabanı '{backup.FileName}' ({backup.CreatedAtDisplay}) yedeğine geri yüklenecek.\n\nMevcut durumunuzun güvenlik yedeği önce otomatik olarak alınacaktır. Devam edilsin mi?",
            "Yedekten Geri Yükle",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            _viewModel.RestoreBackup(backup.FullPath);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Yedekten geri yükleme başarısız oldu.\n\n{ex.Message}",
                "Yedekten Geri Yükle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.NewRuleKeyword = RuleKeywordBox.Text;
            _viewModel.NewRuleCategory = RuleCategoryBox.Text;
            _viewModel.NewRuleAutoTag = RuleAutoTagBox.Text;
            _viewModel.NewRuleTransactionType = (RuleTypeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Tümü";
            _viewModel.AddCustomRule();
            RuleKeywordBox.Text = string.Empty;
            RuleCategoryBox.Text = string.Empty;
            RuleAutoTagBox.Text = string.Empty;
            RuleTypeCombo.SelectedIndex = 0;
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Kural eklenemedi.\n\n{ex.Message}",
                "Kategori Kuralı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: RuleRowVm row })
            return;

        try
        {
            _viewModel.DeleteCustomRule(row.Id);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Kural silinemedi.\n\n{ex.Message}",
                "Kategori Kuralı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ExportEncryptedBackup_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var saveDialog = new SaveFileDialog
        {
            Title = "Şifreli Taşınabilir Yedek Dışa Aktar",
            Filter = "Şifreli Finans Yedeği (*.pftbak)|*.pftbak",
            DefaultExt = EncryptedBackupService.FileExtension,
            AddExtension = true,
            FileName = $"finans-yedek-{DateTime.Today:yyyy-MM-dd}{EncryptedBackupService.FileExtension}",
            OverwritePrompt = true
        };
        if (saveDialog.ShowDialog(owner) != true)
            return;

        var passwordDialog = new PasswordDialogWindow(PasswordDialogMode.Export) { Owner = owner };
        if (passwordDialog.ShowDialog() != true)
            return;

        SetEncryptedButtonsEnabled(false);
        try
        {
            StatusText.Text = "Veritabanı AES-256-GCM ile şifrelenip sıkıştırılıyor...";
            var result = await _viewModel.ExportEncryptedBackupAsync(saveDialog.FileName, passwordDialog.EnteredPassword);
            SyncFromViewModel();
            ThemedMessageDialog.Show(owner,
                $"Şifreli yedek başarıyla kaydedildi:\n{result.OutputPath}\nBoyut: {result.PackageBytes:N0} bayt (AES-256-GCM · PBKDF2 {result.Iterations:N0})",
                "Şifreli Dışa Aktarma Tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SyncFromViewModel();
            ThemedMessageDialog.Show(owner, $"Şifreli yedek oluşturulamadı.\n\n{ex.Message}",
                "Şifreli Dışa Aktarma", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetEncryptedButtonsEnabled(true);
        }
    }

    private async void ImportEncryptedBackup_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var openDialog = new OpenFileDialog
        {
            Title = "Şifreli Yedek Dosyası Seç (.pftbak)",
            Filter = "Şifreli Finans Yedeği (*.pftbak)|*.pftbak",
            DefaultExt = EncryptedBackupService.FileExtension
        };
        if (openDialog.ShowDialog(owner) != true)
            return;

        var passwordDialog = new PasswordDialogWindow(PasswordDialogMode.Import) { Owner = owner };
        if (passwordDialog.ShowDialog() != true)
            return;

        SetEncryptedButtonsEnabled(false);
        try
        {
            StatusText.Text = "Şifreli yedek doğrulanıyor, çözülüyor ve atomik olarak geri yükleniyor...";
            var result = await _viewModel.ImportEncryptedBackupAsync(openDialog.FileName, passwordDialog.EnteredPassword);
            SyncFromViewModel();
            ThemedMessageDialog.Show(owner,
                $"Şifreli yedek başarıyla geri yüklendi:\n{result.PackagePath}\n\nÖnceki durumunuz için otomatik güvenlik yedeği alındı.",
                "Şifreli Geri Yükleme Tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SyncFromViewModel();
            ThemedMessageDialog.Show(owner, $"Şifreli yedek içe aktarılamadı.\n\n{ex.Message}",
                "Şifreli İçe Aktarma", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetEncryptedButtonsEnabled(true);
        }
    }

    private void SetAppLock_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        string? currentSecret = null;
        if (_viewModel.IsAppLockEnabled)
        {
            var verify = new PasswordDialogWindow(PasswordDialogMode.AppLockVerify) { Owner = owner };
            if (verify.ShowDialog() != true) return;
            currentSecret = verify.EnteredPassword;
        }

        var setDialog = new PasswordDialogWindow(PasswordDialogMode.AppLockSet) { Owner = owner };
        if (setDialog.ShowDialog() != true) return;

        var idleMinutes = LockIdleCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var mins)
            ? mins
            : 15;

        try
        {
            _viewModel.EnableOrChangeAppLock(setDialog.EnteredPassword, idleMinutes, currentSecret);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(owner, ex.Message, "Uygulama Kilidi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DisableAppLock_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var verify = new PasswordDialogWindow(PasswordDialogMode.AppLockVerify) { Owner = owner };
        if (verify.ShowDialog() != true) return;

        try
        {
            _viewModel.DisableAppLock(verify.EnteredPassword);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(owner, ex.Message, "Uygulama Kilidi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SaveLockTimeout_Click(object sender, RoutedEventArgs e)
    {
        var idleMinutes = LockIdleCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var mins)
            ? mins
            : 15;

        try
        {
            _viewModel.UpdateLockIdleTimeout(idleMinutes);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Hareketsizlik Kilidi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TogglePrivacySettings_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.TogglePrivacyMode();
        SyncFromViewModel();
    }

    private void CreateDemoWorkspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.CreateOrResetDemoWorkspace();
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Demo çalışma alanı oluşturulamadı.\n\n{ex.Message}",
                "Demo Çalışma Alanı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RemoveDemoWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var confirm = ThemedMessageDialog.Show(
            Window.GetWindow(this),
            $"'{DemoWorkspaceSeeder.DemoWorkspaceName}' çalışma alanı ve içindeki tüm örnek kayıtlar silinecek.\n\nKişisel çalışma alanınızdaki veriler kesinlikle korunur. Devam edilsin mi?",
            "Demo Alanını Temizle",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            _viewModel.RemoveDemoWorkspace();
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Demo çalışma alanı temizlenemedi.\n\n{ex.Message}",
                "Demo Çalışma Alanı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetEncryptedButtonsEnabled(bool enabled)
    {
        ExportEncryptedBackupButton.IsEnabled = enabled;
        ImportEncryptedBackupButton.IsEnabled = enabled;
        CreateBackupButton.IsEnabled = enabled;
        PruneBackupsButton.IsEnabled = enabled;
        if (OptimizeDatabaseButton is not null)
            OptimizeDatabaseButton.IsEnabled = enabled;
    }

    private async void OptimizeDatabase_Click(object sender, RoutedEventArgs e)
    {
        SetEncryptedButtonsEnabled(false);
        try
        {
            await _viewModel.OptimizeDatabaseAsync();
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Veritabanı bakımı tamamlanamadı.\n\n{ex.Message}",
                "Veritabanı Sağlığı & Bakım", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetEncryptedButtonsEnabled(true);
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (CheckUpdatesButton is not null)
            CheckUpdatesButton.IsEnabled = false;
        try
        {
            var result = await _viewModel.CheckForUpdatesAsync();
            SyncFromViewModel();
            if (result.Status == UpdateCheckStatus.UpdateAvailable)
            {
                ThemedMessageDialog.Show(Window.GetWindow(this), result.Message,
                    "Güncelleme Mevcut", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Güncelleme kontrolü başarısız.\n\n{ex.Message}",
                "Güncelleme Kontrolü", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (CheckUpdatesButton is not null)
                CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void OpenReleaseUrl_Click(object sender, RoutedEventArgs e)
    {
        if (OpenReleaseUrlButton?.Tag is not string rawUrl ||
            !Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
            return;

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    private sealed record ForecastOption(int Months, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record ThemeOption(AppThemeMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record LanguageOption(string Code, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record AutoRefreshOption(int Minutes, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record RuleRowVm(int Id, string Keyword, string Category, string AutoTagDisplay, string TypeDisplay, int Priority);
}
