using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class RecurringViewsIntegrationTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void DashboardAndAccountsGallery_RenderWithIsolatedSchemaFourPreviewData()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.PremiumUiVisual", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "transactions-preview.db");
            var database = FinanceDatabase.ForTest(path, root);
            UiPreviewDatabaseBuilder.Create(path, root);
            wpf.Invoke(() =>
            {
                var main = new MainWindow(database) { Width = 1920, Height = 1080 };
                try
                {
                    main.Show();
                    main.UpdateLayout();
                    Assert.Equal(3, Assert.IsType<ItemsControl>(main.FindName("AccountSummaryList")).Items.Count);
                    Assert.Equal(5, Assert.IsType<ItemsControl>(main.FindName("RecentGrid")).Items.Count);
                    var cashflowPeriods = Assert.IsType<ComboBox>(main.FindName("CashflowPeriodBox"));
                    var cashflowCanvas = Assert.IsType<Canvas>(main.FindName("CashflowCanvas"));
                    Assert.True(cashflowCanvas.ActualWidth > 250, "Cashflow chart should retain a useful plot width at desktop size.");
                    foreach (var periodIndex in new[] { 0, 1, 2 })
                    {
                        cashflowPeriods.SelectedIndex = periodIndex;
                        main.UpdateLayout();
                        Assert.NotEmpty(cashflowCanvas.Children);
                    }
                    cashflowPeriods.SelectedIndex = 1;
                    main.UpdateLayout();
                    CaptureWindow(main, "dashboard-1920x1080.png");

                    main.Width = 1366;
                    main.Height = 768;
                    main.UpdateLayout();
                    CaptureWindow(main, "dashboard-1366x768.png");
                    main.Width = 1280;
                    main.Height = 720;
                    main.UpdateLayout();
                    CaptureWindow(main, "dashboard-1280x720.png");

                    var accountNav = Assert.IsType<Button>(main.FindName("AccountsNavButton"));
                    accountNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, accountNav));
                    main.UpdateLayout();
                    var accountsPage = Assert.IsType<ContentControl>(main.FindName("AccountsPage"));
                    var accountsView = Assert.IsType<AccountsView>(accountsPage.Content);
                    accountsView.Refresh();
                    Assert.Equal(3, Assert.IsType<ItemsControl>(accountsView.FindName("AccountsList")).Items.Count);
                    Assert.Equal("Maaş Hesabı", Assert.IsType<TextBlock>(accountsView.FindName("DetailAccountName")).Text);
                    CaptureWindow(main, "accounts-1280x720.png");

                    main.Width = 1366;
                    main.Height = 768;
                    main.UpdateLayout();
                    CaptureWindow(main, "accounts-1366x768.png");
                    main.Width = 1920;
                    main.Height = 1080;
                    main.UpdateLayout();
                    CaptureWindow(main, "accounts-1920x1080.png");
                }
                finally { main.Close(); }
            });
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public void RecurringAndCalendarViewsLoadFromAnIsolatedSchemaFourDatabase()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.RecurringUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "recurring-ui.db");
        try
        {
            var database = FinanceDatabase.ForTest(path, root);
            using (var connection = database.CreateTestDatabase())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE TABLE Transactions(Id INTEGER PRIMARY KEY AUTOINCREMENT,Type TEXT NOT NULL CHECK(Type IN ('Gelir','Gider')),Description TEXT NOT NULL,Amount TEXT NOT NULL,Category TEXT NOT NULL,TransactionDate TEXT NOT NULL); CREATE TABLE MonthlyBudgets(Id INTEGER PRIMARY KEY AUTOINCREMENT,Category TEXT NOT NULL,Year INTEGER NOT NULL,Month INTEGER NOT NULL CHECK(Month BETWEEN 1 AND 12),LimitAmount TEXT NOT NULL,UNIQUE(Category,Year,Month)); CREATE TABLE SavingsGoals(Id INTEGER PRIMARY KEY AUTOINCREMENT,Name TEXT NOT NULL,TargetAmount TEXT NOT NULL,SavedAmount TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);";
                command.ExecuteNonQuery();
            }
            var migrator = new WorkspaceSchemaMigrator(database);
            while (!database.SupportsRecurringSchema()) migrator.MigrateForTest();
            var accounts = new FinancialAccountStore(database, 1);
            var accountId = accounts.Create(new FinancialAccountInput("Test bankası", FinancialAccountType.Bank, "Test", "TRY", 10000m, 0m, 0m));
            var planStore = new RecurringPlanStore(database, 1);
            var due = DateTime.Today;
            planStore.Create(new RecurringPlanInput("Aylık internet", "Gider", 350m, "Fatura", accountId, due,
                RecurrenceFrequency.Monthly, null, "İnternet faturası"));
            using (var connection = database.OpenReadWrite())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "INSERT INTO MonthlyBudgets (Category, Year, Month, LimitAmount, WorkspaceId) VALUES ('Fatura', $year, $month, '1000', 1); INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId, AccountId) VALUES ('Gider', 'Test internet faturası', '350', 'Fatura', $date, 1, $accountId);";
                command.Parameters.AddWithValue("$year", due.Year);
                command.Parameters.AddWithValue("$month", due.Month);
                command.Parameters.AddWithValue("$date", due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$accountId", accountId);
                command.ExecuteNonQuery();
            }
            var workspace = new WorkspaceContext();
            workspace.Load(new WorkspaceCatalog(true, [new WorkspaceRecord(1, "Kişisel", WorkspaceType.Personal, DateTime.UtcNow)], "Test"));

            wpf.Invoke(() =>
            {
                var plans = new RecurringPlansView(workspace, database);
                var plansGrid = Assert.IsType<DataGrid>(plans.FindName("PlansGrid"));
                Assert.Single(plansGrid.Items);
                Assert.True(plansGrid.Height <= 470);
                var planActions = Assert.IsType<StackPanel>(Assert.IsType<DataGridTemplateColumn>(plansGrid.Columns.Last()).CellTemplate.LoadContent());
                planActions.DataContext = plansGrid.Items[0];
                planActions.UpdateLayout();
                Assert.Equal(3, planActions.Children.Count);
                var actionButtons = planActions.Children.OfType<Button>().ToArray();
                Assert.All(actionButtons, button => Assert.True(button.Width >= 32));
                Assert.Equal("Planı düzenle", actionButtons[0].ToolTip);
                Assert.NotNull(BindingOperations.GetBinding(actionButtons[1], FrameworkElement.ToolTipProperty));
                Assert.Equal("Planı iptal et", actionButtons[2].ToolTip);
                Assert.Equal("1", Assert.IsType<TextBlock>(plans.FindName("ActiveCountText")).Text);
                var calendar = new PaymentCalendarView(workspace, database);
                Assert.Single(Assert.IsType<DataGrid>(calendar.FindName("OccurrenceGrid")).Items);
                var dialog = new RecurringPlanEntryWindow(accounts.Load());
                Assert.Equal("Gider", Assert.IsType<ComboBox>(dialog.FindName("TypeBox")).SelectedItem);
                Assert.True(Assert.IsType<ComboBox>(dialog.FindName("AccountBox")).SelectedValue is int);
                dialog.Close();

                var main = new MainWindow(database);
                try
                {
                    main.Show();
                    var accountSummary = Assert.IsType<ItemsControl>(main.FindName("AccountSummaryList"));
                    var budgetSummary = Assert.IsType<ItemsControl>(main.FindName("BudgetSummaryList"));
                    Assert.Single(accountSummary.Items);
                    Assert.Single(budgetSummary.Items);
                    var accountCard = accountSummary.Items[0]!;
                    Assert.IsAssignableFrom<Brush>(accountCard.GetType().GetProperty("Surface")!.GetValue(accountCard));
                    Assert.NotNull(accountCard.GetType().GetProperty("Secondary")!.GetValue(accountCard));
                    var periodPicker = Assert.IsType<ComboBox>(main.FindName("CashflowPeriodBox"));
                    Assert.Equal(new[] { "3 ay", "6 ay", "12 ay" }, periodPicker.Items.Cast<ComboBoxItem>().Select(item => item.Content?.ToString()));
                    Assert.Equal(1, periodPicker.SelectedIndex);
                    var cashflow = Assert.IsType<Canvas>(main.FindName("CashflowCanvas"));
                    main.UpdateLayout();
                    CaptureWindow(main, "dashboard-preview.png");
                    Assert.Equal(2, cashflow.Children.OfType<System.Windows.Shapes.Polyline>().Count());
                    var categoryList = Assert.IsType<ItemsControl>(main.FindName("CategoryList"));
                    var category = Assert.Single(categoryList.Items.Cast<object>());
                    Assert.Equal(100d, Convert.ToDouble(category.GetType().GetProperty("Progress")!.GetValue(category), System.Globalization.CultureInfo.InvariantCulture));
                    var recent = Assert.IsType<ItemsControl>(main.FindName("RecentGrid"));
                    var recentItem = Assert.Single(recent.Items);
                    var recentPresenter = new ContentPresenter
                    {
                        Content = recentItem,
                        ContentTemplate = recent.ItemTemplate
                    };
                    recentPresenter.ApplyTemplate();
                    recentPresenter.Measure(new Size(430, 64));
                    recentPresenter.Arrange(new Rect(0, 0, 430, 64));
                    var description = Assert.IsType<TextBlock>(recent.ItemTemplate.FindName("RecentDescriptionText", recentPresenter));
                    Assert.Equal("Description", BindingOperations.GetBinding(description, TextBlock.TextProperty)?.Path?.Path);
                    Assert.Equal("Test internet faturası", description.Text);
                    Assert.True(description.ActualWidth >= 150);
                    Assert.Equal("Test internet faturası", description.ToolTip);
                    Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Controls.StackPanel>(main.FindName("GoalsEmptyState")).Visibility);
                    Assert.Equal("Kişisel", Assert.IsType<TextBlock>(main.FindName("HeaderWorkspaceName")).Text);
                    var budgetRow = budgetSummary.Items[0]!;
                    Assert.Equal("Fatura", budgetRow.GetType().GetProperty("Category")!.GetValue(budgetRow));
                    Assert.Equal(35d, Convert.ToDouble(budgetRow.GetType().GetProperty("Progress")!.GetValue(budgetRow), System.Globalization.CultureInfo.InvariantCulture));
                    var recurringButton = Assert.IsType<Button>(main.FindName("RecurringPlansNavButton"));
                    recurringButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent, recurringButton));
                    Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Controls.ContentControl>(main.FindName("RecurringPlansPage")).Visibility);
                    Assert.IsType<RecurringPlansView>(Assert.IsType<System.Windows.Controls.ContentControl>(main.FindName("RecurringPlansPage")).Content);
                    Assert.Contains("Düzenli İşlemler", main.Title, StringComparison.Ordinal);
                    var calendarButton = Assert.IsType<Button>(main.FindName("PaymentCalendarNavButton"));
                    calendarButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent, calendarButton));
                    Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Controls.ContentControl>(main.FindName("PaymentCalendarPage")).Visibility);
                    Assert.IsType<PaymentCalendarView>(Assert.IsType<System.Windows.Controls.ContentControl>(main.FindName("PaymentCalendarPage")).Content);
                    Assert.Contains("Ödeme Takvimi", main.Title, StringComparison.Ordinal);
                    var calendarView = Assert.IsType<PaymentCalendarView>(Assert.IsType<System.Windows.Controls.ContentControl>(main.FindName("PaymentCalendarPage")).Content);
                    var refreshButton = Assert.IsType<Button>(calendarView.FindName("RefreshButton"));
                    Assert.Equal(104, refreshButton.Width);
                    var filter = Assert.IsType<ComboBox>(calendarView.FindName("FilterBox"));
                    Assert.NotNull(filter.ItemTemplate);
                    Assert.Equal("Yaklaşan · 7 gün", filter.SelectedItem!.GetType().GetProperty("Label")!.GetValue(filter.SelectedItem));
                    var occurrences = Assert.IsType<DataGrid>(calendarView.FindName("OccurrenceGrid"));
                    var paidButton = Assert.IsType<Button>(calendarView.FindName("PaidButton"));
                    Assert.Equal("Ödeme ayrıntıları", Assert.IsType<TextBlock>(calendarView.FindName("DetailHeading")).Text);
                    Assert.True(occurrences.Height <= 200);
                    Assert.Equal(ScrollBarVisibility.Disabled, occurrences.GetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty));
                    Assert.False(paidButton.IsEnabled);
                    occurrences.SelectedItem = occurrences.Items[0];
                    Assert.True(paidButton.IsEnabled);
                    Assert.Equal("Aylık internet", Assert.IsType<TextBlock>(calendarView.FindName("SelectedPlanName")).Text);
                    Assert.Equal("₺350,00", Assert.IsType<TextBlock>(calendarView.FindName("SelectedAmountText")).Text);

                    var back = Assert.IsType<Button>(main.FindName("BackButton"));
                    back.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent, back));
                    Assert.Contains("Düzenli İşlemler", main.Title, StringComparison.Ordinal);
                    Assert.Equal("Düzenli İşlemler", Assert.IsType<TextBlock>(main.FindName("HeaderPageTitle")).Text);
                    var forward = Assert.IsType<Button>(main.FindName("ForwardButton"));
                    forward.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent, forward));
                    Assert.Contains("Ödeme Takvimi", main.Title, StringComparison.Ordinal);

                    var sidebarWidthBefore = ((System.Windows.Controls.ColumnDefinition)main.FindName("SidebarColumn")!).Width.Value;
                    var collapse = Assert.IsType<Button>(main.FindName("SidebarToggleButton"));
                    collapse.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent, collapse));
                    Assert.True(((System.Windows.Controls.ColumnDefinition)main.FindName("SidebarColumn")!).Width.Value < sidebarWidthBefore);
                    collapse.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent, collapse));
                    Assert.True(((System.Windows.Controls.ColumnDefinition)main.FindName("SidebarColumn")!).Width.Value >= sidebarWidthBefore);
                }
                finally { main.Close(); }
            });
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static void CaptureWindow(Window window, string fileName)
    {
        window.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var outputDirectory = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-VisualReview");
        Directory.CreateDirectory(outputDirectory);
        using var output = File.Create(Path.Combine(outputDirectory, fileName));
        encoder.Save(output);
    }
}
