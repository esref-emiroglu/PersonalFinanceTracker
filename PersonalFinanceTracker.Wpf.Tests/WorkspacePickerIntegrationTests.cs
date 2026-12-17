using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class WorkspacePickerIntegrationTests(WpfApplicationFixture wpf)
{
    [TestCopyIntegrationFact]
    public void WorkspacePicker_RendersNameAndType_AndSelectionRefreshesScopedDashboard()
    {
        var root = Environment.GetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable)!;
        var databasePath = Environment.GetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable)!;
        var canonicalRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var canonicalDatabasePath = Path.GetFullPath(databasePath);
        Assert.StartsWith(canonicalRoot, canonicalDatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(canonicalDatabasePath));
        Assert.False(string.Equals(canonicalDatabasePath, FinanceDatabase.DefaultPath, StringComparison.OrdinalIgnoreCase));

        wpf.Invoke(() =>
        {
            var database = FinanceDatabase.ForApplication();
            var catalog = new WorkspaceStore(database).LoadCatalog();
            var business = catalog.Workspaces.SingleOrDefault(item => item.Type == WorkspaceType.Business);
            if (business is null)
            {
                var id = new WorkspaceStore(database).Create("Test İşletmesi", WorkspaceType.Business);
                business = new WorkspaceStore(database).FindById(id)!;
            }

            var window = new MainWindow();
            try
            {
                var picker = Assert.IsType<ComboBox>(window.FindName("WorkspacePicker"));
                var testModeBanner = Assert.IsType<Border>(window.FindName("TestModeBanner"));
                var headerTestMode = Assert.IsType<Border>(window.FindName("HeaderTestMode"));
                Assert.Equal(Visibility.Collapsed, testModeBanner.Visibility);
                Assert.Equal(Visibility.Visible, headerTestMode.Visibility);
                Assert.Contains("GERÇEK VERİTABANI KULLANILMIYOR",
                    Assert.IsType<TextBlock>(headerTestMode.Child).Text,
                    StringComparison.Ordinal);
                var records = Assert.IsAssignableFrom<IEnumerable<WorkspaceRecord>>(picker.ItemsSource);
                var personal = Assert.Single(records, item => item.Type == WorkspaceType.Personal);
                var pickerBusiness = Assert.Single(records, item => item.Id == business.Id);

                Assert.Equal(personal.Id, picker.SelectedValue);
                AssertWorkspaceTemplate(picker.ItemTemplate, personal, "Kişisel");
                AssertWorkspaceTemplate(picker.ItemTemplate, pickerBusiness, "İşletme");

                var personalSnapshot = new ReadOnlyFinanceStore(database, personal.Id).Load();
                var personalIncome = personalSnapshot.Transactions.Where(row => row.Type == "Gelir").Sum(row => row.Amount);
                var personalExpense = personalSnapshot.Transactions.Where(row => row.Type == "Gider").Sum(row => row.Amount);
                var businessSnapshot = new ReadOnlyFinanceStore(database, pickerBusiness.Id).Load();
                Assert.Empty(businessSnapshot.Transactions);

                picker.SelectedItem = pickerBusiness;
                Assert.Equal(pickerBusiness.Id, picker.SelectedValue);
                Assert.Contains(pickerBusiness.Name, window.Title, StringComparison.Ordinal);
                Assert.Equal("₺0,00", Assert.IsType<TextBlock>(window.FindName("BalanceText")).Text);

                picker.SelectedItem = personal;
                Assert.Equal(personal.Id, picker.SelectedValue);
                Assert.Contains(personal.Name, window.Title, StringComparison.Ordinal);
                Assert.Equal((personalIncome - personalExpense).ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")),
                    Assert.IsType<TextBlock>(window.FindName("BalanceText")).Text);

                picker.SelectedItem = pickerBusiness;
                Assert.Equal(pickerBusiness.Id, picker.SelectedValue);
                Assert.Equal("₺0,00", Assert.IsType<TextBlock>(window.FindName("BalanceText")).Text);
            }
            finally { window.Close(); }
        });
    }

    private static void AssertWorkspaceTemplate(DataTemplate template, WorkspaceRecord workspace, string expectedType)
    {
        var grid = Assert.IsType<Grid>(template.LoadContent());
        grid.DataContext = workspace;
        var name = Assert.IsType<TextBlock>(grid.Children[0]);
        var badge = Assert.IsType<Border>(grid.Children[1]);
        var type = Assert.IsType<TextBlock>(badge.Child);
        name.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
        type.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        Assert.Equal(workspace.Name, name.Text);
        Assert.Equal(expectedType, type.Text);
    }
}

public sealed class TestCopyIntegrationFactAttribute : FactAttribute
{
    public TestCopyIntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable)))
            Skip = "Bu WPF entegrasyon testi yalnızca açıkça belirtilmiş migration test kopyasıyla çalışır.";
    }
}
