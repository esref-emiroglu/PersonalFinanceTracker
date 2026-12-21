using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

internal sealed record RecurringAccountChoice(int? Id, string DisplayName);
internal sealed record FrequencyChoice(RecurrenceFrequency Value, string Label);

public partial class RecurringPlanEntryWindow : Window
{
    private readonly int? _planId;
    private readonly IReadOnlyList<string> _customCategories;
    private readonly string _languageCode;
    internal RecurringPlanInput? Result { get; private set; }

    internal RecurringPlanEntryWindow(
        IReadOnlyList<FinancialAccount> accounts,
        RecurringPlan? plan = null,
        IEnumerable<string>? customCategories = null,
        string? languageCode = null)
    {
        InitializeComponent();
        _planId = plan?.Id;
        _languageCode = string.IsNullOrWhiteSpace(languageCode) ? LocalizationManager.CurrentLanguageCode : languageCode;
        var customList = (customCategories ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .ToList();
        if (plan is not null && !string.IsNullOrWhiteSpace(plan.Category))
            customList.Add(plan.Category.Trim());
        _customCategories = customList;

        Heading.Text = plan is null ? "Yeni düzenli işlem" : "Düzenli işlemi düzenle";
        Title = Heading.Text;
        TypeBox.ItemsSource = new[] { "Gider", "Gelir" };
        TypeBox.SelectedItem = plan?.Type ?? "Gider";
        TypeBox.SelectionChanged += TypeBox_SelectionChanged;
        FrequencyBox.ItemsSource = new[]
        {
            new FrequencyChoice(RecurrenceFrequency.Daily, "Günlük"),
            new FrequencyChoice(RecurrenceFrequency.Weekly, "Haftalık"),
            new FrequencyChoice(RecurrenceFrequency.Monthly, "Aylık"),
            new FrequencyChoice(RecurrenceFrequency.Yearly, "Yıllık")
        };
        FrequencyBox.DisplayMemberPath = nameof(FrequencyChoice.Label);
        FrequencyBox.SelectedValuePath = nameof(FrequencyChoice.Value);
        FrequencyBox.SelectedValue = plan?.Frequency ?? RecurrenceFrequency.Monthly;
        AccountBox.ItemsSource = new[] { new RecurringAccountChoice(null, "Hesap seçme") }
            .Concat(accounts.Where(x => !x.IsArchived).Select(x => new RecurringAccountChoice(x.Id, $"{x.Name} · {x.CurrencyCode}")))
            .ToList();
        AccountBox.SelectedValuePath = nameof(RecurringAccountChoice.Id);
        AccountBox.SelectedValue = plan?.AccountId ?? AccountBox.Items.Cast<RecurringAccountChoice>().FirstOrDefault(x => x.Id.HasValue)?.Id;
        NameBox.Text = plan?.Name ?? string.Empty;
        AmountBox.Text = plan?.Amount.ToString("N2", CultureInfo.GetCultureInfo("tr-TR")) ?? string.Empty;
        CategoryBox.Text = plan?.Category ?? DefaultCategoryCatalog.GetDefaultCategory(_languageCode);
        RefreshCategoryOptions();
        StartBox.SelectedDate = plan?.StartDate ?? DateTime.Today;
        EndBox.SelectedDate = plan?.EndDate;
        DescriptionBox.Text = plan?.Description ?? string.Empty;
        SaveButton.Content = plan is null ? "Planı Kaydet" : "Değişiklikleri Kaydet";
    }

    private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => RefreshCategoryOptions();

    private void RefreshCategoryOptions()
    {
        var currentText = CategoryBox.Text?.Trim();
        var selectedType = TypeBox.SelectedItem as string ?? "Gider";
        var merged = DefaultCategoryCatalog.MergeWithCustom(_customCategories, selectedType, _languageCode);
        CategoryBox.ItemsSource = merged;
        if (!string.IsNullOrWhiteSpace(currentText))
            CategoryBox.Text = currentText;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { Error("Plan adını girin."); return; }
        if (!TurkishAmountParser.TryParse(AmountBox.Text, out var amount) || amount <= 0) { Error("Tutar sıfırdan büyük olmalı. Örnek: 1.250,50"); return; }
        if (string.IsNullOrWhiteSpace(CategoryBox.Text)) { Error("Kategori girin."); return; }
        if (AccountBox.SelectedValue is not int) { Error("İlgili hesabı seçin."); return; }
        if (StartBox.SelectedDate is not DateTime start) { Error("Geçerli bir başlangıç tarihi seçin."); return; }
        if (EndBox.SelectedDate is DateTime end && end.Date < start.Date) { Error("Bitiş tarihi başlangıç tarihinden önce olamaz."); return; }
        if (TypeBox.SelectedItem is not string type || FrequencyBox.SelectedValue is not RecurrenceFrequency frequency) { Error("İşlem türünü ve tekrar sıklığını seçin."); return; }
        Result = new RecurringPlanInput(NameBox.Text.Trim(), type, amount, CategoryBox.Text.Trim(),
            (int)AccountBox.SelectedValue, start.Date, frequency, EndBox.SelectedDate?.Date,
            DescriptionBox.Text.Trim());
        DialogResult = true;
    }

    private void Error(string message) { ErrorText.Text = message; ErrorText.Visibility = Visibility.Visible; }
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
