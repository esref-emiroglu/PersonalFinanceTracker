using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class AccountMovementsIntegrationTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void AccountMovementDialogsAndHistory_LoadAgainstIsolatedSchemaThreeDatabase()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.AccountMovementsUiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "movements-test.db");
        var database = FinanceDatabase.ForTest(path, root);
        using (var connection = database.CreateTestDatabase())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE Transactions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Type TEXT NOT NULL CHECK(Type IN ('Gelir','Gider')), Description TEXT NOT NULL, Amount TEXT NOT NULL, Category TEXT NOT NULL, TransactionDate TEXT NOT NULL);
                CREATE TABLE MonthlyBudgets (Id INTEGER PRIMARY KEY AUTOINCREMENT, Category TEXT NOT NULL, Year INTEGER NOT NULL, Month INTEGER NOT NULL CHECK(Month BETWEEN 1 AND 12), LimitAmount TEXT NOT NULL, UNIQUE(Category,Year,Month));
                CREATE TABLE SavingsGoals (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, TargetAmount TEXT NOT NULL, SavedAmount TEXT NOT NULL, CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
                """;
            command.ExecuteNonQuery();
        }
        var migrator = new WorkspaceSchemaMigrator(database);
        migrator.MigrateForTest(); migrator.MigrateForTest(); migrator.MigrateForTest();
        Assert.True(database.SupportsAccountMovementsSchema());
        var accountStore = new FinancialAccountStore(database, 1);
        var sourceId = accountStore.Create(new FinancialAccountInput("Banka", FinancialAccountType.Bank, "Test Bankası", "TRY", 5000m, 0m, 0m));
        var targetId = accountStore.Create(new FinancialAccountInput("Nakit", FinancialAccountType.Cash, null, "TRY", 250m, 0m, 0m));
        var cardId = accountStore.Create(new FinancialAccountInput("Kart", FinancialAccountType.CreditCard, "Kart Bankası", "TRY", 0m, 5000m, 1000m));
        var workspace = new WorkspaceContext();
        workspace.Load(new WorkspaceCatalog(true, [new WorkspaceRecord(1, "Kişisel", WorkspaceType.Personal, DateTime.UtcNow)], "Test"));

        try
        {
            wpf.Invoke(() =>
            {
                var view = new AccountsView(workspace, database);
                view.Refresh();
                Assert.True(Assert.IsType<Button>(view.FindName("TransferButton")).IsEnabled);
                Assert.True(Assert.IsType<Button>(view.FindName("CardPaymentButton")).IsEnabled);
                Assert.True(Assert.IsType<Button>(view.FindName("MovementHistoryButton")).IsEnabled);

                var accounts = accountStore.Load(includeArchived: true);
                var transfer = new AccountMovementEntryWindow(accounts, AccountMovementType.Transfer);
                Assert.IsType<ComboBox>(transfer.FindName("SourceBox")).SelectedValue = sourceId;
                var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    Assert.Contains("TRANSFER", Assert.IsType<TextBlock>(transfer.FindName("TypeLabel")).Text);
                    Assert.Equal(sourceId, Assert.IsType<ComboBox>(transfer.FindName("SourceBox")).SelectedValue);
                    Assert.Equal(targetId, Assert.IsType<ComboBox>(transfer.FindName("TargetBox")).SelectedValue);
                    Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(transfer.FindName("PaymentPreview")).Visibility);
                    Assert.IsType<TextBox>(transfer.FindName("AmountBox")).Text = "1.250,50";
                    Assert.IsType<TextBox>(transfer.FindName("DescriptionBox")).Text = "Arayüz transfer testi";
                    Assert.IsType<DatePicker>(transfer.FindName("DateBox")).SelectedDate = new DateTime(2026, 11, 10);
                    var save = Assert.IsType<Button>(transfer.FindName("SaveButton"));
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, save));
                };
                timer.Start();
                Assert.True(transfer.ShowDialog());
                Assert.Equal(1250.50m, transfer.Result!.Amount);
                Assert.Equal("TRY", transfer.Result.CurrencyCode);
                var movementStore = new AccountMovementStore(database, 1);
                movementStore.Create(transfer.Result);

                var refreshedAccounts = accountStore.Load(includeArchived: true);
                var payment = new AccountMovementEntryWindow(refreshedAccounts, AccountMovementType.CreditCardPayment);
                var paymentTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
                paymentTimer.Tick += (_, _) =>
                {
                    paymentTimer.Stop();
                    Assert.Equal(cardId, Assert.IsType<ComboBox>(payment.FindName("TargetBox")).SelectedValue);
                    Assert.Equal(Visibility.Visible, Assert.IsType<Border>(payment.FindName("PaymentPreview")).Visibility);
                    Assert.Contains("1.000", Assert.IsType<TextBlock>(payment.FindName("CurrentDebtText")).Text);
                    payment.DialogResult = false;
                };
                paymentTimer.Start();
                Assert.False(payment.ShowDialog());
                Assert.Null(payment.Result);

                var history = new AccountMovementsWindow(database, workspace);
                history.Show();
                history.UpdateLayout();
                Assert.Single(Assert.IsType<DataGrid>(history.FindName("MovementGrid")).Items);
                history.Close();
                Assert.Equal(3749.50m, Assert.Single(accountStore.Load(), x => x.Id == sourceId).Balance);
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

}
