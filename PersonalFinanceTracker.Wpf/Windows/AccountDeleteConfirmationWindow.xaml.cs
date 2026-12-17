using System.Windows;

namespace PersonalFinanceTracker.Wpf;

public partial class AccountDeleteConfirmationWindow : Window
{
    internal AccountDeleteConfirmationWindow(string accountName)
    {
        InitializeComponent();
        AccountNameText.Text = accountName;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
