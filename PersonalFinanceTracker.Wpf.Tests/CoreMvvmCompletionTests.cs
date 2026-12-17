using System.IO;
using System.Text;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class CoreMvvmCompletionTests
{
    [Fact]
    public void FinanceServiceContainer_ResolvesAllSevenCoreViewModels()
    {
        var root = CreateTempRoot("DiAllSeven");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));

            Assert.NotNull(container.GetRequiredService<DashboardViewModel>());
            Assert.NotNull(container.GetRequiredService<TransactionsViewModel>());
            Assert.NotNull(container.GetRequiredService<AccountsViewModel>());
            Assert.NotNull(container.GetRequiredService<InvestmentsViewModel>());
            Assert.NotNull(container.GetRequiredService<ReportsViewModel>());
            Assert.NotNull(container.GetRequiredService<SettingsViewModel>());
            Assert.NotNull(container.GetRequiredService<CommandPaletteViewModel>());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void DashboardViewModel_RunsHeadless_ComputesTotalsTrendAccounts_AndRefreshesOnWorkspaceSwitch()
    {
        var root = CreateTempRoot("HeadlessDashboardVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var vm = container.GetRequiredService<DashboardViewModel>();

            vm.Refresh();
            Assert.False(vm.HasLoadError);
            Assert.True(vm.TotalIncome > 0m);
            Assert.True(vm.TotalExpense > 0m);
            Assert.Equal(vm.TotalIncome - vm.TotalExpense, vm.CumulativeNetBalance);
            Assert.True(vm.RecentTransactions.Count > 0 && vm.RecentTransactions.Count <= 5);
            Assert.NotEmpty(vm.CategoryExpenses);
            Assert.NotEmpty(vm.ActiveAccounts);
            Assert.NotNull(vm.InvestmentSummary);
            Assert.Equal(6, vm.CashflowTrend.Count);

            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            vm.SetCashflowPeriodCommand.Execute(3);
            Assert.Equal(3, vm.CashflowTrend.Count);
            Assert.Contains(nameof(DashboardViewModel.CashflowTrend), changed);

            // Switch to empty secondary workspace and verify clean scoped reload.
            var newId = container.WorkspaceStore.Create("İş Hesabı", WorkspaceType.Business);
            var catalog = container.WorkspaceStore.LoadCatalog();
            container.WorkspaceContext.Load(catalog);
            container.WorkspaceContext.Select(catalog.Workspaces.Single(w => w.Id == newId));

            vm.Refresh();
            Assert.Equal(0m, vm.TotalIncome);
            Assert.Equal(0m, vm.TotalExpense);
            Assert.Empty(vm.Transactions);
            Assert.Empty(vm.ActiveAccounts);
            Assert.Null(vm.InvestmentSummary);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task TransactionsViewModel_RunsHeadless_FiltersSearchesCrudExportsCsv_AndScopesByWorkspace()
    {
        var root = CreateTempRoot("HeadlessTransactionsVm");
        var path = Path.Combine(root, "transactions-preview.db");
        var csvPath = Path.Combine(root, "export.csv");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var vm = container.GetRequiredService<TransactionsViewModel>();
            var eventsCount = 0;
            vm.RecordsChanged += () => eventsCount++;

            vm.Refresh();
            Assert.Null(vm.LoadErrorMessage);
            var baselineCount = vm.AllTransactions.Count;
            Assert.True(baselineCount > 0);
            Assert.NotEmpty(vm.AvailableCategories);

            vm.SelectThisMonthCommand.Execute(null);
            Assert.Equal(TransactionDatePreset.ThisMonth, vm.ActivePreset);
            vm.SelectLastMonthCommand.Execute(null);
            Assert.Equal(TransactionDatePreset.LastMonth, vm.ActivePreset);
            vm.SelectAllTimeCommand.Execute(null);
            Assert.Equal(TransactionDatePreset.AllTime, vm.ActivePreset);
            Assert.Equal(baselineCount, vm.FilteredCount);

            var insertedId = vm.AddTransaction(new FinanceTransaction(0, "Gider", "MVVM Birim Test Kahvesi", 145m, "Yeme İçme", DateTime.Today));
            Assert.Equal(baselineCount + 1, vm.AllTransactions.Count);
            Assert.True(eventsCount >= 1);

            vm.SearchQuery = "MVVM Birim Test";
            Assert.Single(vm.FilteredTransactions);

            vm.ExportCsvCommand.Execute(csvPath);
            Assert.True(File.Exists(csvPath));
            var csv = File.ReadAllText(csvPath, Encoding.UTF8);
            Assert.Contains("MVVM Birim Test Kahvesi", csv, StringComparison.Ordinal);

            var existing = Assert.Single(vm.FilteredTransactions);
            vm.UpdateTransaction(existing with { Amount = 210m });
            Assert.Equal(210m, vm.FilteredTransactions.Single().Amount);

            vm.DeleteTransactionCommand.Execute(insertedId);
            Assert.Empty(vm.FilteredTransactions);

            vm.SelectAllTimeCommand.Execute(null);
            var imported = await vm.ImportTransactionsAsync([
                new FinanceTransaction(0, "Gelir", "Toplu Aktarım Prim", 4_500m, "Maaş", DateTime.Today)
            ]);
            Assert.Equal(1, imported);
            Assert.Contains(vm.AllTransactions, t => t.Description == "Toplu Aktarım Prim");

            var bizId = container.WorkspaceStore.Create("Yan Proje", WorkspaceType.Business);
            var catalog = container.WorkspaceStore.LoadCatalog();
            container.WorkspaceContext.Load(catalog);
            container.WorkspaceContext.Select(catalog.Workspaces.Single(w => w.Id == bizId));
            vm.Refresh();
            Assert.Empty(vm.AllTransactions);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void AccountsViewModel_RunsHeadless_LoadsSummariesTimeline_AndHandlesCreateUpdateArchiveDelete()
    {
        var root = CreateTempRoot("HeadlessAccountsVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var vm = container.GetRequiredService<AccountsViewModel>();
            var eventsCount = 0;
            vm.RecordsChanged += () => eventsCount++;

            vm.Refresh();
            Assert.False(vm.HasLoadError);
            Assert.True(vm.SupportsAccountsSchema);
            Assert.True(vm.SupportsAccountMovementsSchema);
            Assert.True(vm.TotalTryAssets > 0m);
            Assert.NotEmpty(vm.FilteredAccounts);
            Assert.NotNull(vm.SelectedAccount);

            vm.SelectedTypeFilter = FinancialAccountType.CreditCard;
            Assert.All(vm.FilteredAccounts, a => Assert.Equal(FinancialAccountType.CreditCard, a.Type));
            vm.SelectedTypeFilter = null;

            vm.CreateAccountCommand.Execute(new FinancialAccountInput(
                "MVVM Test Bankası", FinancialAccountType.Bank, "Test Bank", "TRY", 15_000m, 0m, 0m));
            var created = Assert.Single(vm.AllAccounts, a => a.Name == "MVVM Test Bankası");
            Assert.Equal(created.Id, vm.SelectedAccountId);
            Assert.True(eventsCount >= 1);

            vm.UpdateAccountCommand.Execute((created.Id, new FinancialAccountInput(
                "MVVM Güncel Banka", FinancialAccountType.Bank, "Test Bank", "TRY", 20_000m, 0m, 0m)));
            Assert.Contains(vm.AllAccounts, a => a.Name == "MVVM Güncel Banka" && a.OpeningBalance == 20_000m);

            vm.ToggleArchiveCommand.Execute(created.Id);
            Assert.DoesNotContain(vm.FilteredAccounts, a => a.Id == created.Id);
            vm.IncludeArchived = true;
            Assert.Contains(vm.FilteredAccounts, a => a.Id == created.Id && a.IsArchived);

            vm.DeleteAccountCommand.Execute(created.Id);
            Assert.DoesNotContain(vm.AllAccounts, a => a.Id == created.Id);

            var bizId = container.WorkspaceStore.Create("Kurumsal", WorkspaceType.Business);
            var catalog = container.WorkspaceStore.LoadCatalog();
            container.WorkspaceContext.Load(catalog);
            container.WorkspaceContext.Select(catalog.Workspaces.Single(w => w.Id == bizId));
            vm.Refresh();
            Assert.Empty(vm.AllAccounts);
            Assert.Equal(0m, vm.TotalTryAssets);
        }
        finally
        {
            Cleanup(root);
        }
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
