using System.Windows;
using System.Windows.Input;

namespace PersonalFinanceTracker.Wpf;

public partial class BudgetEntryWindow : Window
{
    private readonly int _id;
    private readonly int _year;
    private readonly int _month;

    internal BudgetWriteRecord? Result { get; private set; }

    internal BudgetEntryWindow(IEnumerable<string> categories, int year, int month, BudgetWriteRecord? existing = null)
    {
        InitializeComponent();
        _id = existing?.Id ?? 0;
        _year = existing?.Year ?? year;
        _month = existing?.Month ?? month;

        var items = categories.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
        if (existing is not null && !items.Contains(existing.Category, StringComparer.OrdinalIgnoreCase))
            items.Add(existing.Category);
        CategoryBox.ItemsSource = DefaultCategoryCatalog.MergeWithCustom(items, "Gider", LocalizationManager.CurrentLanguageCode);
        CategoryBox.Text = existing?.Category ?? string.Empty;
        LimitBox.Text = existing?.LimitAmount.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")) ?? string.Empty;

        if (existing is not null)
        {
            Title = "Bütçeyi düzenle";
            DialogTitle.Text = "Bütçeyi düzenle";
            DialogSubtitle.Text = $"{new DateTime(_year, _month, 1):MMMM yyyy} dönemindeki limiti güncelleyin";
            SaveButton.Content = "Değişiklikleri Kaydet";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var category = CategoryBox.Text.Trim();
        if (category.Length == 0)
        {
            ShowError("Bir kategori seçin veya kategori adı girin.");
            CategoryBox.Focus();
            return;
        }
        if (!TurkishAmountParser.TryParse(LimitBox.Text, out var limit) || limit <= 0)
        {
            ShowError("Sıfırdan büyük geçerli bir limit girin. Örnek: 1.250,50");
            LimitBox.Focus();
            return;
        }

        Result = new BudgetWriteRecord(_id, category, _year, _month, limit);
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
