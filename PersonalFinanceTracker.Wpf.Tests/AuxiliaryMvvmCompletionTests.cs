using System.IO;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class AuxiliaryMvvmCompletionTests
{
    [Fact]
    public void FinanceServiceContainer_ResolvesAllElevenCoreViewModels()
    {
        var root = CreateTempRoot("DiAllEleven");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));

            Assert.NotNull(container.GetRequiredService<DashboardViewModel>());
            Assert.NotNull(container.GetRequiredService<TransactionsViewModel>());
            Assert.NotNull(container.GetRequiredService<AccountsViewModel>());
            Assert.NotNull(container.GetRequiredService<InvestmentsViewModel>());
            Assert.NotNull(container.GetRequiredService<BudgetsViewModel>());
            Assert.NotNull(container.GetRequiredService<SavingsGoalsViewModel>());
            Assert.NotNull(container.GetRequiredService<RecurringPlansViewModel>());
            Assert.NotNull(container.GetRequiredService<PaymentCalendarViewModel>());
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
    public void BudgetsViewModel_RunsHeadless_ComputesWarningAndExceededStatuses_AndHandlesCrudAndWorkspaceSwitch()
    {
        var root = CreateTempRoot("HeadlessBudgetsVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var txStore = container.CreateTransactionWriteStore();

            // Pick a clean future-safe month/year inside this database (e.g., 2027-03)
            const int year = 2027;
            const int month = 3;
            var monthDay = new DateTime(year, month, 10);
            txStore.Add(new FinanceTransaction(0, "Gider", "Normal Test", 500m, "TestNormal", monthDay));
            txStore.Add(new FinanceTransaction(0, "Gider", "Warning Test", 850m, "TestWarning", monthDay));
            txStore.Add(new FinanceTransaction(0, "Gider", "Exceeded Test", 1_150m, "TestExceeded", monthDay));

            var vm = container.GetRequiredService<BudgetsViewModel>();
            var recordsChangedCount = 0;
            vm.RecordsChanged += () => recordsChangedCount++;
            vm.SetPeriod(year, month);

            vm.AddBudgetCommand.Execute(new BudgetWriteRecord(0, "TestNormal", year, month, 1_000m));
            vm.AddBudgetCommand.Execute(new BudgetWriteRecord(0, "TestWarning", year, month, 1_000m));
            vm.AddBudgetCommand.Execute(new BudgetWriteRecord(0, "TestExceeded", year, month, 1_000m));

            Assert.Equal(3, vm.Budgets.Count);
            Assert.Equal(3_000m, vm.TotalBudget);
            Assert.Equal(2_500m, vm.TotalSpent);
            Assert.Equal(500m, vm.TotalRemaining);
            Assert.Equal(1, vm.WarningCount);
            Assert.Equal(1, vm.ExceededCount);
            Assert.True(recordsChangedCount >= 3);

            var normal = vm.Budgets.Single(b => b.Budget.Category == "TestNormal");
            var warning = vm.Budgets.Single(b => b.Budget.Category == "TestWarning");
            var exceeded = vm.Budgets.Single(b => b.Budget.Category == "TestExceeded");
            Assert.Equal(BudgetHealthStatus.Normal, normal.Status);
            Assert.Equal(BudgetHealthStatus.Warning, warning.Status);
            Assert.Equal(BudgetHealthStatus.Exceeded, exceeded.Status);

            vm.UpdateBudgetCommand.Execute(new BudgetWriteRecord(warning.Budget.Id, "TestWarning", year, month, 2_000m));
            Assert.Equal(0, vm.WarningCount);

            vm.DeleteBudgetCommand.Execute(normal.Budget.Id);
            Assert.Equal(2, vm.Budgets.Count);

            var bizId = container.WorkspaceStore.Create("Kurumsal Bütçe", WorkspaceType.Business);
            var catalog = container.WorkspaceStore.LoadCatalog();
            container.WorkspaceContext.Load(catalog);
            container.WorkspaceContext.Select(catalog.Workspaces.Single(w => w.Id == bizId));
            vm.Refresh();
            Assert.Empty(vm.Budgets);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void SavingsGoalsViewModel_RunsHeadless_ComputesProgressEta_AddsContribution_AndHandlesCrud()
    {
        var root = CreateTempRoot("HeadlessGoalsVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var vm = container.GetRequiredService<SavingsGoalsViewModel>();
            var eventsCount = 0;
            vm.RecordsChanged += () => eventsCount++;

            vm.Refresh();
            Assert.Null(vm.LoadErrorMessage);
            var baselineCount = vm.GoalCount;

            var createdId = vm.AddGoal(new SavingsGoalWriteRecord(0, "MVVM Acil Fonu", 10_000m, 2_500m));
            Assert.Equal(baselineCount + 1, vm.GoalCount);
            var created = vm.Goals.Single(g => g.Goal.Id == createdId);
            Assert.Equal(25m, created.Metrics.Percentage);
            Assert.NotNull(vm.AverageMonthlySavingsPace);
            Assert.NotNull(created.EstimatedMonthsToComplete);

            vm.AddContributionCommand.Execute((createdId, 2_500m));
            var updated = vm.Goals.Single(g => g.Goal.Id == createdId);
            Assert.Equal(5_000m, updated.Goal.Saved);
            Assert.Equal(50m, updated.Metrics.Percentage);

            vm.UpdateGoalCommand.Execute(new SavingsGoalWriteRecord(createdId, "MVVM Tam Fon", 10_000m, 10_000m));
            var completed = vm.Goals.Single(g => g.Goal.Id == createdId);
            Assert.True(completed.Metrics.IsComplete);
            Assert.Equal(0m, completed.EstimatedMonthsToComplete);

            vm.DeleteGoalCommand.Execute(createdId);
            Assert.Equal(baselineCount, vm.GoalCount);
            Assert.True(eventsCount >= 4);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void RecurringPlansViewModel_RunsHeadless_HandlesCrudPauseResume_AndPostsDuePlansToTransactions()
    {
        var root = CreateTempRoot("HeadlessRecurringVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var accountId = container.CreateAccountStore().Load().First().Id;
            var vm = container.GetRequiredService<RecurringPlansViewModel>();
            var eventsCount = 0;
            vm.RecordsChanged += () => eventsCount++;

            vm.Refresh();
            Assert.True(vm.SupportsRecurringSchema);
            var baselinePlanCount = vm.Plans.Count;

            var dueDate = DateTime.Today.AddDays(-2);
            var planId = vm.CreatePlan(new RecurringPlanInput(
                "MVVM Vadesi Gelen Abonelik",
                "Gider",
                750m,
                "Abonelik",
                accountId,
                dueDate,
                RecurrenceFrequency.Monthly,
                null,
                "Otomatik ödeme testi"));

            Assert.Equal(baselinePlanCount + 1, vm.Plans.Count);
            Assert.True(vm.DuePendingCount >= 1);

            // Pause then resume via ToggleActiveCommand
            vm.ToggleActiveCommand.Execute(planId);
            Assert.False(vm.Plans.Single(p => p.Plan.Id == planId).Plan.IsActive);
            vm.ToggleActiveCommand.Execute(planId);
            Assert.True(vm.Plans.Single(p => p.Plan.Id == planId).Plan.IsActive);

            // Post due plans to real SQLite transactions
            var txCountBefore = container.CreateReadOnlyStore().Load().Transactions.Count;
            var posted = vm.PostDuePlans(DateTime.Today, planId);
            Assert.Equal(1, posted);
            var transactionsAfter = container.CreateReadOnlyStore().Load().Transactions;
            Assert.Equal(txCountBefore + 1, transactionsAfter.Count);
            Assert.Contains(transactionsAfter, t => t.Description.Contains("Otomatik ödeme testi", StringComparison.Ordinal) && t.Amount == 750m);
            Assert.Contains("gerçek işleme dönüştürüldü", vm.StatusMessage, StringComparison.Ordinal);

            // Cancel plan safely
            vm.CancelPlanCommand.Execute(planId);
            Assert.True(vm.Plans.Single(p => p.Plan.Id == planId).Plan.IsCancelled);
            Assert.True(eventsCount >= 5);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void PaymentCalendarViewModel_RunsHeadless_FiltersUpcomingOverdueMonthPlans_AndProcessesOccurrences()
    {
        var root = CreateTempRoot("HeadlessCalendarVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var accountId = container.CreateAccountStore().Load().First().Id;
            var recurringStore = container.CreateRecurringPlanStore();

            var overduePlanId = recurringStore.Create(new RecurringPlanInput(
                "MVVM Gecikmiş Fatura",
                "Gider",
                420m,
                "Faturalar",
                accountId,
                DateTime.Today.AddDays(-3),
                RecurrenceFrequency.Monthly,
                null,
                "Gecikme testi"));

            var vm = container.GetRequiredService<PaymentCalendarViewModel>();
            vm.SelectFilter("overdue");
            Assert.True(vm.OverdueCount >= 1);
            var overdueItem = vm.VisibleOccurrences.First(o => o.PlanId == overduePlanId);

            // Defer to tomorrow -> leaves overdue filter and appears in upcoming
            vm.DeferCommand.Execute((overdueItem, DateTime.Today.AddDays(1)));
            Assert.DoesNotContain(vm.VisibleOccurrences, o => o.PlanId == overduePlanId);

            vm.SelectFilter("upcoming");
            var deferredUpcoming = vm.VisibleOccurrences.First(o => o.PlanId == overduePlanId);
            vm.MarkPaidCommand.Execute(deferredUpcoming);

            vm.SelectFilter("month");
            Assert.True(vm.CompletedCount >= 1);

            vm.SelectFilter("plans");
            Assert.Contains(vm.AllPlans, p => p.Id == overduePlanId);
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
