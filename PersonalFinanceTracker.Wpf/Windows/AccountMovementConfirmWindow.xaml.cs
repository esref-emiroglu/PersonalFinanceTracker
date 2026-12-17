using System.Globalization;
using System.Windows;

namespace PersonalFinanceTracker.Wpf;

public partial class AccountMovementConfirmWindow : Window
{
    internal AccountMovementConfirmWindow(AccountMovement movement)
    {
        InitializeComponent();
        TypeText.Text = movement.Type == AccountMovementType.Transfer ? "Para transferi" : "Kredi kartı ödemesi";
        DetailsText.Text = $"{movement.SourceName}  →  {movement.TargetName}\n{movement.Description}";
        AmountText.Text = movement.CurrencyCode == "TRY"
            ? movement.Amount.ToString("C2", CultureInfo.GetCultureInfo("tr-TR"))
            : $"{movement.Amount.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))} {movement.CurrencyCode}";
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
