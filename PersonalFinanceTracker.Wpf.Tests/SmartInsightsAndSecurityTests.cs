using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class SmartInsightsAndSecurityTests
{
    [Fact]
    public void SmartInsightsEngine_DetectsSpendingAnomaliesAndSingleLargeOutliers()
    {
        var engine = new SmartInsightsEngine();
        var today = new DateTime(2026, 12, 10);
        var txs = new List<FinanceTransaction>();

        // 4 historical months of steady Dining (~2,000 TRY/mo) and Market (~5,000 TRY/mo)
        for (var m = 4; m >= 1; m--)
        {
            var dt = new DateTime(2026, 12, 1).AddMonths(-m).AddDays(4);
            txs.Add(new FinanceTransaction(0, "Gider", "Kahve ve Yemek", 2_000m, "Dışarıda Yemek", dt));
            txs.Add(new FinanceTransaction(0, "Gider", "Haftalık Market", 5_000m, "Market", dt.AddDays(2)));
        }

        // Current month: Dining spikes +150% (5,000 vs 2,000 mean) AND has a single large electronics outlier
        txs.Add(new FinanceTransaction(0, "Gider", "Özel Akşam Yemeği", 5_000m, "Dışarıda Yemek", today.AddDays(-2)));
        txs.Add(new FinanceTransaction(0, "Gider", "Market Alışverişi", 5_100m, "Market", today.AddDays(-1)));
        txs.Add(new FinanceTransaction(0, "Gider", "Yeni Monitör", 14_500m, "Teknoloji", today));

        var report = engine.Analyze(today, txs, [], [], [], "TRY");

        var categoryAnomaly = Assert.Single(report.Anomalies, a => !a.IsSingleLargeExpense && a.Category == "Dışarıda Yemek");
        Assert.Equal(2_000m, categoryAnomaly.HistoricalMean);
        Assert.Equal(5_000m, categoryAnomaly.CurrentMonthAmount);
        Assert.Equal(150.0m, categoryAnomaly.ExcessPercent);

        var outlierAnomaly = Assert.Single(report.Anomalies, a => a.IsSingleLargeExpense && a.TransactionDescription == "Yeni Monitör");
        Assert.Equal(14_500m, outlierAnomaly.CurrentMonthAmount);

        Assert.Equal("Dışarıda Yemek", report.FastestGrowingExpenseCategory);
        Assert.NotEmpty(report.Cards);
    }

    [Fact]
    public void SmartInsightsEngine_DiscoversHiddenSubscriptions_AndConvertsToRecurringPlan()
    {
        var root = CreateTempRoot("SmartSubs");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(path, root);
            var engine = new SmartInsightsEngine();
            var today = new DateTime(2026, 12, 10);

            var existingAccounts = new FinancialAccountStore(db, 1).Load(includeArchived: false);
            var accountId = existingAccounts.Count > 0
                ? existingAccounts[0].Id
                : new FinancialAccountStore(db, 1).Create(new FinancialAccountInput(
                    "Vadesiz Hesap", FinancialAccountType.Bank, "Garanti BBVA", "TRY", 10_000m, 0m, 0m));

            var txStore = new TransactionWriteStore(db, 1);
            txStore.AddBatch(
            [
                new(0, "Gider", "Bulut Depolama Pro #101", 199.90m, "Abonelik", today.AddDays(-62), accountId),
                new(0, "Gider", "Bulut Depolama Pro #102", 199.90m, "Abonelik", today.AddDays(-32), accountId),
                new(0, "Gider", "Bulut Depolama Pro #103", 199.90m, "Abonelik", today.AddDays(-2), accountId)
            ]);

            var allTx = new ReadOnlyFinanceStore(db, 1).Load().Transactions;
            var plansBefore = new RecurringPlanStore(db, 1).LoadPlans();
            var beforeReport = engine.Analyze(today, allTx, plansBefore, [], [], "TRY");

            var discovered = Assert.Single(beforeReport.DiscoveredSubscriptions,
                s => s.Description.Contains("Bulut Depolama Pro", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(3, discovered.OccurrenceCount);
            Assert.InRange(discovered.AverageIntervalDays, 29, 31);
            Assert.Equal(199.90m, discovered.AverageAmount);

            var createdPlanId = engine.ConvertSubscriptionToRecurringPlan(db, 1, discovered);
            Assert.True(createdPlanId > 0);

            var plansAfter = new RecurringPlanStore(db, 1).LoadPlans();
            var afterReport = engine.Analyze(today, allTx, plansAfter, [], [], "TRY");
            Assert.DoesNotContain(afterReport.DiscoveredSubscriptions,
                s => s.NormalizedKey == discovered.NormalizedKey);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void AppSecurityService_HashesWithPbkdf2_ThrottlesWrongAttempts_AndMasksPrivacyMode()
    {
        var root = CreateTempRoot("AppSec");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(path, root);

            int versionBefore;
            using (var conn = db.OpenReadOnly())
            {
                using var verCmd = conn.CreateCommand();
                verCmd.CommandText = "PRAGMA user_version;";
                versionBefore = Convert.ToInt32(verCmd.ExecuteScalar());
            }

            var security = new AppSecurityService(db);
            Assert.False(security.LoadStatus().IsLockEnabled);

            const string secret = "GucluPin#2026";
            security.EnableOrChangeLock(secret, idleTimeoutMinutes: 15);
            Assert.True(security.LoadStatus().IsLockEnabled);

            // Raw DB verification: secret is NEVER stored in plaintext, PRAGMA user_version untouched
            using (var conn = db.OpenReadOnly())
            {
                using var verCmd = conn.CreateCommand();
                verCmd.CommandText = "PRAGMA user_version;";
                Assert.Equal(versionBefore, Convert.ToInt32(verCmd.ExecuteScalar()));

                using var rowCmd = conn.CreateCommand();
                rowCmd.CommandText = "SELECT PasswordHash, PasswordSalt, Iterations, IsLockEnabled FROM AppSecurity WHERE Id = 1;";
                using var reader = rowCmd.ExecuteReader();
                Assert.True(reader.Read());
                var hash = reader.GetString(0);
                var salt = reader.GetString(1);
                Assert.DoesNotContain(secret, hash, StringComparison.Ordinal);
                Assert.DoesNotContain(secret, salt, StringComparison.Ordinal);
                Assert.Equal(AppSecurityService.DefaultPbkdf2Iterations, reader.GetInt32(2));
                Assert.Equal(1, reader.GetInt32(3));
            }

            var t0 = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
            Assert.True(security.VerifySecret(secret, t0).Succeeded);

            // 3 consecutive failures trigger 5s throttling lockout
            Assert.False(security.VerifySecret("wrong1", t0.AddSeconds(1)).Succeeded);
            Assert.False(security.VerifySecret("wrong2", t0.AddSeconds(2)).Succeeded);
            var thirdFail = security.VerifySecret("wrong3", t0.AddSeconds(3));
            Assert.False(thirdFail.Succeeded);
            Assert.True(thirdFail.IsLockedOut);
            Assert.Equal(5, thirdFail.RemainingLockout.TotalSeconds);

            // Even the correct secret is blocked during active lockout
            var blockedRight = security.VerifySecret(secret, t0.AddSeconds(5));
            Assert.False(blockedRight.Succeeded);
            Assert.True(blockedRight.IsLockedOut);

            // After lockout window expires, valid unlock succeeds & resets counter
            var unlocked = security.VerifySecret(secret, t0.AddSeconds(9));
            Assert.True(unlocked.Succeeded);
            Assert.Equal(0, security.LoadStatus().FailedAttempts);

            // Disable lock requires valid current secret
            Assert.Throws<InvalidOperationException>(() => security.DisableLock("wrong"));
            security.DisableLock(secret);
            Assert.False(security.LoadStatus().IsLockEnabled);

            // Global Privacy Mode masking
            Assert.False(security.IsPrivacyModeEnabled);
            Assert.True(security.TogglePrivacyMode());
            Assert.Equal("₺ ••••", security.FormatMoney(12_345.67m, "TRY"));
            Assert.Equal("$ ••••", security.FormatMoney(500m, "USD"));
            Assert.False(security.TogglePrivacyMode());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void DemoWorkspaceSeeder_IsolatesFromPersonalWorkspace_AndRemovesCleanly()
    {
        var root = CreateTempRoot("DemoSeeder");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(path, root);
            var seeder = new DemoWorkspaceSeeder(db);

            // Sentinel records in Personal Workspace (Id = 1)
            new FinancialAccountStore(db, 1).Create(new FinancialAccountInput(
                "Kişisel Sentinel Hesabı", FinancialAccountType.Bank, "İş Bankası", "TRY", 15_000m, 0m, 0m));
            new TransactionWriteStore(db, 1).Add(new FinanceTransaction(
                0, "Gelir", "Kişisel Sentinel Gelir", 10_000m, "Maaş", DateTime.Today));

            var demoId = seeder.SeedOrResetDemoWorkspace();
            Assert.True(demoId > WorkspaceSchemaMigrator.DefaultWorkspaceId);
            Assert.True(seeder.HasDemoWorkspace());

            // Demo workspace has rich accounts, transactions, installments, investments & triggers SmartInsights
            var demoContainer = FinanceServiceContainer.CreateForDatabase(
                db,
                new WorkspaceContext());
            demoContainer.WorkspaceContext.Load(demoContainer.WorkspaceStore.LoadCatalog());
            demoContainer.WorkspaceContext.Select(demoContainer.WorkspaceStore.LoadCatalog().Workspaces.Single(w => w.Id == demoId));

            var dashVm = demoContainer.GetRequiredService<DashboardViewModel>();
            dashVm.Refresh();
            Assert.False(dashVm.IsWorkspaceEmpty);
            Assert.True(dashVm.Transactions.Count >= 30);
            Assert.NotNull(dashVm.InvestmentSummary);
            Assert.NotNull(dashVm.SmartInsights);
            Assert.NotEmpty(dashVm.SmartInsights!.DiscoveredSubscriptions);

            // Remove demo workspace completely
            Assert.True(seeder.RemoveDemoWorkspace());
            Assert.False(seeder.HasDemoWorkspace());

            // Personal workspace (Id = 1) must be 100% untouched
            var personalTxs = new ReadOnlyFinanceStore(db, 1).Load().Transactions;
            var personalAccounts = new FinancialAccountStore(db, 1).Load(includeArchived: true);
            Assert.Contains(personalTxs, t => t.Description == "Kişisel Sentinel Gelir");
            Assert.Contains(personalAccounts, a => a.Name == "Kişisel Sentinel Hesabı");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void EmptyWorkspace_TriggersIsWorkspaceEmpty_AndHeadlessContainerResolvesSecurityAndSettingsVm()
    {
        var root = CreateTempRoot("EmptyOnboarding");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(path, root);
            var container = FinanceServiceContainer.CreateForDatabase(db);
            var emptyId = container.WorkspaceStore.Create("Boş Test Alanı", WorkspaceType.Personal);
            container.WorkspaceContext.Load(container.WorkspaceStore.LoadCatalog());
            container.WorkspaceContext.Select(container.WorkspaceStore.LoadCatalog().Workspaces.Single(w => w.Id == emptyId));

            Assert.NotNull(container.SmartInsightsEngine);
            Assert.NotNull(container.AppSecurityService);
            Assert.NotNull(container.CreateDemoWorkspaceSeeder());

            var dashVm = container.GetRequiredService<DashboardViewModel>();
            dashVm.Refresh();
            Assert.True(dashVm.IsWorkspaceEmpty);

            var reportsVm = container.GetRequiredService<ReportsViewModel>();
            reportsVm.Refresh();
            Assert.NotNull(reportsVm.SmartInsights);

            var settingsVm = container.GetRequiredService<SettingsViewModel>();
            settingsVm.EnableOrChangeAppLock("1234", 5);
            Assert.True(settingsVm.IsAppLockEnabled);
            Assert.Equal(5, settingsVm.LockIdleTimeoutMinutes);

            settingsVm.CreateOrResetDemoWorkspace();
            Assert.True(settingsVm.HasDemoWorkspace);

            settingsVm.RemoveDemoWorkspace();
            Assert.False(settingsVm.HasDemoWorkspace);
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
