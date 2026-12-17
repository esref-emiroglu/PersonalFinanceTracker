using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace PersonalFinanceTracker.Wpf;

public partial class TransactionConfirmWindow : Window
{
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    internal TransactionConfirmWindow(FinanceTransaction transaction)
    {
        InitializeComponent();
        DescriptionText.Text = transaction.Description;
        AmountText.Text = $"{transaction.Type} · {transaction.Amount.ToString("C2", TurkishCulture)}";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Dialog_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
