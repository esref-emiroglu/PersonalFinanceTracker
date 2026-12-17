using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class PortfolioStrategyAndAlertsTests
{
    [Fact]
    public void PortfolioStrategyService_RebalancesBuySellAndNewCashOnly_WithExactPennyConsistency()
    {
        var today = new DateTime(2026, 12, 9);
        var holdings = new List<InvestmentHolding>
        {
            new(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 100m, 500m, 700m, "TRY", today, "", today), // 70_000 Stock
            new(2, 1, "GAU", "Gram Altın", InvestmentAssetType.GoldCommodity, 10m, 2_500m, 3_000m, "TRY", today, "", today) // 30_000 Gold
        };
        var accounts = new List<FinancialAccount>();
        var rates = new List<ExchangeRateQuote>();

        var targets = new List<TargetAllocationEntry>
        {
            new(PortfolioStrategyClass.Stock, 40m),
            new(PortfolioStrategyClass.GoldCommodity, 30m),
            new(PortfolioStrategyClass.Fund, 20m),
            new(PortfolioStrategyClass.Cash, 10m),
            new(PortfolioStrategyClass.Currency, 0m),
            new(PortfolioStrategyClass.Crypto, 0m)
        };

        var strategy = new PortfolioStrategyService();
        // Total = 100_000: Stock 70% (+30% drift!), Gold 30% (0% drift), Fund 0% (-20%), Cash 0% (-10%)
        var plan = strategy.BuildRebalancePlan(holdings, accounts, rates, targets, "TRY", additionalCash: 25_000m);

        Assert.Equal(100_000m, plan.TotalPortfolioValue);
        Assert.True(plan.NeedsRebalancing);
        Assert.Equal(30m, plan.MaxAbsoluteDriftPercent);

        // Mode (a): Buy/Sell must sum to exact 0.00m
        Assert.Equal(0m, plan.Rows.Sum(r => r.BuySellDelta));
        Assert.Equal(-30_000m, plan.Rows.Single(r => r.AssetClass == PortfolioStrategyClass.Stock).BuySellDelta);
        Assert.Equal(20_000m, plan.Rows.Single(r => r.AssetClass == PortfolioStrategyClass.Fund).BuySellDelta);
        Assert.Equal(10_000m, plan.Rows.Single(r => r.AssetClass == PortfolioStrategyClass.Cash).BuySellDelta);

        // Mode (b): New Cash Only (25_000) -> NO negative contributions, sum == exact 25_000.00m
        Assert.All(plan.Rows, r => Assert.True(r.NewCashContribution >= 0m));
        Assert.Equal(25_000m, plan.Rows.Sum(r => r.NewCashContribution));
        Assert.Equal(0m, plan.Rows.Single(r => r.AssetClass == PortfolioStrategyClass.Stock).NewCashContribution);
        Assert.True(plan.Rows.Single(r => r.AssetClass == PortfolioStrategyClass.Fund).NewCashContribution > 0m);

        // Persistence & validation of TargetAllocationStore
        var root = CreateTempRoot("TargetsStore");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var store = new TargetAllocationStore(FinanceDatabase.ForTest(path, root), 1);

            Assert.Throws<ArgumentException>(() => store.SaveTargets(
            [
                new(PortfolioStrategyClass.Stock, 50m),
                new(PortfolioStrategyClass.Cash, 10m)
            ]));

            store.SaveTargets(targets);
            var loaded = store.LoadTargets();
            Assert.Equal(100m, loaded.Sum(t => t.TargetPercent));
            Assert.Equal(40m, loaded.Single(t => t.AssetClass == PortfolioStrategyClass.Stock).TargetPercent);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void PortfolioStrategyService_DecomposesFxAndAssetPriceAttribution_AndComparesBenchmarks()
    {
        var today = new DateTime(2026, 12, 9);
        // Bought 10 AAPL @ $100 when USD/TRY = 30.00 => Cost = 30,000 TRY
        // Now AAPL = $120 and USD/TRY = 35.00 => Value = 10 * 120 * 35 = 42,000 TRY
        // Total Return = +12,000 TRY
        // Asset Price Contribution = 10 * (120 - 100) * 30 = +6,000 TRY
        // FX Contribution = 42,000 - 30,000 - 6,000 = +6,000 TRY
        var holdings = new List<InvestmentHolding>
        {
            new(1, 1, "AAPL", "Apple", InvestmentAssetType.Stock, 10m, 100m, 120m, "USD", today.AddMonths(-6), "", today)
        };
        var currentRates = new List<ExchangeRateQuote>
        {
            new("USD", "TRY", 35m, "TCMB", DateTime.UtcNow)
        };
        var purchaseFx = new Dictionary<int, decimal> { [1] = 30m };

        var strategy = new PortfolioStrategyService();
        var attribution = strategy.CalculateFxAttribution(holdings, currentRates, "TRY", purchaseFx);

        Assert.Equal(30_000m, attribution.TotalCostInBase);
        Assert.Equal(42_000m, attribution.TotalMarketValueInBase);
        Assert.Equal(12_000m, attribution.TotalReturnInBase);
        Assert.Equal(6_000m, attribution.AssetPerformanceContributionInBase);
        Assert.Equal(6_000m, attribution.FxContributionInBase);
        Assert.Equal(attribution.TotalReturnInBase, attribution.AssetPerformanceContributionInBase + attribution.FxContributionInBase);

        var bench = strategy.CompareBenchmarks("TRY", portfolioReturnPercent: 40m, usdTryReturnPercent: 16.67m, goldReturnPercent: 28m, annualInflationPercent: 25m);
        // Real return = ((1.40 / 1.25) - 1) * 100 = 12.00%
        Assert.Equal(12.00m, bench.RealPortfolioReturnPercent);
        Assert.Equal(3, bench.Benchmarks.Count);
        Assert.Equal(15.00m, bench.Benchmarks.Single(b => b.Name.Contains("Enflasyon", StringComparison.Ordinal)).AlphaPercent);
    }

    [Fact]
    public void AlertCenterService_TriggersAllFiveRules_AndPersistsReadAndSnoozeStates()
    {
        var root = CreateTempRoot("AlertRules");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);
            var container = FinanceServiceContainer.CreateForDatabase(database);

            var refDate = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Local);

            // Rule 1: Credit card due within 5 days (StatementDay=2, DueDay=12 => closed Dec 2 due Dec 12 = +3 days)
            var cardId = container.CreateAccountStore().Create(new FinancialAccountInput(
                "Alarm Kartı", FinancialAccountType.CreditCard, "Akbank", "TRY", 0m, 50_000m, 0m, StatementDay: 2, DueDay: 12));
            container.CreateCreditCardStatementService().CreateInstallmentPurchase(new InstallmentPlanInput(
                cardId, "Taksit Test", "Alışveriş", 6_000m, 3, new DateTime(2026, 12, 1)));

            // Rule 2: Due recurring plan on or before Dec 9
            var bankId = container.CreateAccountStore().Create(new FinancialAccountInput(
                "Alarm Bankası", FinancialAccountType.Bank, "Akbank", "TRY", 25_000m, 0m, 0m));
            container.CreateRecurringPlanStore().Create(new RecurringPlanInput(
                "Fatura Planı", "Gider", 500m, "Faturalar", bankId, new DateTime(2026, 12, 5), RecurrenceFrequency.Monthly, null, "Ödeme testi"));

            // Rule 3: Budget >= 80% / >= 100% in Dec 2026
            container.CreateTransactionWriteStore().Add(new FinanceTransaction(0, "Gider", "Aşım Harcaması", 1_200m, "AlarmKategorisi", refDate.Date));
            container.CreateBudgetWriteStore().Add(new BudgetWriteRecord(0, "AlarmKategorisi", 2026, 12, 1_000m));

            // Rule 4: Portfolio drift > 5% already exists in preview DB; ensure no backups exist in Backups/ (Rule 5)
            var backupDir = Path.Combine(root, "Backups");
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, recursive: true);

            var alertService = container.CreateAlertCenterService();
            var alerts = alertService.EvaluateAlerts(refDate);

            Assert.Contains(alerts, a => a.Category == AlertCategory.CreditCardDue);
            Assert.Contains(alerts, a => a.Category == AlertCategory.RecurringDue);
            Assert.Contains(alerts, a => a.Category == AlertCategory.BudgetThreshold);
            Assert.Contains(alerts, a => a.Category == AlertCategory.PortfolioDrift);
            Assert.Contains(alerts, a => a.Category == AlertCategory.BackupStale);

            // MarkAsRead & Snooze persistence
            var backupAlert = alerts.Single(a => a.AlertKey == "backup-stale");
            alertService.MarkAsRead(backupAlert.AlertKey);
            var afterRead = alertService.EvaluateAlerts(refDate);
            Assert.True(afterRead.Single(a => a.AlertKey == "backup-stale").IsRead);

            alertService.SnoozeAlert(backupAlert.AlertKey, TimeSpan.FromDays(2), refDate);
            var afterSnooze = alertService.EvaluateAlerts(refDate);
            Assert.DoesNotContain(afterSnooze, a => a.AlertKey == "backup-stale");

            // After manual backup, BackupStale resolves even if checked in future within 7 days
            container.BackupRestoreService.CreateManualBackup();
            var afterBackup = alertService.EvaluateAlerts(DateTime.Now);
            Assert.DoesNotContain(afterBackup, a => a.AlertKey == "backup-stale");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void HeadlessViewModels_ResolveAllTwelveViewModels_AndRunStrategyAndAlertCenterFlows()
    {
        var root = CreateTempRoot("TwelveVms");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));

            Assert.NotNull(container.GetRequiredService<PortfolioStrategyService>());
            Assert.NotNull(container.GetRequiredService<TargetAllocationStore>());
            Assert.NotNull(container.GetRequiredService<AlertCenterService>());

            // All 12 Core ViewModels resolve cleanly
            Assert.NotNull(container.GetRequiredService<DashboardViewModel>());
            Assert.NotNull(container.GetRequiredService<TransactionsViewModel>());
            Assert.NotNull(container.GetRequiredService<AccountsViewModel>());
            var invVm = container.GetRequiredService<InvestmentsViewModel>();
            Assert.NotNull(container.GetRequiredService<BudgetsViewModel>());
            Assert.NotNull(container.GetRequiredService<SavingsGoalsViewModel>());
            Assert.NotNull(container.GetRequiredService<RecurringPlansViewModel>());
            Assert.NotNull(container.GetRequiredService<PaymentCalendarViewModel>());
            Assert.NotNull(container.GetRequiredService<ReportsViewModel>());
            Assert.NotNull(container.GetRequiredService<SettingsViewModel>());
            Assert.NotNull(container.GetRequiredService<CommandPaletteViewModel>());
            var alertVm = container.GetRequiredService<AlertCenterViewModel>();

            invVm.AdditionalCashAmount = 20_000m;
            invVm.Refresh();
            Assert.NotNull(invVm.RebalancePlan);
            Assert.NotNull(invVm.FxAttribution);
            Assert.NotNull(invVm.BenchmarkSummary);
            Assert.Equal(20_000m, invVm.RebalancePlan!.Rows.Sum(r => r.NewCashContribution));

            alertVm.Refresh();
            Assert.NotEmpty(alertVm.Alerts);
            Assert.True(alertVm.UnreadCount > 0);
            alertVm.MarkAllAsRead();
            Assert.Equal(0, alertVm.UnreadCount);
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
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
    }
}

