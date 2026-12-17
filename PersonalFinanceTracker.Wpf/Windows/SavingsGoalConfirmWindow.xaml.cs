using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace PersonalFinanceTracker.Wpf;

public partial class SavingsGoalConfirmWindow : Window
{
    internal SavingsGoalConfirmWindow(SavingsGoalWriteRecord goal)
    {
        InitializeComponent();
        GoalNameText.Text = goal.Name;
        GoalAmountText.Text = $"Hedef: {goal.TargetAmount.ToString("C2", CultureInfo.GetCultureInfo("tr-TR"))}";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Dialog_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
