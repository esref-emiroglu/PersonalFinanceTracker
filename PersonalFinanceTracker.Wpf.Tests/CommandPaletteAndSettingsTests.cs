using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class CommandPaletteAndSettingsTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void AppPreferenceStore_IsReadOnlyWithoutTable_AndPersistsSettingsSafely()
    {
        var root = CreateTempRoot("PrefReadOnly");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var hashBefore = HashFile(path);

            var database = FinanceDatabase.ForTest(path, root);
            var store = new AppPreferenceStore(database);
            var initial = store.Load();
            Assert.Equal("TRY", initial.BaseCurrency);
            Assert.True(initial.AutoBackupBeforeWrite);
            Assert.Equal(6, initial.DefaultForecastMonths);
            Assert.Equal(hashBefore, HashFile(path));

            store.Save(new AppSettings("USD", false, 12, "yyyy-MM-dd"));
            var reloaded = store.Load();
            Assert.Equal("USD", reloaded.BaseCurrency);
            Assert.False(reloaded.AutoBackupBeforeWrite);
            Assert.Equal(12, reloaded.DefaultForecastMonths);
            Assert.Equal("yyyy-MM-dd", reloaded.DateFormat);

            Assert.Throws<ArgumentException>(() => store.Save(new AppSettings("INVALID", true, 6, "dd.MM.yyyy")));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void BackupRestoreService_CreatesVerifiedBackup_RestoresDataAtomically_AndRejectsOutsidePath()
    {
        var root = CreateTempRoot("BackupRestore");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);
            var service = new BackupRestoreService(database);
            var readStore = new ReadOnlyFinanceStore(database, 1);
            var writeStore = new TransactionWriteStore(database, 1);

            var baselineCount = readStore.Load().Transactions.Count;
            var backup = service.CreateManualBackup();
            Assert.True(backup.IsValid);
            Assert.Equal("ok", backup.IntegrityStatus, StringComparer.OrdinalIgnoreCase);

            writeStore.Add(new FinanceTransaction(0, "Gider", "Geri Alınacak Test İşlemi", 9_999m, "Market", DateTime.Today));
            Assert.Equal(baselineCount + 1, readStore.Load().Transactions.Count);

            var restoreResult = service.RestoreFromBackup(backup.FullPath);
            Assert.True(File.Exists(restoreResult.PreRestoreBackupPath));
            Assert.Equal(baselineCount, readStore.Load().Transactions.Count);
            Assert.DoesNotContain(readStore.Load().Transactions, t => t.Description == "Geri Alınacak Test İşlemi");

            var outsideFile = Path.Combine(root, "outside.db");
            File.WriteAllBytes(outsideFile, [1, 2, 3]);
            Assert.Throws<InvalidOperationException>(() => service.RestoreFromBackup(outsideFile));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void GlobalSearchService_FindsNavigationActionsTransactionsAccountsAndInvestments()
    {
        var root = CreateTempRoot("GlobalSearch");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var search = container.GlobalSearchService;

            var defaults = search.Search(string.Empty);
            Assert.Contains(defaults, x => x.Kind == CommandPaletteItemKind.Navigation && x.TargetPage == "settings");
            Assert.Contains(defaults, x => x.Kind == CommandPaletteItemKind.Action && x.ActionKey == "action:backup");

            var thyaoMatches = search.Search("THYAO");
            Assert.Contains(thyaoMatches, x => x.Kind == CommandPaletteItemKind.Investment && x.TargetPage == "investments");

            var accountMatches = search.Search("Banka");
            Assert.Contains(accountMatches, x => x.Kind == CommandPaletteItemKind.Account && x.TargetPage == "accounts");

            var navMatches = search.Search("yedek");
            Assert.Contains(navMatches, x => x.ActionKey == "action:backup" || x.TargetPage == "settings");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void SettingsViewModel_RunsHeadless_ManagesPreferencesRulesAndBackupRestore()
    {
        var root = CreateTempRoot("SettingsVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var vm = container.GetRequiredService<SettingsViewModel>();
            var restoredRaised = false;
            vm.DatabaseRestored += () => restoredRaised = true;

            vm.Refresh();
            Assert.True(vm.IsTestDatabase);
            Assert.Equal("TRY", vm.BaseCurrency);
            Assert.True(vm.BuiltInRuleCount > 0);

            vm.BaseCurrency = "EUR";
            vm.DefaultForecastMonths = 12;
            vm.SaveSettingsCommand.Execute(null);
            Assert.Contains("EUR", vm.StatusMessage, StringComparison.Ordinal);

            vm.NewRuleKeyword = "kitapyurdu";
            vm.NewRuleCategory = "Eğitim";
            vm.NewRuleTransactionType = "Gider";
            vm.AddRuleCommand.Execute(null);
            Assert.Contains(vm.CustomRules, r => r.Keyword == "kitapyurdu" && r.Category == "Eğitim");

            var createdRule = Assert.Single(vm.CustomRules, r => r.Keyword == "kitapyurdu");
            var snapshotBackup = vm.CreateBackup();
            Assert.True(vm.Backups.Count >= 1);

            vm.DeleteRuleCommand.Execute(createdRule.Id);
            Assert.DoesNotContain(vm.CustomRules, r => r.Keyword == "kitapyurdu");

            vm.RestoreBackupCommand.Execute(snapshotBackup.FullPath);
            Assert.True(restoredRaised);
            Assert.Contains(vm.CustomRules, r => r.Keyword == "kitapyurdu");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void CommandPaletteViewModel_RunsHeadless_FiltersAndNavigatesSelection()
    {
        var root = CreateTempRoot("PaletteVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var vm = container.GetRequiredService<CommandPaletteViewModel>();

            Assert.True(vm.Results.Count >= 10);
            Assert.Equal(0, vm.SelectedIndex);
            var first = vm.SelectedItem;
            vm.MoveSelectionDown();
            Assert.Equal(1, vm.SelectedIndex);
            Assert.NotEqual(first, vm.SelectedItem);
            vm.MoveSelectionUp();
            Assert.Equal(0, vm.SelectedIndex);

            vm.Query = "THYAO";
            Assert.NotEmpty(vm.Results);
            Assert.NotNull(vm.SelectedItem);
            Assert.Contains("THYAO", vm.SelectedItem!.Title, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void MainWindow_OpensSettingsView_AndCommandPalette_AndCapturesVisualReview()
    {
        var root = CreateTempRoot("SettingsPaletteUi");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);
            // Seed one verified backup & custom rule for realistic visual showcase.
            new BackupRestoreService(database).CreateManualBackup();
            new CategoryRuleStore(database, 1).AddRule(new CategoryRuleInput("starbucks", "Yeme İçme", "Gider", 100));

            wpf.Invoke(() =>
            {
                var main = new MainWindow(database) { Width = 1920, Height = 1080 };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var settingsButton = Assert.IsType<Button>(main.FindName("SettingsNavButton"));
                    settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, settingsButton));
                    main.UpdateLayout();

                    var settingsPage = Assert.IsType<ContentControl>(main.FindName("SettingsPage"));
                    Assert.Equal(Visibility.Visible, settingsPage.Visibility);
                    var settingsView = Assert.IsType<SettingsView>(settingsPage.Content);
                    settingsView.UpdateLayout();

                    var backupsGrid = Assert.IsType<DataGrid>(settingsView.FindName("BackupsGrid"));
                    Assert.True(backupsGrid.Items.Count >= 1);
                    var rulesGrid = Assert.IsType<DataGrid>(settingsView.FindName("RulesGrid"));
                    Assert.True(rulesGrid.Items.Count >= 1);

                    CaptureWindow(main, "settings-1920x1080.png");

                    var palette = main.CreateCommandPaletteWindow();
                    try
                    {
                        palette.Show();
                        palette.SetQuery("THYAO");
                        palette.UpdateLayout();

                        var resultsList = Assert.IsType<ListBox>(palette.FindName("ResultsList"));
                        Assert.True(resultsList.Items.Count >= 1);
                        CaptureWindow(palette, "command-palette-1920x1080.png");
                    }
                    finally
                    {
                        palette.Close();
                    }
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void CaptureWindow(Window window, string fileName)
    {
        window.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var outputDirectory = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-VisualReview");
        Directory.CreateDirectory(outputDirectory);
        using var output = File.Create(Path.Combine(outputDirectory, fileName));
        encoder.Save(output);
    }

    private static string CreateTempRoot(string prefix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"PersonalFinanceTracker.{prefix}", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch (IOException) { }
    }
}
