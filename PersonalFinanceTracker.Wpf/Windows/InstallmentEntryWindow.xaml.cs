using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

public partial class InstallmentEntryWindow : Window
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly bool _ready;

    internal InstallmentPlanInput? Result { get; private set; }

    internal InstallmentEntryWindow(IReadOnlyList<FinancialAccount> creditCards, int? selectedCardId = null)
    {
        InitializeComponent();
        var activeCards = creditCards.Where(a => !a.IsArchived && a.Type == FinancialAccountType.CreditCard).ToList();
        CardBox.ItemsSource = activeCards;
        CardBox.SelectedItem = selectedCardId.HasValue
            ? activeCards.FirstOrDefault(c => c.Id == selectedCardId.Value) ?? activeCards.FirstOrDefault()
            : activeCards.FirstOrDefault();
        DateBox.SelectedDate = DateTime.Today;
        _ready = true;
        UpdatePreview();
    }

    private void Input_Changed(object sender, SelectionChangedEventArgs e) => UpdatePreview();
    private void Date_Changed(object sender, SelectionChangedEventArgs e) => UpdatePreview();
    private void Amount_Changed(object sender, TextChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (!_ready || PreviewText is null) return;
        if (CardBox.SelectedItem is not FinancialAccount card)
        {
            PreviewText.Text = "Önce aktif bir kredi kartı seçin.";
            return;
        }

        if (!TurkishAmountParser.TryParse(AmountBox.Text, out var total) || total <= 0m)
        {
            PreviewText.Text = $"Kullanılabilir Limit: {card.AvailableCredit:N2} {card.CurrencyCode} · İlk kesim: Ayın {card.StatementDay}. günü";
            return;
        }

        var count = SelectedCount();
        var slices = InstallmentPlanStore.SplitInstallments(total, count);
        var purchaseDate = DateBox.SelectedDate?.Date ?? DateTime.Today;
        var firstStatement = CreditCardStatementService.ComputeFirstStatementDate(purchaseDate, card.StatementDay);
        PreviewText.Text = $"{count} x {slices[0]:N2} {card.CurrencyCode} (İlk ekstre: {firstStatement:dd.MM.yyyy}) · Kalan limit: {(card.AvailableCredit - total):N2} {card.CurrencyCode}";
    }

    private int SelectedCount()
    {
        if (CountBox.SelectedItem is ComboBoxItem item && int.TryParse(item.Content?.ToString(), out var c))
            return Math.Clamp(c, 2, 36);
        return 6;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (CardBox.SelectedItem is not FinancialAccount card)
        {
            Warn("Aktif bir kredi kartı seçin.");
            return;
        }
        if (string.IsNullOrWhiteSpace(DescriptionBox.Text))
        {
            Warn("Harcama açıklaması girin.");
            DescriptionBox.Focus();
            return;
        }
        if (string.IsNullOrWhiteSpace(CategoryBox.Text))
        {
            Warn("Kategori girin.");
            CategoryBox.Focus();
            return;
        }
        if (!TurkishAmountParser.TryParse(AmountBox.Text, out var total) || total <= 0m)
        {
            Warn("Geçerli bir toplam harcama tutarı girin.");
            AmountBox.Focus();
            return;
        }
        if (card.CreditLimit > 0m && total > card.AvailableCredit)
        {
            Warn($"Toplam tutar ({total:N2} {card.CurrencyCode}) kartın kullanılabilir limitini ({card.AvailableCredit:N2} {card.CurrencyCode}) aşıyor.");
            return;
        }

        var date = DateBox.SelectedDate?.Date ?? DateTime.Today;
        Result = new InstallmentPlanInput(
            card.Id,
            DescriptionBox.Text.Trim(),
            CategoryBox.Text.Trim(),
            total,
            SelectedCount(),
            date);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    private void Warn(string message) => ThemedMessageDialog.Show(this, message, "Taksitli Harcama", MessageBoxButton.OK, MessageBoxImage.Warning);
}
