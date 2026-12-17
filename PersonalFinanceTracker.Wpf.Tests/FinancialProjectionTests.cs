using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class FinancialProjectionTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void NetWorthSnapshotStore_OnSchemaFourDbWithoutTable_IsReadOnly_AndUpsertsChronologically()
    {
        var root = CreateTempRoot("SnapReadOnly");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var hashBefore = HashFile(path);

            var database = FinanceDatabase.ForTest(path, root);
            var store = new NetWorthSnapshotStore(database, 1);
            Assert.Empty(store.LoadHistory());
            Assert.Equal(hashBefore, HashFile(path));

            store.UpsertSnapshot(new NetWorthSnapshot(1, new DateTime(2026, 11, 1), 40_000m, 80_000m, 5_000m, 115_000m, DateTime.UtcNow));
            store.UpsertSnapshot(new NetWorthSnapshot(1, new DateTime(2026, 12, 1), 45_000m, 90_000m, 4_000m, 131_000m, DateTime.UtcNow));
            store.UpsertSnapshot(new NetWorthSnapshot(1, new DateTime(2026, 12, 1), 46_000m, 92_000m, 3_500m, 134_500m, DateTime.UtcNow));

            var history = store.LoadHistory();
            Assert.Equal(2, history.Count);
            Assert.Equal(new DateTime(2026, 11, 1), history[0].SnapshotDate);
            Assert.Equal(134_500m, history[1].ConsolidatedTryNetWorth);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void FinancialProjectionService_ProjectsSixMonths_AndEmitsAccurateHealthInsights()
    {
        var today = new DateTime(2026, 12, 15);
        var transactions = new List<FinanceTransaction>
        {
            new(1, "Gelir", "Maaş", 60_000m, "Maaş", new DateTime(2026, 12, 5)),
            new(2, "Gider", "Kira", 20_000m, "Kira", new DateTime(2026, 12, 6)),
            new(3, "Gider", "Market", 4_000m, "Market", new DateTime(2026, 12, 7)),
            new(4, "Gelir", "Maaş", 60_000m, "Maaş", new DateTime(2026, 11, 5)),
            new(5, "Gider", "Kira", 20_000m, "Kira", new DateTime(2026, 11, 6))
        };
        var accounts = new List<FinancialAccount>
        {
            new(1, 1, "TRY Banka", FinancialAccountType.Bank, "Test", "TRY", 150_000m, 0m, 0m, today, today, false),
            new(2, 1, "Kart", FinancialAccountType.CreditCard, "Test", "TRY", 0m, 10_000m, 8_500m, today, today, false)
        };
        var plans = new List<RecurringPlan>
        {
            new(1, 1, "Maaş", "Gelir", 60_000m, "Maaş", 1, new DateTime(2026, 10, 5), RecurrenceFrequency.Monthly, null, "", true, false),
            new(2, 1, "Kira", "Gider", 20_000m, "Kira", 1, new DateTime(2026, 10, 6), RecurrenceFrequency.Monthly, null, "", true, false)
        };
        var budgets = new List<MonthlyBudget>
        {
            new(1, "Market", 5_000m, 5_600m) // Over budget -> Critical insight
        };
        var investments = new List<InvestmentHolding>
        {
            new(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 100m, 200m, 800m, "TRY", today, "", today), // 80k
            new(2, 1, "GAU", "Altın", InvestmentAssetType.GoldCommodity, 5m, 2500m, 3000m, "TRY", today, "", today) // 15k -> THYAO is 84% concentration
        };

        var forecast = new FinancialProjectionService().Build(today, transactions, accounts, plans, budgets, investments, []);

        Assert.Equal(6, forecast.Months.Count);
        Assert.Equal(new DateTime(2027, 1, 1), forecast.Months[0].Month);
        Assert.Equal(60_000m, forecast.Months[0].ProjectedIncome);
        Assert.True(forecast.Months[5].CumulativeBalance > 150_000m);

        Assert.NotNull(forecast.SavingsRatePercent);
        Assert.Equal(60m, forecast.SavingsRatePercent!.Value);
        Assert.Contains(forecast.Insights, i => i.Severity == FinancialInsightSeverity.Positive && i.Title.Contains("Tasarruf Oranı", StringComparison.Ordinal));
        Assert.Contains(forecast.Insights, i => i.Severity == FinancialInsightSeverity.Positive && i.Title.Contains("Acil Durum Fonu", StringComparison.Ordinal));
        Assert.Contains(forecast.Insights, i => i.Severity == FinancialInsightSeverity.Critical && i.Title.Contains("Bütçe Aşımı", StringComparison.Ordinal));
        Assert.Contains(forecast.Insights, i => i.Severity == FinancialInsightSeverity.Critical && i.Title.Contains("Yüksek Kart Limit Kullanımı", StringComparison.Ordinal));
        Assert.Contains(forecast.Insights, i => i.Severity == FinancialInsightSeverity.Warning && i.Title.Contains("Portföy Yoğunlaşma Riski", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsView_RendersSixMonthProjection_HealthInsights_AndSavesNetWorthSnapshot()
    {
        var root = CreateTempRoot("ReportsForecastUi");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);

            wpf.Invoke(() =>
            {
                var reports = new ReportsView(new WorkspaceContext(), database);
                reports.UpdateLayout();

                var projectionGrid = Assert.IsType<DataGrid>(reports.FindName("ProjectionGrid"));
                Assert.Equal(6, projectionGrid.Items.Count);

                var insightsList = Assert.IsType<ItemsControl>(reports.FindName("InsightsList"));
                Assert.True(insightsList.Items.Count >= 1);

                var historyText = Assert.IsType<TextBlock>(reports.FindName("NetWorthHistoryText")).Text;
                Assert.Contains("4 kayıt", historyText, StringComparison.Ordinal);

                reports.SaveCurrentSnapshot();
                Assert.Contains("Bugünkü konsolide TRY net varlık", Assert.IsType<TextBlock>(reports.FindName("StatusText")).Text, StringComparison.Ordinal);
            });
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

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
