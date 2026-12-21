using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PersonalFinanceTracker.Core.Infrastructure;
using PersonalFinanceTracker.Core.Services;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class UxThemeAndUpdateTests
{
    [Fact]
    public void DrillDownNavigation_FiltersTransactionsByCategoryTagAndMonth()
    {
        var root = CreateTempRoot("DrillDown");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var wsId = new WorkspaceStore(db).Create("DrillDownTest", WorkspaceType.Personal);
            var wsCtx = new WorkspaceContext();
            wsCtx.Select(new WorkspaceRecord(wsId, "DrillDownTest", WorkspaceType.Personal, DateTime.UtcNow));

            var services = FinanceServiceContainer.CreateForDatabase(db, wsCtx);
            var txStore = services.CreateTransactionWriteStore();
            var tagStore = services.CreateTransactionTagStore();

            var id1 = txStore.Add(new FinanceTransaction(0, "Gider", "Migros Market", 1250m, "Market", new DateTime(2026, 3, 10)));
            var id2 = txStore.Add(new FinanceTransaction(0, "Gider", "Akşam Yemeği", 850m, "Restoran", new DateTime(2026, 3, 18)));
            var id3 = txStore.Add(new FinanceTransaction(0, "Gider", "Nisan Market", 920m, "Market", new DateTime(2026, 4, 5)));
            var id4 = txStore.Add(new FinanceTransaction(0, "Gelir", "Maaş", 45000m, "Maaş", new DateTime(2026, 3, 1)));

            tagStore.SetTagsForTransaction(id2, ["#dogumgunu"]);
            tagStore.SetTagsForTransaction(id3, ["#ev"]);

            TransactionFilterRequest? observedEvent = null;
            services.NavigationContext.TransactionsDrillDownRequested += (_, req) => observedEvent = req;

            var categoryReq = new TransactionFilterRequest(
                Category: "Market",
                TransactionType: "Gider",
                FromDate: new DateTime(2026, 3, 1),
                ToDate: new DateTime(2026, 3, 31));
            services.NavigationContext.RequestTransactionsDrillDown(categoryReq);

            Assert.Same(categoryReq, observedEvent);
            var consumed = services.NavigationContext.ConsumePendingTransactionFilter();
            Assert.Same(categoryReq, consumed);
            Assert.Null(services.NavigationContext.ConsumePendingTransactionFilter());

            var vm = services.GetRequiredService<TransactionsViewModel>();
            vm.Refresh();
            vm.ApplyFilterRequest(categoryReq);
            Assert.Single(vm.FilteredTransactions);
            Assert.Equal(id1, vm.FilteredTransactions[0].Id);

            // Drill-down by #tag
            vm.ApplyFilterRequest(new TransactionFilterRequest(Tag: "#dogumgunu"));
            Assert.Single(vm.FilteredTransactions);
            Assert.Equal(id2, vm.FilteredTransactions[0].Id);

            // Drill-down by month (all types in March 2026)
            vm.ApplyFilterRequest(new TransactionFilterRequest(
                FromDate: new DateTime(2026, 3, 1),
                ToDate: new DateTime(2026, 3, 31)));
            Assert.Equal(3, vm.FilteredCount);
            Assert.Contains(vm.FilteredTransactions, x => x.Id == id4);
            Assert.DoesNotContain(vm.FilteredTransactions, x => x.Id == id3);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void BulkActions_CategoryTagAndDelete_AreAtomicAndCleanRelatedRecords()
    {
        var root = CreateTempRoot("BulkActions");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var receiptSource = Path.Combine(root, "fis-toplu.txt");
        try
        {
            File.WriteAllText(receiptSource, "dummy receipt");
            var pdfReceipt = Path.Combine(root, "fis-toplu.pdf");
            File.WriteAllBytes(pdfReceipt, Encoding.ASCII.GetBytes("%PDF-1.4\n%test"));

            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var wsId = new WorkspaceStore(db).Create("BulkTest", WorkspaceType.Personal);
            var wsCtx = new WorkspaceContext();
            wsCtx.Select(new WorkspaceRecord(wsId, "BulkTest", WorkspaceType.Personal, DateTime.UtcNow));

            var services = FinanceServiceContainer.CreateForDatabase(db, wsCtx);
            var vm = services.GetRequiredService<TransactionsViewModel>();

            var id1 = vm.AddTransaction(new FinanceTransaction(0, "Gider", "Kalem 1", 400m, "Genel", DateTime.Today));
            var id2 = vm.AddTransaction(new FinanceTransaction(0, "Gider", "Kalem 2", 600m, "Genel", DateTime.Today));
            var id3 = vm.AddTransaction(new FinanceTransaction(0, "Gider", "Korunan Kalem", 250m, "Sağlık", DateTime.Today));

            vm.SetTransactionSplits(id1,
            [
                new TransactionSplitInput("Market", 250m),
                new TransactionSplitInput("Ulaşım", 150m)
            ]);
            var attachment = vm.AttachReceipt(id2, pdfReceipt);
            var storedFile = vm.ResolveAttachmentPath(attachment.StoredFileName);
            Assert.True(File.Exists(storedFile));

            // Bulk assign category
            var updatedCategoryCount = vm.BulkAssignCategory([id1, id2], "Alışveriş");
            Assert.Equal(2, updatedCategoryCount);
            Assert.Equal("Alışveriş", vm.AllTransactions.Single(x => x.Id == id1).Category);
            Assert.Equal("Alışveriş", vm.AllTransactions.Single(x => x.Id == id2).Category);
            Assert.Equal("Sağlık", vm.AllTransactions.Single(x => x.Id == id3).Category);

            // Bulk add tags (idempotent for repeats)
            var taggedCount = vm.BulkAddTags([id1, id2], ["#toplu", "Toplu", "#kontrol2026"]);
            Assert.Equal(2, taggedCount);
            Assert.Equal(2, vm.LoadTransactionTags(id1).Count);
            Assert.Contains("#toplu", vm.LoadTransactionTags(id1));
            Assert.Contains("#kontrol2026", vm.LoadTransactionTags(id2));

            // Verify atomicity on bad ID before bulk delete succeeds
            Assert.Throws<InvalidOperationException>(() => vm.BulkAssignCategory([id1, 999999], "Bozuk"));
            vm.Refresh();
            Assert.Equal("Alışveriş", vm.AllTransactions.Single(x => x.Id == id1).Category);

            // Bulk delete id1 and id2 -> removes splits, tags, and stored receipt file; leaves id3 intact
            var deletedCount = vm.BulkDeleteTransactions([id1, id2]);
            Assert.Equal(2, deletedCount);
            Assert.Single(vm.AllTransactions);
            Assert.Equal(id3, vm.AllTransactions[0].Id);
            Assert.Empty(vm.LoadTransactionSplits(id1));
            Assert.Empty(vm.LoadTransactionTags(id1));
            Assert.Empty(vm.LoadTransactionAttachments(id2));
            Assert.False(File.Exists(storedFile));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task AppUpdateService_ParsesSemVer_AndHandlesOnlineUpToDateAndOfflineResponses()
    {
        Assert.True(AppUpdateService.TryParseSemVer("v2.3.4", out var parsed));
        Assert.Equal(new Version(2, 3, 4), parsed);
        Assert.True(AppUpdateService.CompareSemVer("v2.2.0", "2.1.0") > 0);
        Assert.Equal(0, AppUpdateService.CompareSemVer("v2.1.0-rc.1", "2.1.0"));

        var root = CreateTempRoot("UpdateCheck");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            // 1. Update available
            using var updateHandler = new StubHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"tag_name":"v2.2.0","html_url":"https://github.com/MUH4FIZ/PersonalFinanceTracker/releases/tag/v2.2.0","body":"Yeni sürüm"}""",
                        Encoding.UTF8,
                        "application/json")
                });
            var updateService = new AppUpdateService(updateHandler, currentVersion: "2.1.0", releasesApiUrl: "https://api.github.com/repos/MUH4FIZ/PersonalFinanceTracker/releases/latest");
            var services = FinanceServiceContainer.CreateForDatabase(db, appUpdateService: updateService);
            var settingsVm = new SettingsViewModel(services);

            var availResult = await settingsVm.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckStatus.UpdateAvailable, availResult.Status);
            Assert.Equal("2.1.0", availResult.CurrentVersion);
            Assert.Equal("2.2.0", availResult.LatestVersion);
            Assert.Contains("releases/tag/v2.2.0", availResult.ReleaseUrl);
            Assert.Same(availResult, settingsVm.LastUpdateCheck);

            // 2. Up to date
            using var currentHandler = new StubHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"tag_name":"v2.1.0","html_url":"https://github.com/MUH4FIZ/PersonalFinanceTracker/releases/tag/v2.1.0"}""",
                        Encoding.UTF8,
                        "application/json")
                });
            var upToDateService = new AppUpdateService(currentHandler, currentVersion: "2.1.0");
            var upToDateResult = await upToDateService.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckStatus.UpToDate, upToDateResult.Status);

            // 3. HTTP error & network exception fallback (never throws)
            using var httpErrHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var errResult = await new AppUpdateService(httpErrHandler, currentVersion: "2.1.0").CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckStatus.OfflineOrUnavailable, errResult.Status);

            using var offlineHandler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Offline"));
            var offlineResult = await new AppUpdateService(offlineHandler, currentVersion: "2.1.0").CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckStatus.OfflineOrUnavailable, offlineResult.Status);
        }
        finally
        {
            Cleanup(root);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private static string CreateTempRoot(string prefix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"PersonalFinanceTracker.{prefix}", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
    }
}