[Collection(WpfUiTestCollection.Name)]
public sealed class ResponsiveLayoutIntegrationTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void MainScreens_RenderCleanlyWithoutRightEdgeClipping_At1920x1080_And_1280x720()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.Responsive", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);

            wpf.Invoke(() =>
            {
                var main = new MainWindow(database) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                try
                {
                    main.Show();
                    foreach (var (w, h) in new[] { (1920d, 1080d), (1280d, 720d) })
                    {
                        main.Width = w;
                        main.Height = h;

                        // Check TopBar & Overview
                        var overviewBtn = Assert.IsType<Button>(main.FindName("OverviewNavButton"));
                        overviewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, overviewBtn));
                        main.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("AlertBellButton")), w);
                        AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("CommandPaletteButton")), w);
                        AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("ShortcutsHelpButton")), w);
                        AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("CloseWindowButton")), w);

                        // Transactions
                        var txBtn = Assert.IsType<Button>(main.FindName("TransactionsNavButton"));
                        txBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txBtn));
                        main.UpdateLayout();
                        var txView = Assert.IsType<TransactionsView>(Assert.IsType<ContentControl>(main.FindName("TransactionsPage")).Content);
                        txView.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(txView.FindName("ImportCsvButton")), w);
                        AssertWithinBounds(main, Assert.IsType<Button>(txView.FindName("NewTransactionButton")), w);
                        AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("CloseWindowButton")), w);

                        // Loans & Debts
                        var loansBtn = Assert.IsType<Button>(main.FindName("LoansNavButton"));
                        loansBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, loansBtn));
                        main.UpdateLayout();
                        var loansView = Assert.IsType<LoansAndDebtsView>(Assert.IsType<ContentControl>(main.FindName("LoansPage")).Content);
                        loansView.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(loansView.FindName("OpenCreateDrawerButton")), w);
                        AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("CloseWindowButton")), w);

                        // Savings Goals
                        var goalsBtn = Assert.IsType<Button>(main.FindName("SavingsGoalsNavButton"));
                        goalsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, goalsBtn));
                        main.UpdateLayout();
                        var goalsView = Assert.IsType<SavingsGoalsView>(Assert.IsType<ContentControl>(main.FindName("SavingsGoalsPage")).Content);
                        goalsView.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(goalsView.FindName("NewGoalButton")), w);
                        AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("CloseWindowButton")), w);

                        // Investments
                        var invBtn = Assert.IsType<Button>(main.FindName("InvestmentsNavButton"));
                        invBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, invBtn));
                        main.UpdateLayout();
                        var invView = Assert.IsType<InvestmentsView>(Assert.IsType<ContentControl>(main.FindName("InvestmentsPage")).Content);
                        invView.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(invView.FindName("NewHoldingButton")), w);
                        var stratTabBtn = Assert.IsType<Button>(invView.FindName("StrategyTabButton"));
                        stratTabBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, stratTabBtn));
                        invView.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(invView.FindName("RecalculateStrategyButton")), w);
                        var portTabBtn = Assert.IsType<Button>(invView.FindName("PortfolioTabButton"));
                        portTabBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, portTabBtn));
                        invView.UpdateLayout();

                        // Reports (Tab 1 & Tab 2)
                        var repBtn = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                        repBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, repBtn));
                        main.UpdateLayout();
                        var repView = Assert.IsType<ReportsView>(Assert.IsType<ContentControl>(main.FindName("ReportsPage")).Content);
                        repView.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(repView.FindName("ExportExecutiveReportButton")), w);
                        var projTabBtn = Assert.IsType<Button>(repView.FindName("ReportsProjectionTabButton"));
                        projTabBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, projTabBtn));
                        repView.UpdateLayout();
                        AssertWithinBounds(main, Assert.IsType<Button>(repView.FindName("SimulateButton")), w);
                    }

                    // Maximized state should obey WM_GETMINMAXINFO work-area bounds and never clip top-right controls
                    main.WindowState = WindowState.Maximized;
                    main.UpdateLayout();
                    var txNavMax = Assert.IsType<Button>(main.FindName("TransactionsNavButton"));
                    txNavMax.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txNavMax));
                    main.UpdateLayout();
                    var txViewMax = Assert.IsType<TransactionsView>(Assert.IsType<ContentControl>(main.FindName("TransactionsPage")).Content);
                    txViewMax.UpdateLayout();
                    Assert.True(main.ActualWidth <= SystemParameters.WorkArea.Width + 2d,
                        $"Maximized ActualWidth ({main.ActualWidth}) exceeded WorkArea.Width ({SystemParameters.WorkArea.Width}).");
                    AssertWithinBounds(main, Assert.IsType<Button>(main.FindName("CloseWindowButton")), main.ActualWidth);
                    AssertWithinBounds(main, Assert.IsType<Button>(txViewMax.FindName("NewTransactionButton")), main.ActualWidth);
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static void AssertWithinBounds(Window window, FrameworkElement element, double windowWidth)
    {
        Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0, $"{element.Name} rendered with zero size");
        var topLeft = element.TransformToAncestor(window).Transform(new Point(0, 0));
        Assert.True(topLeft.X + element.ActualWidth <= windowWidth + 2d,
            $"{element.Name} overflows right edge at width {windowWidth}: right={topLeft.X + element.ActualWidth}");
    }
}
