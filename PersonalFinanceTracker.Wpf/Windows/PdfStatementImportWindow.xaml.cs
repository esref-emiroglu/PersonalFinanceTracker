using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PersonalFinanceTracker.Wpf;

public partial class PdfStatementImportWindow : Window
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;
    private readonly ObservableCollection<PreviewRowVm> _rows = [];
    private BankStatementParseResult? _parsedResult;

    public PdfStatementImportWindow() : this(FinanceServiceContainer.CreateDefault()) { }

    internal PdfStatementImportWindow(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        AvailableCategories = BuildAvailableCategories();
        DataContext = this;
        InitializeComponent();
        PreviewGrid.ItemsSource = _rows;
        PopulateAccounts();
    }

    public IReadOnlyList<string> AvailableCategories { get; }
    public int ImportedCount { get; private set; }
    public int? ImportedPeriodYear { get; private set; }
    public int? ImportedPeriodMonth { get; private set; }

    private IReadOnlyList<string> BuildAvailableCategories()
    {
        var dbCats = Array.Empty<string>();
        try
        {
            dbCats = _services.CreateReadOnlyStore().Load().Transactions
                .Select(t => t.Category)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            // Keep catalog only
        }

        return DefaultCategoryCatalog.MergeWithCustom(
            dbCats,
            transactionType: null,
            languageCode: _services.LocalizationService.CurrentLanguageCode);
    }

    private void PopulateAccounts()
    {
        AccountBox.Items.Clear();
        AccountBox.Items.Add(new AccountChoice(null, "Hesap bağlama"));
        if (_services.Database.SupportsAccountsSchema())
        {
            try
            {
                foreach (var acc in _services.CreateAccountStore().Load(includeArchived: false)
                             .Where(a => a.CurrencyCode.Equals("TRY", StringComparison.OrdinalIgnoreCase)))
                {
                    AccountBox.Items.Add(new AccountChoice(acc.Id, $"{acc.Name} ({acc.TypeLabel})"));
                }
            }
            catch
            {
                // Keep none option
            }
        }
        AccountBox.SelectedIndex = 0;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel_Click(this, e);
        }
    }

    private void SelectPdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "PDF Hesap Özeti Seç",
            Filter = "PDF Dosyaları (*.pdf)|*.pdf",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        ParseWithOptionalPasswordPrompt(dialog.FileName);
    }

    private void ParseWithOptionalPasswordPrompt(string filePath)
    {
        string? password = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var result = _services.PdfBankStatementImportService.ParsePdfFile(filePath, password, _services);
                LoadParsedResultForPreview(result);
                return;
            }
            catch (PdfPasswordRequiredException ex)
            {
                var pwdDialog = new PasswordDialogWindow(PasswordDialogMode.PdfStatementUnlock, minLength: 1)
                {
                    Owner = this
                };
                if (attempt > 0 || ex.IsWrongPassword)
                {
                    pwdDialog.Title = "PDF Parolası (Hatalı deneme — tekrar girin)";
                }
                if (pwdDialog.ShowDialog() != true)
                    return;
                password = pwdDialog.EnteredPassword;
            }
            catch (Exception ex)
            {
                ThemedMessageDialog.Show(this, $"PDF hesap özeti okunamadı.\n\n{ex.Message}",
                    "PDF Ekstre İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
    }

    internal void LoadParsedResultForPreview(BankStatementParseResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _parsedResult = result;
        _rows.Clear();

        var incBg = (Brush)FindResource("Theme.IncomeSurface");
        var incFg = (Brush)FindResource("Theme.Income");
        var warnBg = (Brush)FindResource("Theme.WarningSurface");
        var warnFg = (Brush)FindResource("Theme.Warning");
        var mutedBg = (Brush)FindResource("Theme.SurfaceElevated");
        var mutedFg = (Brush)FindResource("Theme.TextSecondary");

        foreach (var item in result.Items)
        {
            string statusLabel;
            Brush statusBg;
            Brush statusFg;
            if (item.Kind == StatementRowKind.CardPayment)
            {
                statusLabel = "Ödeme Atlandı";
                statusBg = mutedBg;
                statusFg = mutedFg;
            }
            else if (item.IsDuplicate)
            {
                statusLabel = "Mevcut";
                statusBg = warnBg;
                statusFg = warnFg;
            }
            else
            {
                statusLabel = "Yeni";
                statusBg = incBg;
                statusFg = incFg;
            }

            var typeLabel = item.Kind switch
            {
                StatementRowKind.Refund => "İade",
                StatementRowKind.CardPayment => "Hariç",
                _ => "Gider"
            };

            var displayCat = AvailableCategories.FirstOrDefault(c => c.Equals(item.SuggestedCategory, StringComparison.OrdinalIgnoreCase))
                ?? AvailableCategories.LastOrDefault()
                ?? item.SuggestedCategory;

            var canSelect = item.Kind is StatementRowKind.Expense or StatementRowKind.Refund && !item.IsDuplicate;
            var vm = new PreviewRowVm(
                item,
                canSelect && item.SelectedByDefault,
                canSelect,
                canSelect && item.Kind == StatementRowKind.Expense,
                item.Date.ToString("dd.MM.yyyy", Tr),
                item.Description,
                displayCat,
                typeLabel,
                item.Kind == StatementRowKind.Refund
                    ? $"-{item.AbsoluteAmount.ToString("C2", Tr)}"
                    : item.AbsoluteAmount.ToString("C2", Tr),
                item.Note,
                statusLabel,
                statusBg,
                statusFg);
            _rows.Add(vm);
        }

        // Summary strip
        PeriodText.Text = result.PeriodStart.HasValue && result.PeriodEnd.HasValue
            ? $"{result.PeriodStart:dd.MM.yyyy} – {result.PeriodEnd:dd.MM.yyyy}"
            : "—";
        var cardSuffix = !string.IsNullOrWhiteSpace(result.MaskedCardLast4) ? $" · **** {result.MaskedCardLast4}" : string.Empty;
        ParserNameText.Text = $"{result.ParserName}{cardSuffix} ({result.ParsedPageCount}/{result.TotalPageCount} sayfa)";

        StatementDebtText.Text = result.StatementTotalDebt.HasValue
            ? result.StatementTotalDebt.Value.ToString("C2", Tr)
            : "—";
        ParsedNetText.Text = result.ParsedNetTotal.ToString("C2", Tr);

        if (!result.StatementTotalDebt.HasValue)
        {
            ReconcileBadge.Background = mutedBg;
            ReconcileText.Foreground = mutedFg;
            ReconcileText.Text = "Ekstre borcu bulunamadı";
        }
        else if (result.IsReconciled)
        {
            ReconcileBadge.Background = incBg;
            ReconcileText.Foreground = incFg;
            ReconcileText.Text = TryFindResource("Str.PdfImport.ReconciledOk")?.ToString() ?? "0,00 TL fark — Doğrulandı";
        }
        else
        {
            ReconcileBadge.Background = warnBg;
            ReconcileText.Foreground = warnFg;
            ReconcileText.Text = $"{result.ReconciliationDifference ?? 0m:+0.00;-0.00;0.00} TL fark";
        }

        var instMonthly = result.MonthlyInstallmentDebtTotal.HasValue
            ? result.MonthlyInstallmentDebtTotal.Value.ToString("C2", Tr)
            : "—";
        var instRem = result.RemainingInstallmentDebtTotal.HasValue
            ? result.RemainingInstallmentDebtTotal.Value.ToString("C2", Tr)
            : "—";
        InstallmentsSummaryText.Text = $"{instMonthly} / {instRem}";

        EmptyStatePanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateImportButtonText();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows.Where(r => r.CanSelect))
            row.IsSelected = true;
        UpdateImportButtonText();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows)
            row.IsSelected = false;
        UpdateImportButtonText();
    }

    private void RowSelectionChanged_Click(object sender, RoutedEventArgs e) => UpdateImportButtonText();

    private void UpdateImportButtonText()
    {
        var count = _rows.Count(r => r.IsSelected && r.CanSelect);
        ImportButton.IsEnabled = count > 0;
        ImportButton.Content = count > 0
            ? $"Seçili {count} İşlemi İçe Aktar"
            : TryFindResource("Str.PdfImport.ImportSelectedBtn")?.ToString() ?? "Seçili İşlemleri İçe Aktar";
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var selectedRows = _rows.Where(r => r.IsSelected && r.CanSelect).ToList();
        if (selectedRows.Count == 0)
            return;

        try
        {
            var accountChoice = AccountBox.SelectedItem as AccountChoice;
            var sourceLabel = accountChoice?.AccountId is not null
                ? accountChoice.Label
                : (!string.IsNullOrWhiteSpace(_parsedResult?.MaskedCardLast4)
                    ? $"Kredi Kartı **** {_parsedResult.MaskedCardLast4}"
                    : "Kredi Kartı");

            var refundMode = RefundAsTaggedRadio.IsChecked == true
                ? RefundImportMode.AsRefundTagged
                : RefundImportMode.AsIncome;

            var selections = selectedRows.Select(r => new BankStatementImportSelection(
                r.Item.Date,
                r.Item.Description,
                r.Item.AbsoluteAmount,
                r.Category,
                r.Item.Kind,
                r.Item.Note,
                r.Item.InstallmentTag,
                r.Item.ForeignCurrencyNote,
                r.Item.Fingerprint)).ToList();

            var result = _services.PdfBankStatementImportService.ImportSelected(
                selections,
                refundMode,
                accountChoice?.AccountId,
                sourceLabel,
                _services);

            ImportedCount = result.ImportedCount;
            var anchorDate = _parsedResult?.PeriodEnd ?? selections.Max(s => s.Date);
            ImportedPeriodYear = anchorDate.Year;
            ImportedPeriodMonth = anchorDate.Month;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"İşlemler içe aktarılamadı.\n\n{ex.Message}",
                "PDF Ekstre İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private sealed record AccountChoice(int? AccountId, string Label)
    {
        public override string ToString() => Label;
    }

    internal sealed class PreviewRowVm : INotifyPropertyChanged
    {
        private bool _isSelected;
        private string _category;

        public PreviewRowVm(
            BankStatementLineItem item,
            bool isSelected,
            bool canSelect,
            bool canEditCategory,
            string dateDisplay,
            string description,
            string category,
            string typeLabel,
            string amountDisplay,
            string note,
            string statusLabel,
            Brush statusBg,
            Brush statusFg)
        {
            Item = item;
            _isSelected = isSelected;
            CanSelect = canSelect;
            CanEditCategory = canEditCategory;
            DateDisplay = dateDisplay;
            Description = description;
            _category = category;
            TypeLabel = typeLabel;
            AmountDisplay = amountDisplay;
            Note = note;
            StatusLabel = statusLabel;
            StatusBg = statusBg;
            StatusFg = statusFg;
        }

        public BankStatementLineItem Item { get; }
        public bool CanSelect { get; }
        public bool CanEditCategory { get; }
        public string DateDisplay { get; }
        public string Description { get; }
        public string TypeLabel { get; }
        public string AmountDisplay { get; }
        public string Note { get; }
        public string StatusLabel { get; }
        public Brush StatusBg { get; }
        public Brush StatusFg { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public string Category
        {
            get => _category;
            set
            {
                if (_category == value) return;
                _category = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Category)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