[Collection(WpfUiTestCollection.Name)]
public sealed class UxThemeWpfTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void ThemeMode_PersistsAndSwapsWpfDictionariesCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.ThemeWpf", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            var services = FinanceServiceContainer.CreateForDatabase(db);
            var settingsVm = new SettingsViewModel(services);
            settingsVm.Refresh();
            Assert.Equal(AppThemeMode.Dark, settingsVm.ThemeMode);

            settingsVm.SetThemeMode(AppThemeMode.Light);
            Assert.Equal(AppThemeMode.Light, services.AppPreferenceStore.Load().ThemeMode);

            wpf.Invoke(() =>
            {
                try
                {
                    var darkDict = new ResourceDictionary { Source = new Uri("pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/DarkTheme.xaml", UriKind.Absolute) };
                    var lightDict = new ResourceDictionary { Source = new Uri("pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/LightTheme.xaml", UriKind.Absolute) };

                    Assert.Equal(darkDict.Keys.Count, lightDict.Keys.Count);
                    foreach (var key in darkDict.Keys)
                    {
                        Assert.True(lightDict.Contains(key), $"LightTheme.xaml is missing resource key '{key}'.");
                    }

                    ThemeManager.ApplyTheme(AppThemeMode.Light);
                    var lightBg = Assert.IsType<SolidColorBrush>(Application.Current.Resources["Theme.Background"]);
                    Assert.Equal(Color.FromRgb(0xF6, 0xF7, 0xF9), lightBg.Color);
                    Assert.True(ThemeManager.IsLightActive);

                    var main = new MainWindow(services);
                    try
                    {
                        main.Show();
                        main.UpdateLayout();

                        // Trigger drill-down navigation inside live MainWindow
                        services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(Category: "Market"));
                        main.UpdateLayout();

                        var txPage = Assert.IsType<ContentControl>(main.FindName("TransactionsPage"));
                        Assert.Equal(Visibility.Visible, txPage.Visibility);
                        var txView = Assert.IsType<TransactionsView>(txPage.Content);
                        var grid = Assert.IsType<DataGrid>(txView.FindName("TransactionsGrid"));
                        Assert.Equal(DataGridSelectionMode.Extended, grid.SelectionMode);

                        // Live swap back to Dark (Midnight Glass) while window is open
                        ThemeManager.ApplyTheme(AppThemeMode.Dark);
                        var darkBg = Assert.IsType<SolidColorBrush>(Application.Current.Resources["Theme.Background"]);
                        Assert.Equal(Color.FromRgb(0x06, 0x09, 0x13), darkBg.Color);
                        Assert.False(ThemeManager.IsLightActive);
                    }
                    finally
                    {
                        main.Close();
                    }
                }
                finally
                {
                    ThemeManager.ApplyTheme(AppThemeMode.Dark);
                }
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
