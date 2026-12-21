using System.IO;
using System.Windows;
using System.Windows.Controls;
using PersonalFinanceTracker.Core;
using PersonalFinanceTracker.Core.Services;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class V273AuditFixesUnitTests
{
    [Fact]
    public void FinancialInsightsService_ReturnsNeutralInsufficientData_WhenWorkspaceIsEmpty()
    {
        var today = new DateTime(2026, 12, 17);
        var breakdown = new FinancialInsightsService().Evaluate(
            today,
            recentTransactions: [],
            accounts: [],
            currentMonthBudgets: [],
            investments: [],
            rates: [],
            unpaidInstallments: []);

        Assert.True(breakdown.HasInsufficientData);
        Assert.Equal(0, breakdown.OverallScore);
        Assert.Equal(0, breakdown.DebtScore);
        Assert.Equal("Veri bekleniyor", breakdown.GradeLabel);
    }
}

[Collection(WpfUiTestCollection.Name)]
public sealed class V273AuditFixesWpfTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void PrivacyMode_MasksAmounts_InSavingsGoals_RecurringPlans_AndPaymentCalendar()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.V273Privacy", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var ws = new WorkspaceContext();
            var firstWs = new WorkspaceStore(db).LoadCatalog().Workspaces.First();
            ws.Select(firstWs);
            var services = FinanceServiceContainer.CreateForDatabase(db, ws);

            // Seed explicit goal + recurring plan amounts that will be visibly distinct when unmasked vs masked
            var accountId = new FinancialAccountStore(db, firstWs.Id).Load().First().Id;
            services.CreateSavingsGoalWriteStore().Add(new SavingsGoalWriteRecord(0, "Acil Fon Test", 55_000m, 12_345m));
            services.CreateRecurringPlanStore().Create(new RecurringPlanInput(
                "Kira Gideri Test",
                "Gider",
                9_876m,
                "Faturalar",
                accountId,
                DateTime.Today,
                RecurrenceFrequency.Monthly,
                null,
                "Test"));

            wpf.Invoke(() =>
            {
                var goalsView = new SavingsGoalsView(services);
                var recurringView = new RecurringPlansView(services);
                var calendarView = new PaymentCalendarView(services);
                try
                {
                    // Trigger Loaded-style refresh
                    goalsView.Refresh();
                    recurringView.Refresh();
                    calendarView.Refresh();

                    var totalTargetText = Assert.IsType<TextBlock>(goalsView.FindName("TotalTargetText"));
                    var totalSavedText = Assert.IsType<TextBlock>(goalsView.FindName("TotalSavedText"));
                    var monthlyExpenseText = Assert.IsType<TextBlock>(recurringView.FindName("MonthlyExpenseText"));
                    var summaryText = Assert.IsType<TextBlock>(calendarView.FindName("SummaryText"));

                    Assert.DoesNotContain("••••", totalTargetText.Text);
                    Assert.DoesNotContain("••••", monthlyExpenseText.Text);
                    Assert.DoesNotContain("••••", summaryText.Text);

                    // Toggle Privacy Mode ON -> all 3 views must react automatically via PrivacyModeChanged
                    Assert.True(services.AppSecurityService.TogglePrivacyMode());

                    Assert.Equal("₺ ••••", totalTargetText.Text);
                    Assert.Equal("₺ ••••", totalSavedText.Text);
                    Assert.Equal("₺ ••••", monthlyExpenseText.Text);
                    Assert.Contains("••••", summaryText.Text);

                    var plansGrid = Assert.IsType<DataGrid>(recurringView.FindName("PlansGrid"));
                    Assert.NotEmpty(plansGrid.Items);
                    var firstPlanRow = plansGrid.Items[0]!;
                    var amountProp = firstPlanRow.GetType().GetProperty("AmountDisplay")!.GetValue(firstPlanRow)?.ToString();
                    Assert.Equal("₺ ••••", amountProp);

                    var occGrid = Assert.IsType<DataGrid>(calendarView.FindName("OccurrenceGrid"));
                    Assert.NotEmpty(occGrid.Items);
                    var firstOccRow = occGrid.Items[0]!;
                    var occAmountProp = firstOccRow.GetType().GetProperty("AmountDisplay")!.GetValue(firstOccRow)?.ToString();
                    Assert.Equal("₺ ••••", occAmountProp);

                    // Toggle Privacy Mode OFF -> real amounts return
                    Assert.False(services.AppSecurityService.TogglePrivacyMode());
                    Assert.DoesNotContain("••••", totalTargetText.Text);
                    Assert.DoesNotContain("••••", monthlyExpenseText.Text);
                }
                finally
                {
                    goalsView.DetachEvents();
                    recurringView.DetachEvents();
                    calendarView.DetachEvents();
                }
            });
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LocalizationDictionaries_TrAndEn_HaveExactBidirectionalKeyParity()
    {
        wpf.Invoke(() =>
        {
            var trDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/Strings.tr-TR.xaml", UriKind.Absolute)
            };
            var enDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/Strings.en-US.xaml", UriKind.Absolute)
            };

            Assert.Equal(trDict.Keys.Count, enDict.Keys.Count);

            foreach (var key in trDict.Keys)
            {
                Assert.True(enDict.Contains(key), $"Strings.en-US.xaml is missing key '{key}'.");
                Assert.False(string.IsNullOrWhiteSpace(trDict[key]?.ToString()), $"Strings.tr-TR.xaml key '{key}' is empty.");
            }

            foreach (var key in enDict.Keys)
            {
                Assert.True(trDict.Contains(key), $"Strings.tr-TR.xaml is missing key '{key}'.");
                Assert.False(string.IsNullOrWhiteSpace(enDict[key]?.ToString()), $"Strings.en-US.xaml key '{key}' is empty.");
            }

            // Spot-check newly added v2.7.3 keys across sub-views and shortcuts
            string[] expectedNewKeys =
            [
                "Str.Accounts.KpiCashBank",
                "Str.Loans.EarlyPayoffAmountLabel",
                "Str.Budgets.KpiTotal",
                "Str.Goals.KpiTotalTarget",
                "Str.Recurring.KpiActive",
                "Str.Calendar.MarkPaidBtn",
                "Str.Transactions.SummaryNet",
                "Str.Shortcuts.CtrlShiftT"
            ];

            foreach (var k in expectedNewKeys)
            {
                Assert.True(trDict.Contains(k), $"Missing TR key {k}");
                Assert.True(enDict.Contains(k), $"Missing EN key {k}");
            }
        });
    }
}
