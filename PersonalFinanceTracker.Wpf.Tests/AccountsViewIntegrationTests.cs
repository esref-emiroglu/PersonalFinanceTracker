using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class AccountsViewIntegrationTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void AccountsView_AndEntryDialogLoadAgainstAnIsolatedSchemaTwoDatabase()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.AccountsViewTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "accounts-test.db");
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
        migrator.MigrateForTest(); migrator.MigrateForTest();
        var workspace = new WorkspaceRecord(1, "Test Kişisel", WorkspaceType.Personal, DateTime.UtcNow);
        var context = new WorkspaceContext(); context.Load(new WorkspaceCatalog(true, [workspace], "Test"));
        new FinancialAccountStore(database, 1).Create(new FinancialAccountInput("Test cüzdanı", FinancialAccountType.Cash, null, "TRY", 825.50m, 0m, 0m));

        try
        {
            wpf.Invoke(() =>
            {
                var view = new AccountsView(context, database); view.Refresh();
                view.Measure(new System.Windows.Size(1100, 760)); view.Arrange(new System.Windows.Rect(0, 0, 1100, 760)); view.UpdateLayout();
                Assert.Single(Assert.IsType<ItemsControl>(view.FindName("AccountsList")).Items);
                Assert.Equal("1", Assert.IsType<TextBlock>(view.FindName("AccountCount")).Text);
                Assert.Equal(825.50m.ToString("C2", CultureInfo.GetCultureInfo("tr-TR")), Assert.IsType<TextBlock>(view.FindName("AssetsTotal")).Text);
                Assert.Equal("Test cüzdanı", Assert.IsType<TextBlock>(view.FindName("DetailAccountName")).Text);
                Assert.Equal(Visibility.Visible, Assert.IsType<Border>(view.FindName("DetailsPanel")).Visibility);
                var host = new Window { Content = view, Width = 1100, Height = 760, WindowStartupLocation = WindowStartupLocation.CenterScreen };
                try
                {
                    host.Show();
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                    view.Refresh();
                    CaptureVisual(view, "accounts-gallery.png");
                    var accountsList = Assert.IsType<ItemsControl>(view.FindName("AccountsList"));
                    Assert.Single(accountsList.Items);
                    var accountSelect = FindVisualChildren<Button>(accountsList).Single(button => button.Tag is FinancialAccount account && account.Name == "Test cüzdanı");
                    accountSelect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, accountSelect));
                    Assert.Equal("Test cüzdanı", Assert.IsType<TextBlock>(view.FindName("DetailAccountName")).Text);
                    Assert.Equal(825.50m.ToString("C2", CultureInfo.GetCultureInfo("tr-TR")), Assert.IsType<TextBlock>(view.FindName("DetailBalance")).Text);
                    Assert.NotNull(view.FindName("DetailEditButton"));
                    Assert.NotNull(view.FindName("DetailArchiveButton"));
                    Assert.NotNull(view.FindName("DetailDeleteButton"));
                    Assert.DoesNotContain(FindVisualChildren<Button>(accountsList), button => button.Content?.ToString() is "Düzenle" or "Arşivle" or "Sil");

                    var dialog = new AccountEntryWindow { Owner = host };
                    try
                    {
                        Assert.NotNull(dialog.FindName("TypeBox")); Assert.NotNull(dialog.FindName("OpeningBox"));
                        dialog.Show();
                        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                        Assert.True(dialog.IsVisible);

                        var typeBox = Assert.IsType<ComboBox>(dialog.FindName("TypeBox"));
                        var nameBox = Assert.IsType<TextBox>(dialog.FindName("NameBox"));
                        var currencyBox = Assert.IsType<TextBox>(dialog.FindName("CurrencyBox"));
                        var openingBox = Assert.IsType<TextBox>(dialog.FindName("OpeningBox"));
                        nameBox.Text = "Ana cüzdan";
                        currencyBox.Text = "TRY";
                        openingBox.Text = "5000";
                        dialog.UpdateLayout();
                        AssertTextIsNotVerticallyClipped(nameBox);
                        AssertTextIsNotVerticallyClipped(currencyBox);
                        AssertTextIsNotVerticallyClipped(openingBox);
                        CaptureDialog(dialog, "account-cash.png");

                        typeBox.SelectedIndex = (int)FinancialAccountType.Bank;
                        dialog.UpdateLayout();
                        var bankBox = Assert.IsType<TextBox>(dialog.FindName("BankBox"));
                        bankBox.Text = "Örnek Banka";
                        Assert.Equal(Visibility.Visible, bankBox.Visibility);
                        AssertTextIsNotVerticallyClipped(bankBox);
                        CaptureDialog(dialog, "account-bank.png");

                        typeBox.SelectedIndex = (int)FinancialAccountType.CreditCard;
                        dialog.UpdateLayout();
                        var limitBox = Assert.IsType<TextBox>(dialog.FindName("LimitBox"));
                        var debtBox = Assert.IsType<TextBox>(dialog.FindName("DebtBox"));
                        limitBox.Text = "25000";
                        debtBox.Text = "5000";
                        Assert.Equal(Visibility.Visible, limitBox.Visibility);
                        Assert.Equal(Visibility.Visible, debtBox.Visibility);
                        AssertTextIsNotVerticallyClipped(limitBox);
                        AssertTextIsNotVerticallyClipped(debtBox);
                        CaptureDialog(dialog, "account-credit-card.png");
                    }
                    finally { dialog.Close(); }

                    AddAccountThroughUi(view);
                    Assert.Equal(2, accountsList.Items.Count);
                    Assert.Equal(5000m, Assert.Single(accountsList.Items.OfType<FinancialAccount>(), account => account.Name == "Arayüz hesabı").OpeningBalance);
                    var existingAccount = Assert.Single(new FinancialAccountStore(database, 1).Load(), account => account.Name == "Test cüzdanı");
                    var editDialog = new AccountEntryWindow(existingAccount) { Owner = host };
                    try
                    {
                        editDialog.Show();
                        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                        Assert.Equal("Hesabı düzenle", Assert.IsType<TextBlock>(editDialog.FindName("Heading")).Text);
                        Assert.Equal(existingAccount.Name, Assert.IsType<TextBox>(editDialog.FindName("NameBox")).Text);
                        Assert.Equal("825,50", Assert.IsType<TextBox>(editDialog.FindName("OpeningBox")).Text);
                    }
                    finally { editDialog.Close(); }
                    ExerciseDeleteConfirmation(view, "Test cüzdanı", confirm: false);
                    Assert.Equal(2, accountsList.Items.Count);
                    ExerciseDeleteConfirmation(view, "Test cüzdanı", confirm: true);
                    Assert.Single(accountsList.Items);
                    Assert.Equal("Arayüz hesabı", Assert.IsType<FinancialAccount>(accountsList.Items[0]).Name);
                    Assert.Contains("silindi", Assert.IsType<TextBlock>(view.FindName("StatusText")).Text, StringComparison.OrdinalIgnoreCase);
                }
                finally { host.Close(); }
            });
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (DirectoryNotFoundException) { } }
    }

    private static void AddAccountThroughUi(AccountsView view)
    {
        var addButton = Assert.IsType<Button>(view.FindName("NewAccountButton"));
        var operation = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<AccountEntryWindow>().Single();
            Assert.Equal((int)FinancialAccountType.Cash, Assert.IsType<ComboBox>(dialog.FindName("TypeBox")).SelectedIndex);
            Assert.IsType<TextBox>(dialog.FindName("NameBox")).Text = "Arayüz hesabı";
            Assert.IsType<TextBox>(dialog.FindName("CurrencyBox")).Text = "TRY";
            Assert.IsType<TextBox>(dialog.FindName("OpeningBox")).Text = "5000";
            var saveButton = Assert.IsType<Button>(dialog.FindName("SaveButton"));
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, saveButton));
            // A rapid second click must not produce a second successful save result.
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, saveButton));
        }));
        addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, addButton));
        operation.Wait();
    }

    private static void ExerciseDeleteConfirmation(AccountsView view, string accountName, bool confirm)
    {
        var accountsList = Assert.IsType<ItemsControl>(view.FindName("AccountsList"));
        accountsList.UpdateLayout();
        Window.GetWindow(accountsList)?.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        accountsList.UpdateLayout();
        var selectedAccount = Assert.Single(accountsList.Items.OfType<FinancialAccount>(), account => account.Name == accountName);
        var selectButton = FindVisualChildren<Button>(accountsList).Single(button => button.Tag is FinancialAccount account && account.Id == selectedAccount.Id);
        selectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, selectButton));
        var deleteButton = Assert.IsType<Button>(view.FindName("DetailDeleteButton"));
        var operation = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<AccountDeleteConfirmationWindow>().Single();
            Assert.Equal(accountName, Assert.IsType<TextBlock>(dialog.FindName("AccountNameText")).Text);
            var buttonName = confirm ? "ConfirmButton" : "CancelButton";
            var confirmationButton = Assert.IsType<Button>(dialog.FindName(buttonName));
            confirmationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, confirmationButton));
        }));
        deleteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, deleteButton));
        operation.Wait();
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private static void AssertTextIsNotVerticallyClipped(TextBox textBox)
    {
        textBox.UpdateLayout();
        var host = Assert.IsType<ScrollViewer>(textBox.Template.FindName("PART_ContentHost", textBox));
        Assert.True(host.ViewportHeight > 0, $"{textBox.Name} metin alanı görünür bir yüksekliğe sahip olmalı.");
        Assert.True(host.ViewportHeight + 0.5 >= host.ExtentHeight,
            $"{textBox.Name} metin satırı viewport'tan yüksek: {host.ViewportHeight} < {host.ExtentHeight}.");
    }

    private static void CaptureDialog(Window dialog, string fileName)
    {
        var width = Math.Max(1, (int)Math.Ceiling(dialog.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(dialog.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(dialog);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var outputDirectory = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-AccountEntryVisual");
        Directory.CreateDirectory(outputDirectory);
        using var output = File.Create(Path.Combine(outputDirectory, fileName));
        encoder.Save(output);
    }

    private static void CaptureVisual(FrameworkElement visual, string fileName)
    {
        visual.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(visual.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(visual.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var outputDirectory = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-VisualReview");
        Directory.CreateDirectory(outputDirectory);
        using var output = File.Create(Path.Combine(outputDirectory, fileName));
        encoder.Save(output);
    }
}
