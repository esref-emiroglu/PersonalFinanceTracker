using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class RecurringPlanStoreTests
{
    [Fact]
    public void Schedule_SupportsDailyWeeklyMonthlyYearlyMonthEndAndLeapYears()
    {
        var input = new RecurringPlanInput("Test", "Gider", 1m, "Test", 1,
            new DateTime(2024, 1, 31), RecurrenceFrequency.Monthly, null, "");
        Assert.Equal(new DateTime(2024, 2, 29), RecurrenceSchedule.DateAt(input, 1));
        Assert.Equal(new DateTime(2024, 3, 31), RecurrenceSchedule.DateAt(input, 2));
        Assert.Equal(new DateTime(2024, 2, 29), RecurrenceSchedule.DateAt(new DateTime(2024, 2, 29), RecurrenceFrequency.Yearly, 0));
        Assert.Equal(new DateTime(2025, 2, 28), RecurrenceSchedule.DateAt(new DateTime(2024, 2, 29), RecurrenceFrequency.Yearly, 1));
        Assert.Equal(new DateTime(2028, 2, 29), RecurrenceSchedule.DateAt(new DateTime(2024, 2, 29), RecurrenceFrequency.Yearly, 4));
        Assert.Equal(new DateTime(2026, 11, 11), RecurrenceSchedule.DateAt(new DateTime(2026, 11, 10), RecurrenceFrequency.Daily, 1));
        Assert.Equal(new DateTime(2026, 11, 17), RecurrenceSchedule.DateAt(new DateTime(2026, 11, 10), RecurrenceFrequency.Weekly, 1));
        Assert.Equal(new DateTime(2027, 11, 10), RecurrenceSchedule.DateAt(new DateTime(2026, 11, 10), RecurrenceFrequency.Yearly, 1));
    }

    [Fact]
    public void MigrationChain_CreatesSchemaFourAndPreservesOldRecords()
    {
        using var fixture = new Fixture(migrate: false);
        fixture.SeedLegacy();
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);
        var versions = new List<int>();
        while (!fixture.Database.SupportsRecurringSchema()) versions.Add(migrator.MigrateForTest().VersionAfter);
        Assert.Equal(new[] { 1, 2, 3, 4 }, versions);
        using var connection = fixture.Database.OpenReadOnly();
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT COUNT(*),SUM(CASE WHEN AccountId IS NULL THEN 1 ELSE 0 END),SUM(CAST(Amount AS REAL)) FROM Transactions;";
        using var rows = read.ExecuteReader(); Assert.True(rows.Read()); Assert.Equal(1L, rows.GetInt64(0)); Assert.Equal(1L, rows.GetInt64(1)); Assert.Equal(1250.5, rows.GetDouble(2), 2);
        using var integrity = connection.CreateCommand(); integrity.CommandText = "PRAGMA integrity_check;"; Assert.Equal("ok", integrity.ExecuteScalar());
        using var fk = connection.CreateCommand(); fk.CommandText = "PRAGMA foreign_key_check;"; using var fkRows = fk.ExecuteReader(); Assert.False(fkRows.Read());
    }

    [Fact]
    public void PlanCrudPauseResumeAndCancelRetainHistoryWithoutCreatingTransactions()
    {
        using var fixture = new Fixture();
        var accountId = fixture.CreateAccount("Banka", 10000m);
        var store = new RecurringPlanStore(fixture.Database, 1);
        var input = fixture.Plan(accountId, "İnternet", 500m, DateTime.Today, RecurrenceFrequency.Monthly);
        var id = store.Create(input);
        Assert.Equal("İnternet", Assert.Single(store.LoadPlans()).Name);
        Assert.Empty(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions);
        store.Update(id, input with { Name = "İnternet güncel", Amount = 550m });
        Assert.Equal(550m, Assert.Single(store.LoadPlans()).Amount);
        store.SetActive(id, false);
        Assert.False(Assert.Single(store.LoadPlans()).IsActive);
        store.SetActive(id, true);
        Assert.True(Assert.Single(store.LoadPlans()).IsActive);
        store.CancelPlan(id);
        var cancelled = Assert.Single(store.LoadPlans());
        Assert.True(cancelled.IsCancelled); Assert.False(cancelled.IsActive);
        Assert.Empty(store.LoadOccurrences(DateTime.Today, DateTime.Today.AddMonths(1)));
        Assert.Empty(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions);
        Assert.Throws<InvalidOperationException>(() => store.SetActive(id, true));
    }

    [Fact]
    public void PaymentApprovalIsAtomicIdempotentAndAffectsBalanceButNotTransferTotals()
    {
        using var fixture = new Fixture();
        var accountId = fixture.CreateAccount("Banka", 1000m);
        var store = new RecurringPlanStore(fixture.Database, 1);
        var due = DateTime.Today;
        var planId = store.Create(fixture.Plan(accountId, "Elektrik", 200m, due, RecurrenceFrequency.Monthly));
        var id = store.MarkPaid(planId, due);
        Assert.True(id > 0);
        Assert.Throws<InvalidOperationException>(() => store.MarkPaid(planId, due));
        var transaction = Assert.Single(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions);
        Assert.Equal("Gider", transaction.Type); Assert.Equal(200m, transaction.Amount); Assert.Equal(accountId, transaction.AccountId);
        Assert.Equal(800m, Assert.Single(new FinancialAccountStore(fixture.Database, 1).Load()).Balance);
        Assert.Equal(RecurrenceOccurrenceStatus.Paid, Assert.Single(store.LoadOccurrences(due, due)).Status);
        var report = new FinancialReportService().Create([transaction], due, due);
        Assert.Equal(0m, report.Income); Assert.Equal(200m, report.Expense);
    }

    [Fact]
    public void DeferAndSkipKeepOccurrenceHistoryAndDoNotCreateFinancialRows()
    {
        using var fixture = new Fixture();
        var accountId = fixture.CreateAccount("Nakit", 1000m);
        var store = new RecurringPlanStore(fixture.Database, 1);
        var start = DateTime.Today;
        var planId = store.Create(fixture.Plan(accountId, "Haftalık market", 125m, start, RecurrenceFrequency.Daily));
        store.Defer(planId, start, start.AddDays(2));
        var deferred = Assert.Single(store.LoadOccurrences(start.AddDays(2), start.AddDays(2)), x => x.ScheduledDate.Date == start.Date);
        Assert.Equal(RecurrenceOccurrenceStatus.Pending, deferred.Status); Assert.Equal(start.AddDays(2), deferred.EffectiveDate);
        store.Skip(planId, start.AddDays(1));
        var skipped = Assert.Single(store.LoadOccurrences(start.AddDays(1), start.AddDays(1)));
        Assert.Equal(RecurrenceOccurrenceStatus.Skipped, skipped.Status);
        Assert.Empty(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions);
    }

    [Fact]
    public void FailedPaymentRollsBackOccurrenceAndAccountArchiveIsHandled()
    {
        using var fixture = new Fixture();
        var accountId = fixture.CreateAccount("Nakit", 100m);
        var store = new RecurringPlanStore(fixture.Database, 1);
        var due = DateTime.Today;
        var planId = store.Create(fixture.Plan(accountId, "Yüksek fatura", 200m, due, RecurrenceFrequency.Monthly));
        using (var connection = fixture.Database.OpenReadWrite())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER TestRejectPaidStatus BEFORE UPDATE OF Status ON RecurringOccurrences WHEN NEW.Status='Paid' BEGIN SELECT RAISE(ABORT,'forced rollback test'); END;";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => store.MarkPaid(planId, due));
        Assert.Empty(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions);
        Assert.Equal(RecurrenceOccurrenceStatus.Pending, Assert.Single(store.LoadOccurrences(due, due)).Status);
        new FinancialAccountStore(fixture.Database, 1).SetArchived(accountId, true);
        Assert.Throws<InvalidOperationException>(() => store.MarkPaid(planId, due));
        Assert.Equal(RecurrenceOccurrenceStatus.Pending, Assert.Single(store.LoadOccurrences(due, due)).Status);
        Assert.Throws<InvalidOperationException>(() => new FinancialAccountStore(fixture.Database, 1).Delete(accountId));
    }

    [Fact]
    public void PlansAndPaymentsAreIsolatedPerWorkspace()
    {
        using var fixture = new Fixture();
        var businessId = new WorkspaceStore(fixture.Database).Create("Deneme işletmesi", WorkspaceType.Business);
        var personalAccount = fixture.CreateAccount("Kişisel", 5000m);
        var businessAccount = fixture.CreateAccount("İşletme", 5000m, businessId);
        var personalStore = new RecurringPlanStore(fixture.Database, 1);
        var businessStore = new RecurringPlanStore(fixture.Database, businessId);
        var due = DateTime.Today;
        var personalPlan = personalStore.Create(fixture.Plan(personalAccount, "Kişisel ödeme", 100m, due, RecurrenceFrequency.Monthly));
        var businessPlan = businessStore.Create(fixture.Plan(businessAccount, "İşletme ödeme", 300m, due, RecurrenceFrequency.Monthly));
        Assert.Single(personalStore.LoadPlans()); Assert.Single(businessStore.LoadPlans());
        businessStore.MarkPaid(businessPlan, due);
        Assert.Empty(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions);
        Assert.Single(new ReadOnlyFinanceStore(fixture.Database, businessId).Load().Transactions);
        Assert.Throws<InvalidOperationException>(() => personalStore.MarkPaid(businessPlan, due));
        Assert.True(personalPlan > 0);
    }

    [Fact]
    public void AdvancedAnalysisSeparatesPlannedAndActualAmountsAndNeverCombinesCurrencies()
    {
        var start = new DateTime(2026, 11, 1);
        var end = new DateTime(2026, 11, 30);
        var transactions = new List<FinanceTransaction>
        {
            new(1, "Gelir", "Maaş", 5000m, "Maaş", new DateTime(2026, 11, 2)),
            new(2, "Gider", "Fatura", 250m, "Fatura", new DateTime(2026, 11, 3)),
            new(3, "Gider", "Market", 100m, "Market", new DateTime(2026, 10, 5))
        };
        var accounts = new List<FinancialAccount>
        {
            new(1, 1, "Banka", FinancialAccountType.Bank, "Test", "TRY", 1000m, 0m, 0m, start, start, false),
            new(2, 1, "Kart", FinancialAccountType.CreditCard, "Test", "USD", 0m, 500m, 50m, start, start, false)
        };
        var plans = new List<RecurringPlan>
        {
            new(1, 1, "Maaş planı", "Gelir", 5000m, "Maaş", 1, new DateTime(2026, 11, 1), RecurrenceFrequency.Monthly, null, "", true, false),
            new(2, 1, "Planlı elektrik", "Gider", 300m, "Fatura", 1, new DateTime(2026, 11, 10), RecurrenceFrequency.Monthly, null, "", true, false)
        };
        var analysis = new AdvancedFinancialAnalysisService().Create(start, end, transactions, accounts, plans, []);
        Assert.Equal(0m, analysis.PreviousIncome);
        Assert.Equal(100m, analysis.PreviousExpense);
        Assert.Equal(250m, analysis.ActualForPeriod);
        Assert.Equal(300m, analysis.PlannedForPeriod);
        Assert.Equal(5000m, analysis.PlannedMonthlyIncome);
        Assert.Equal(300m, analysis.PlannedMonthlyExpense);
        Assert.Equal(1000m, analysis.CashAndBankAssets["TRY"]);
        Assert.Equal(50m, analysis.CreditCardDebt["USD"]);
        Assert.Equal(1000m, analysis.NetPosition["TRY"]);
        Assert.Equal(-50m, analysis.NetPosition["USD"]);
        Assert.Equal(0m, analysis.CashAndBankAssets["USD"]);
    }

    [Fact]
    public void AdvancedFinancialAnalysis_IncludesInvestmentsInTotalNetWorthPerCurrency()
    {
        var start = new DateTime(2026, 11, 1);
        var end = new DateTime(2026, 11, 30);
        var accounts = new List<FinancialAccount>
        {
            new(1, 1, "Banka", FinancialAccountType.Bank, "Test", "TRY", 10000m, 0m, 0m, start, start, false),
            new(2, 1, "Kart", FinancialAccountType.CreditCard, "Test", "USD", 0m, 2000m, 200m, start, start, false)
        };
        var investments = new List<InvestmentHolding>
        {
            new(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 10m, 250m, 300m, "TRY", start, "", start),
            new(2, 1, "AAPL", "Apple", InvestmentAssetType.Stock, 5m, 180m, 200m, "USD", start, "", start),
            new(3, 1, "SAP", "SAP", InvestmentAssetType.Stock, 2m, 100m, 150m, "EUR", start, "", start)
        };

        var analysis = new AdvancedFinancialAnalysisService().Create(start, end, [], accounts, [], [], investments);

        Assert.Equal(10000m, analysis.NetPosition["TRY"]);
        Assert.Equal(-200m, analysis.NetPosition["USD"]);
        Assert.False(analysis.NetPosition.ContainsKey("EUR"));

        Assert.Equal(3000m, analysis.InvestmentAssets["TRY"]);
        Assert.Equal(1000m, analysis.InvestmentAssets["USD"]);
        Assert.Equal(300m, analysis.InvestmentAssets["EUR"]);

        Assert.Equal(13000m, analysis.TotalNetWorth["TRY"]);
        Assert.Equal(800m, analysis.TotalNetWorth["USD"]);
        Assert.Equal(300m, analysis.TotalNetWorth["EUR"]);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.RecurringTests", Guid.NewGuid().ToString("N"));
        internal string PathName => Path.Combine(_root, "recurring.db");
        internal FinanceDatabase Database { get; }
        internal Fixture(bool migrate = true)
        {
            Directory.CreateDirectory(_root);
            Database = FinanceDatabase.ForTest(PathName, _root);
            using var connection = Database.CreateTestDatabase();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Transactions(Id INTEGER PRIMARY KEY AUTOINCREMENT,Type TEXT NOT NULL CHECK(Type IN ('Gelir','Gider')),Description TEXT NOT NULL,Amount TEXT NOT NULL,Category TEXT NOT NULL,TransactionDate TEXT NOT NULL); CREATE TABLE MonthlyBudgets(Id INTEGER PRIMARY KEY AUTOINCREMENT,Category TEXT NOT NULL,Year INTEGER NOT NULL,Month INTEGER NOT NULL CHECK(Month BETWEEN 1 AND 12),LimitAmount TEXT NOT NULL,UNIQUE(Category,Year,Month)); CREATE TABLE SavingsGoals(Id INTEGER PRIMARY KEY AUTOINCREMENT,Name TEXT NOT NULL,TargetAmount TEXT NOT NULL,SavedAmount TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);";
            command.ExecuteNonQuery();
            if (migrate)
            {
                var migrator = new WorkspaceSchemaMigrator(Database);
                while (!Database.SupportsRecurringSchema()) migrator.MigrateForTest();
            }
        }
        internal void SeedLegacy()
        {
            using var connection = Database.OpenReadWrite();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO Transactions(Type,Description,Amount,Category,TransactionDate) VALUES('Gelir','Eski kayıt','1250.50','Maaş','2026-01-01');";
            command.ExecuteNonQuery();
        }
        internal int CreateAccount(string name, decimal opening, int workspace = 1) => new FinancialAccountStore(Database, workspace)
            .Create(new FinancialAccountInput(name, FinancialAccountType.Bank, "Test Bank", "TRY", opening, 0m, 0m));
        internal RecurringPlanInput Plan(int account, string name, decimal amount, DateTime start, RecurrenceFrequency frequency) =>
            new(name, "Gider", amount, "Test", account, start.Date, frequency, null, name);
        public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }
    }
}
