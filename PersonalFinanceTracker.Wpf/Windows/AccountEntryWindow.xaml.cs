using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

public partial class AccountEntryWindow : Window
{
    internal FinancialAccountInput? Result { get; private set; }

    internal AccountEntryWindow(FinancialAccount? existing = null)
    {
        InitializeComponent();
        if (existing is not null)
        {
            Heading.Text = "Hesabı düzenle"; SaveButton.Content = "Değişiklikleri Kaydet";
            TypeBox.SelectedIndex = (int)existing.Type; TypeBox.IsEnabled = false;
            NameBox.Text = existing.Name; BankBox.Text = existing.BankName ?? ""; CurrencyBox.Text = existing.CurrencyCode;
            OpeningBox.Text = existing.OpeningBalance.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
            LimitBox.Text = existing.CreditLimit.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
            DebtBox.Text = existing.OpeningDebt.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
            StatementDayBox.Text = existing.StatementDay.ToString(System.Globalization.CultureInfo.InvariantCulture);
            DueDayBox.Text = existing.DueDay.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else TypeBox.SelectedIndex = 0;
        UpdateTypeFields();
    }

    private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateTypeFields();

    private void UpdateTypeFields()
    {
        if (TypeBox is null || BalancePanel is null) return;
        var type = (FinancialAccountType)Math.Max(0, TypeBox.SelectedIndex);
        var card = type == FinancialAccountType.CreditCard;
        BankLabel.Visibility = BankBox.Visibility = type == FinancialAccountType.Cash ? Visibility.Collapsed : Visibility.Visible;
        BalancePanel.Visibility = card ? Visibility.Collapsed : Visibility.Visible;
        CardPanel.Visibility = card ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveButton.IsEnabled || Result is not null) return;
        if (TypeBox.SelectedIndex < 0) { Warn("Hesap türü seçin."); return; }
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { Warn("Hesap adı boş bırakılamaz."); NameBox.Focus(); return; }
        var type = (FinancialAccountType)TypeBox.SelectedIndex;
        decimal opening = 0, limit = 0, debt = 0;
        int statementDay = 15, dueDay = 25;
        if (type != FinancialAccountType.CreditCard && (!TurkishAmountParser.TryParse(OpeningBox.Text, out opening) || opening < 0))
        { Warn("Açılış bakiyesini sıfır veya daha büyük geçerli bir tutar olarak girin."); OpeningBox.Focus(); return; }
        if (type == FinancialAccountType.CreditCard)
        {
            if (!TurkishAmountParser.TryParse(LimitBox.Text, out limit) || limit < 0) { Warn("Kredi limiti sıfır veya daha büyük geçerli bir tutar olmalı."); LimitBox.Focus(); return; }
            if (!TurkishAmountParser.TryParse(DebtBox.Text, out debt) || debt < 0) { Warn("Başlangıç borcu sıfır veya daha büyük geçerli bir tutar olmalı."); DebtBox.Focus(); return; }
            if (debt > limit) { Warn("Başlangıç kart borcu kredi limitini aşamaz."); DebtBox.Focus(); return; }
            if (!int.TryParse(StatementDayBox.Text.Trim(), out statementDay) || statementDay is < 1 or > 28) { Warn("Hesap kesim günü 1 ile 28 arasında tam sayı olmalı."); StatementDayBox.Focus(); return; }
            if (!int.TryParse(DueDayBox.Text.Trim(), out dueDay) || dueDay is < 1 or > 28) { Warn("Son ödeme günü 1 ile 28 arasında tam sayı olmalı."); DueDayBox.Focus(); return; }
        }
        var currency = CurrencyBox.Text.Trim().ToUpperInvariant();
        if (currency.Length != 3 || currency.Any(c => !char.IsAsciiLetter(c))) { Warn("Para birimi üç harfli kod olmalı. Örnek: TRY"); CurrencyBox.Focus(); return; }
        Result = new FinancialAccountInput(NameBox.Text.Trim(), type, type == FinancialAccountType.Cash ? null : BankBox.Text.Trim(), currency, opening, limit, debt, statementDay, dueDay);
        SaveButton.IsEnabled = false;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    private void Warn(string text) => ThemedMessageDialog.Show(this, text, "Bilgileri kontrol edin", MessageBoxButton.OK, MessageBoxImage.Warning);
}
