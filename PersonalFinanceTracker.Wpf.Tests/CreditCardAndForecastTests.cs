using System.IO;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class CreditCardAndForecastTests
{
    [Fact]
    public void InstallmentPlanStore_SplitsInstallmentsWithExactPennyRounding_ReservesFullLimit_AndPayStatementAvoidsDoubleCounting()
    {
        var pennySplit = InstallmentPlanStore.SplitInstallments(100.00m, 3);
        Assert.Equal([33.33m, 33.33m, 33.34m], pennySplit);
        Assert.Equal(100.00m, pennySplit.Sum());

        var root = CreateTempRoot("InstallmentsSplit");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var database = FinanceDatabase.ForTest(path, root);
            var accountStore = new FinancialAccountStore(database, 1);

            var bankId = accountStore.Create(new FinancialAccountInput(
                "Vadesiz Maaş Bankası", FinancialAccountType.Bank, "Garanti", "TRY", 30_000m, 0m, 0m));
            var cardId = accountStore.Create(new FinancialAccountInput(
                "Bonus Platinum", FinancialAccountType.CreditCard, "Garanti", "TRY", 0m, 50_000m, 0m, StatementDay: 15, DueDay: 25));

            var expenseCountBefore = new ReadOnlyFinanceStore(database, 1).Load().Transactions.Count(t => t.Type == "Gider");

            var cardService = new CreditCardStatementService(database, 1);
            var planId = cardService.CreateInstallmentPurchase(new InstallmentPlanInput(
                cardId, "Laptop 6 Taksit", "Teknoloji", 12_000m, 6, DateTime.Today));

            Assert.True(planId > 0);

            // 1. Lump sum MUST NOT appear in Transactions (cashflow distributes over 6 months, limit reserves full 12.000)
            var expenseCountAfter = new ReadOnlyFinanceStore(database, 1).Load().Transactions.Count(t => t.Type == "Gider");
            Assert.Equal(expenseCountBefore, expenseCountAfter);

            var cardAfterBuy = accountStore.Load().Single(a => a.Id == cardId);
            Assert.Equal(12_000m, cardAfterBuy.Debt);
            Assert.Equal(38_000m, cardAfterBuy.AvailableCredit);
            Assert.Equal(15, cardAfterBuy.StatementDay);
            Assert.Equal(25, cardAfterBuy.DueDay);

            var schedule = new InstallmentPlanStore(database, 1).LoadSchedule(cardId);
            Assert.Equal(6, schedule.Count);
            Assert.All(schedule, item => Assert.Equal(2_000m, item.Amount));

            // 2. Pay first 2.000 TL installment statement from bank account -> zero double-counting in Transactions
            cardService.PayStatement(cardId, bankId, 2_000m, DateTime.Today);

            var expenseCountAfterPay = new ReadOnlyFinanceStore(database, 1).Load().Transactions.Count(t => t.Type == "Gider");
            Assert.Equal(expenseCountBefore, expenseCountAfterPay);

            var accountsAfterPay = accountStore.Load();
            Assert.Equal(28_000m, accountsAfterPay.Single(a => a.Id == bankId).Balance);
            var cardAfterPay = accountsAfterPay.Single(a => a.Id == cardId);
            Assert.Equal(10_000m, cardAfterPay.Debt);
            Assert.Equal(40_000m, cardAfterPay.AvailableCredit);

            var fullSchedule = new InstallmentPlanStore(database, 1).LoadSchedule(cardId, includePaid: true);
            Assert.Equal(1, fullSchedule.Count(i => i.Status == InstallmentStatus.Paid));
            Assert.Equal(5, fullSchedule.Count(i => i.Status == InstallmentStatus.Scheduled));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void CreditCardStatementService_ComputesBillingCycles_ClosedCurrentFutureStatementBreakdown_AndFeedsPaymentCalendar()
    {
        var cycle = CreditCardStatementService.ComputeBillingCycle(new DateTime(2026, 12, 20), statementDay: 15, dueDay: 25);
        Assert.Equal(new DateTime(2026, 11, 15), cycle.PreviousStatementDate);
        Assert.Equal(new DateTime(2026, 12, 15), cycle.LastStatementDate);
        Assert.Equal(new DateTime(2026, 12, 25), cycle.ClosedDueDate);
        Assert.Equal(new DateTime(2027, 1, 15), cycle.NextStatementDate);

        var root = CreateTempRoot("CardCycleCalendar");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var database = FinanceDatabase.ForTest(path, root);
            var container = FinanceServiceContainer.CreateForDatabase(database);
            var accountStore = container.CreateAccountStore();

            var refDate = DateTime.Today;
            var statementDay = Math.Clamp(refDate.Day < 25 ? refDate.Day + 1 : 28, 2, 28);
            var dueDay = Math.Clamp(statementDay >= 20 ? statementDay - 15 : statementDay + 10, 1, 28);
            var cardId = accountStore.Create(new FinancialAccountInput(
                "World Kart", FinancialAccountType.CreditCard, "Yapı Kredi", "TRY", 0m, 40_000m, 0m, StatementDay: statementDay, DueDay: dueDay));

            var cardService = container.CreateCreditCardStatementService();
            // Purchase before statementDay in current month so installment #1 falls in CurrentPeriod and #2,#3 in Future
            cardService.CreateInstallmentPurchase(new InstallmentPlanInput(cardId, "Beyaz Eşya", "Ev", 9_000m, 3, refDate));

            var summaries = cardService.BuildAllCardSummaries(refDate);
            var world = summaries.Single(s => s.AccountId == cardId);
            Assert.Equal(9_000m, world.TotalDebt);
            Assert.Equal(3_000m, world.ClosedStatementDebt + world.CurrentPeriodDebt);
            Assert.Equal(6_000m, world.FutureInstallmentDebt);
            Assert.Equal(31_000m, world.AvailableCredit);

            var calendarVm = container.GetRequiredService<PaymentCalendarViewModel>();
            calendarVm.SelectFilter("month");
            Assert.NotEmpty(calendarVm.UpcomingInstallments);
            Assert.Equal(9_000m, calendarVm.UpcomingInstallmentTotal);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void FinancialInsightsService_ComputesSavingsRate_EmergencyRunway_DebtRatio_AndWeightedHealthScore()
    {
        var today = new DateTime(2026, 12, 9);
        var transactions = new List<FinanceTransaction>
        {
            new(1, "Gelir", "Maaş", 60_000m, "Maaş", new DateTime(2026, 12, 1)),
            new(2, "Gider", "Kira ve Gıda", 30_000m, "Faturalar", new DateTime(2026, 12, 3))
        };
        var accounts = new List<FinancialAccount>
        {
            new(1, 1, "Banka", FinancialAccountType.Bank, "İş", "TRY", 180_000m, 0m, 0m, today, today, false),
            new(2, 1, "Kart", FinancialAccountType.CreditCard, "İş", "TRY", 0m, 100_000m, 20_000m, today, today, false)
        };
        var investments = new List<InvestmentHolding>
        {
            new(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 400m, 250m, 300m, "TRY", today, "", today) // 120_000 TRY
        };

        var breakdown = new FinancialInsightsService().Evaluate(
            today, transactions, accounts, [], investments, [], []);

        // Avg income=60k, avg expense=30k => savings rate = 50% (max 30/30 pts)
        // Liquid=180k / 30k = 6.0 months runway (max 30/30 pts)
        // Total assets=180k + 120k = 300k; debt=20k => debt/asset = 6.7%
        // Investment ratio=120k / 300k = 40% (max 15/15 pts)
        Assert.Equal("TRY", breakdown.BaseCurrency);
        Assert.Equal(50.0m, breakdown.SavingsRatePercent);
        Assert.Equal(6.0m, breakdown.EmergencyRunwayMonths);
        Assert.Equal(280_000m, breakdown.NetWorth);
        Assert.Equal(30, breakdown.SavingsScore);
        Assert.Equal(30, breakdown.RunwayScore);
        Assert.Equal(15, breakdown.InvestmentScore);
        Assert.InRange(breakdown.OverallScore, 95, 100);
        Assert.Equal("Mükemmel", breakdown.GradeLabel);
    }

    [Fact]
    public void FinancialForecastService_ProjectsNominalAndRealNetWorth_IncludesInstallments_AndRunsWhatIfSimulator()
    {
        var today = new DateTime(2026, 12, 9);
        var transactions = new List<FinanceTransaction>
        {
            new(1, "Gelir", "Maaş", 40_000m, "Maaş", new DateTime(2026, 12, 1)),
            new(2, "Gider", "Yaşam", 25_000m, "Diğer", new DateTime(2026, 12, 2))
        };
        var accounts = new List<FinancialAccount>
        {
            new(1, 1, "Nakit", FinancialAccountType.Cash, null, "TRY", 100_000m, 0m, 0m, today, today, false)
        };
        var investments = new List<InvestmentHolding>
        {
            new(1, 1, "AFT", "Fon", InvestmentAssetType.Fund, 1_000m, 150m, 200m, "TRY", today, "", today) // 200_000
        };
        var installmentDate = new DateTime(2027, 1, 20);
        var installments = new List<InstallmentScheduleItem>
        {
            new(1, 1, 1, 2, "Kart", "Taksit", "Alışveriş", 1, 3, 5_000m, new DateTime(2027, 1, 10), installmentDate, "TRY", InstallmentStatus.Scheduled, null, null)
        };

        var service = new FinancialForecastService();
        var baseline = service.Simulate(
            today, transactions, accounts, [], investments, [], installments,
            new ForecastParameters(HorizonMonths: 36, ExpectedAnnualReturnPercent: 20m, AnnualInflationPercent: 24m, ExtraMonthlySavings: 0m, TargetNetWorth: 1_200_000m));

        Assert.Equal(36, baseline.Points.Count);
        Assert.Equal(300_000m, baseline.StartingNetWorth);
        Assert.Equal(5_000m, baseline.Points[0].ScheduledInstallments); // Jan 2027 installment hits month 1!
        Assert.True(baseline.EndingRealNetWorth < baseline.EndingNominalNetWorth);
        Assert.Equal(5_000m, baseline.TotalInstallmentsInHorizon);

        var boosted = service.Simulate(
            today, transactions, accounts, [], investments, [], installments,
            new ForecastParameters(HorizonMonths: 36, ExpectedAnnualReturnPercent: 28m, AnnualInflationPercent: 24m, ExtraMonthlySavings: 15_000m, TargetNetWorth: 1_200_000m));

        Assert.True(boosted.EndingNominalNetWorth > baseline.EndingNominalNetWorth);
        Assert.NotNull(boosted.MonthsToTargetNetWorth);
        if (baseline.MonthsToTargetNetWorth.HasValue)
            Assert.True(boosted.MonthsToTargetNetWorth <= baseline.MonthsToTargetNetWorth);
    }

    [Fact]
    public void ExecutiveReportHtmlExporter_V2_IncludesHealthScore_PortfolioRealizedUnrealizedDividends_AndCardInstallmentLoad()
    {
        var today = new DateTime(2026, 12, 9);
        var report = new FinancialReportResult(new DateTime(2026, 12, 1), today, 50_000m, 20_000m, 30_000m, 5, 10_000m, [], []);
        var analysis = new AdvancedFinancialAnalysis(
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 45_000m, 18_000m, 27_000m,
            new Dictionary<string, decimal> { ["TRY"] = 100_000m }, new Dictionary<string, decimal> { ["TRY"] = 12_000m },
            new Dictionary<string, decimal> { ["TRY"] = 88_000m }, 50_000m, 20_000m, 20_000m, 20_000m, 4_000m,
            [], new Dictionary<string, decimal> { ["TRY"] = 200_000m }, new Dictionary<string, decimal> { ["TRY"] = 288_000m },
            new ConsolidatedNetWorthSummary("TRY", 288_000m, 1, [], null));
        var forecast = new FinancialForecastReport([], [], 20_000m, 5m, 60m);
        var portfolioVal = new PortfolioBaseValuation("TRY", 200_000m, 160_000m, 40_000m, 12_500m, 4_800m, 57_300m, 25m, 35.81m, 2, 1, [], null);
        var health = new FinancialHealthScoreBreakdown(84, "Güçlü", "TRY", 40m, 30, 5.0m, 25, 4m, 24, 66.7m, 15, 288_000m, 100_000m, 200_000m, 12_000m, 50_000m, 20_000m, 8_000m, []);
        var cycle = CreditCardStatementService.ComputeBillingCycle(today, 15, 25);
        var cardStatements = new List<CreditCardStatementSummary>
        {
            new(1, "Miles Card <script>", "TRY", 15, 25, cycle, 50_000m, 12_000m, 4_000m, 2_000m, 6_000m, 38_000m, 24m, [])
        };

        var html = ExecutiveReportHtmlExporter.BuildHtml(new ExecutiveReportData(
            "Test Alanı", report, analysis, forecast, [], [], today, portfolioVal, health, cardStatements));

        Assert.Contains("Finansal Sağlık Skoru (v1.2)", html, StringComparison.Ordinal);
        Assert.Contains("84 / 100", html, StringComparison.Ordinal);
        Assert.Contains("Portföy v2 Performans Özeti", html, StringComparison.Ordinal);
        Assert.Contains("Gerçekleşen Kâr / Zarar", html, StringComparison.Ordinal);
        Assert.Contains("Toplam Temettü / Kupon", html, StringComparison.Ordinal);
        Assert.Contains("Kredi Kartı Ekstre &amp; Gelecek Taksit Yükü", html, StringComparison.Ordinal);
        Assert.Contains("Miles Card &lt;script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FinanceServiceContainer_ResolvesV12Services_AndWiresAccountsReportsDashboardViewModels()
    {
        var root = CreateTempRoot("V12DiVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));

            Assert.NotNull(container.GetRequiredService<InstallmentPlanStore>());
            Assert.NotNull(container.GetRequiredService<CreditCardStatementService>());
            Assert.NotNull(container.GetRequiredService<FinancialInsightsService>());
            Assert.NotNull(container.GetRequiredService<FinancialForecastService>());

            var accountsVm = container.GetRequiredService<AccountsViewModel>();
            var bankId = accountsVm.CreateAccount(new FinancialAccountInput("Banka", FinancialAccountType.Bank, "Garanti", "TRY", 40_000m, 0m, 0m));
            var cardId = accountsVm.CreateAccount(new FinancialAccountInput("Kart", FinancialAccountType.CreditCard, "Garanti", "TRY", 0m, 60_000m, 0m, StatementDay: 12, DueDay: 22));
            accountsVm.CreateInstallmentPurchase(new InstallmentPlanInput(cardId, "Koltuk", "Ev", 6_000m, 6, DateTime.Today));

            Assert.NotNull(accountsVm.SelectedCardStatement);
            Assert.Equal(6_000m, accountsVm.SelectedCardStatement!.TotalDebt);
            accountsVm.PayStatement(cardId, bankId, 1_000m, DateTime.Today);
            Assert.Equal(5_000m, accountsVm.SelectedCardStatement!.TotalDebt);

            var reportsVm = container.GetRequiredService<ReportsViewModel>();
            reportsVm.ForecastHorizonMonths = 12;
            reportsVm.ExtraMonthlySavings = 5_000m;
            reportsVm.TargetNetWorth = 500_000m;
            reportsVm.Refresh();

            Assert.NotNull(reportsVm.HealthScore);
            Assert.NotNull(reportsVm.WhatIfResult);
            Assert.Equal(12, reportsVm.WhatIfResult!.Points.Count);
            Assert.NotEmpty(reportsVm.CardStatements);

            var dashVm = container.GetRequiredService<DashboardViewModel>();
            dashVm.Refresh();
            Assert.NotNull(dashVm.HealthScore);
            Assert.InRange(dashVm.HealthScore!.OverallScore, 0, 100);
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
