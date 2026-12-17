using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace PersonalFinanceTracker.Wpf;

public partial class BudgetConfirmWindow : Window
{
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    internal BudgetConfirmWindow(BudgetWriteRecord budget)
    {
        InitializeComponent();
        CategoryText.Text = $"{budget.Category} · {new DateTime(budget.Year, budget.Month, 1).ToString("MMMM yyyy", TurkishCulture)}";
        LimitText.Text = $"Aylık limit: {budget.LimitAmount.ToString("C2", TurkishCulture)}";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Dialog_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
