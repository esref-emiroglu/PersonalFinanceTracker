using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace PersonalFinanceTracker.Wpf;

public partial class TransactionImportWindow : Window
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly CategoryRuleStore _ruleStore;
    private readonly SmartCsvImportService _smartImportService;
    private CsvParsedTable? _table;
    private List<FinanceTransaction> _existing = [];
    private List<CategoryRule> _customRules = [];
    private List<ImportPreviewRowVm> _previewRows = [];
    private bool _mappingReady;

    internal int ImportedCount { get; private set; }

    internal TransactionImportWindow(IFinanceServices services)
        : this(
            (services ?? throw new ArgumentNullException(nameof(services))).Database,
            services.WorkspaceContext.WorkspaceId,
            services.SmartCsvImportService)
    { }

    internal TransactionImportWindow(FinanceDatabase database, int workspaceId)
        : this(database, workspaceId, new SmartCsvImportService())
    { }

    private TransactionImportWindow(FinanceDatabase database, int workspaceId, SmartCsvImportService smartImportService)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _smartImportService = smartImportService ?? throw new ArgumentNullException(nameof(smartImportService));
        _ruleStore = new CategoryRuleStore(database, workspaceId);

        InitializeComponent();
        LoadInitialContext();
    }

    private void LoadInitialContext()
    {
        try
        {
            _existing = File.Exists(_database.PathName)
                ? new ReadOnlyFinanceStore(_database, _workspaceId).Load().Transactions
                : [];
            _customRules = _ruleStore.LoadCustomRules().ToList();
            RuleInfoText.Text = $"{_customRules.Count} özel kural · {CategoryRuleStore.BuiltInRules.Count} yerleşik kural";

            AccountBox.Items.Clear();
            AccountBox.Items.Add(new AccountOption(null, "Hesap bağlama (yalnızca işlem listesi)"));
            if (_database.SupportsAccountsSchema())
            {
                var accounts = new FinancialAccountStore(_database, _workspaceId)
                    .Load(includeArchived: false)
                    .Where(a => a.CurrencyCode.Equals("TRY", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var account in accounts)
                {
                    AccountBox.Items.Add(new AccountOption(account.Id, $"{account.Name} ({account.TypeLabel})"));
                }
            }
            AccountBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            SummaryText.Text = $"Bağlam yüklenemedi: {ex.Message}";
        }
    }

    internal void LoadCsvContent(string content, string displayName)
    {
        _table = CsvStatementParser.Parse(content);
        FilePathText.Text = displayName;

        PopulateMappingBoxes(_table);
        RebuildPreview();
    }

    private void PopulateMappingBoxes(CsvParsedTable table)
    {
        _mappingReady = false;
        try
        {
            var guessed = CsvStatementParser.GuessMapping(table.Headers);
            FillRequiredBox(DateColumnBox, table.Headers, guessed.DateColumn);
            FillRequiredBox(DescriptionColumnBox, table.Headers, guessed.DescriptionColumn);
            FillRequiredBox(AmountColumnBox, table.Headers, guessed.AmountColumn);
            FillOptionalBox(TypeColumnBox, table.Headers, guessed.TypeColumn, "Otomatik (Tutar işaretinden)");
            FillOptionalBox(DebitColumnBox, table.Headers, guessed.DebitColumn, "Yok (Tek Tutar sütunu)");
            FillOptionalBox(CreditColumnBox, table.Headers, guessed.CreditColumn, "Yok (Tek Tutar sütunu)");
            FillOptionalBox(CategoryColumnBox, table.Headers, guessed.CategoryColumn, "Otomatik (Kurallardan)");
            FillOptionalBox(CurrencyColumnBox, table.Headers, guessed.CurrencyColumn, "Varsayılan (TRY)");
        }
        finally
        {
            _mappingReady = true;
        }
    }

    private static void FillRequiredBox(ComboBox box, IReadOnlyList<string> headers, int selected)
    {
        box.Items.Clear();
        for (var i = 0; i < headers.Count; i++)
        {
            var label = string.IsNullOrWhiteSpace(headers[i]) ? $"Sütun {i + 1}" : headers[i];
            box.Items.Add(new ColumnOption(i, label));
        }
        if (box.Items.Count > 0)
            box.SelectedIndex = Math.Clamp(selected, 0, box.Items.Count - 1);
    }

    private static void FillOptionalBox(ComboBox box, IReadOnlyList<string> headers, int? selected, string noneLabel)
    {
        box.Items.Clear();
        box.Items.Add(new ColumnOption(null, noneLabel));
        for (var i = 0; i < headers.Count; i++)
        {
            var label = string.IsNullOrWhiteSpace(headers[i]) ? $"Sütun {i + 1}" : headers[i];
            box.Items.Add(new ColumnOption(i, label));
        }
        box.SelectedIndex = selected.HasValue && selected.Value + 1 < box.Items.Count ? selected.Value + 1 : 0;
    }

    private void RebuildPreview()
    {
        if (_table is null || _table.Headers.Count == 0 || _table.Rows.Count == 0)
        {
            _previewRows = [];
            PreviewGrid.ItemsSource = null;
            EmptyStateText.Visibility = Visibility.Visible;
            DetectedFormatText.Text = "Sayı biçimi: Otomatik";
            SummaryText.Text = "CSV dosyasında işlenecek satır bulunamadı.";
            ExcludeDuplicatesButton.IsEnabled = false;
            ImportButton.IsEnabled = false;
            return;
        }

        var dateCol = (DateColumnBox.SelectedItem as ColumnOption)?.Index ?? 0;
        var descCol = (DescriptionColumnBox.SelectedItem as ColumnOption)?.Index ?? 0;
        var amountCol = (AmountColumnBox.SelectedItem as ColumnOption)?.Index ?? 0;
        var typeCol = (TypeColumnBox.SelectedItem as ColumnOption)?.Index;
        var debitCol = (DebitColumnBox.SelectedItem as ColumnOption)?.Index;
        var creditCol = (CreditColumnBox.SelectedItem as ColumnOption)?.Index;
        var categoryCol = (CategoryColumnBox.SelectedItem as ColumnOption)?.Index;
        var currencyCol = (CurrencyColumnBox.SelectedItem as ColumnOption)?.Index;

        var mapping = new CsvColumnMapping(dateCol, descCol, amountCol, typeCol, categoryCol, debitCol, creditCol, currencyCol);
        var preview = _smartImportService.BuildSmartPreview(_table, mapping, _existing, _customRules);
        var numberFormat = CsvStatementParser.DetectNumberFormatHint(_table.Rows, mapping);
        DetectedFormatText.Text = $"Ayırıcı: '{(_table.Delimiter == '\t' ? "Tab" : _table.Delimiter)}' · {numberFormat}";

        _previewRows = preview.Rows.Select(ToVm).ToList();
        PreviewGrid.ItemsSource = _previewRows;
        EmptyStateText.Visibility = _previewRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = $"{preview.ReadyCount} hazır · {preview.DuplicateCount} olası mükerrer · {preview.InvalidCount} hatalı";
        ExcludeDuplicatesButton.IsEnabled = preview.DuplicateCount > 0;
        ImportButton.IsEnabled = _previewRows.Any(r => r.IsSelected);
    }

    private ImportPreviewRowVm ToVm(TransactionImportRow row)
    {
        var (bg, fg, label) = row.Status switch
        {
            ImportRowStatus.Ready => (new SolidColorBrush(Color.FromRgb(18, 52, 44)), new SolidColorBrush(Color.FromRgb(34, 217, 155)), "Hazır"),
            ImportRowStatus.Duplicate => (new SolidColorBrush(Color.FromRgb(64, 46, 16)), new SolidColorBrush(Color.FromRgb(250, 204, 21)), "Olası Mükerrer"),
            _ => (new SolidColorBrush(Color.FromRgb(58, 25, 43)), new SolidColorBrush(Color.FromRgb(240, 74, 115)), "Hatalı")
        };

        return new ImportPreviewRowVm(row, bg, fg, label);
    }

    private void ExcludeDuplicates_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _previewRows.Where(r => r.Source.Status == ImportRowStatus.Duplicate))
        {
            row.IsSelected = false;
        }
        PreviewGrid.Items.Refresh();
        ImportButton.IsEnabled = _previewRows.Any(r => r.IsSelected);
        SummaryText.Text = $"{_previewRows.Count(r => r.Source.Status == ImportRowStatus.Ready && r.IsSelected)} seçili · {_previewRows.Count(r => r.Source.Status == ImportRowStatus.Duplicate)} mükerrer hariç tutuldu";
    }

    private void SelectFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Banka ekstresi CSV dosyası seç",
            Filter = "CSV / Metin Dosyaları (*.csv;*.txt)|*.csv;*.txt|Tüm Dosyalar (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var content = SmartCsvImportService.ReadFileSmartEncoding(dialog.FileName);
            LoadCsvContent(content, dialog.FileName);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"CSV dosyası okunamadı.\n\n{ex.Message}",
                "CSV İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Mapping_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_mappingReady)
            RebuildPreview();
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        var keyword = (RuleKeywordBox.Text ?? string.Empty).Trim();
        var category = (RuleCategoryBox.Text ?? string.Empty).Trim();
        try
        {
            _ruleStore.AddRule(new CategoryRuleInput(keyword, category));
            _customRules = _ruleStore.LoadCustomRules().ToList();
            RuleKeywordBox.Text = string.Empty;
            RuleCategoryBox.Text = string.Empty;
            RuleInfoText.Text = $"'{keyword}' → '{category}' eklendi ({_customRules.Count} özel kural)";
            if (_table is not null)
                RebuildPreview();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Kural eklenemedi.\n\n{ex.Message}",
                "Kategori Kuralı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal int ExecuteImport()
    {
        var accountId = (AccountBox.SelectedItem as AccountOption)?.AccountId;
        var selected = _previewRows
            .Where(r => r.IsSelected && r.Source.Status == ImportRowStatus.Ready)
            .Select(r => r.Source with { Category = string.IsNullOrWhiteSpace(r.Category) ? r.Source.Category : r.Category.Trim() })
            .ToList();

        ImportedCount = _smartImportService.CommitSelectedRows(_database, _workspaceId, selected, accountId);
        return ImportedCount;
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var count = ExecuteImport();
            if (count == 0)
            {
                ThemedMessageDialog.Show(this, "İçe aktarılacak seçili hazır satır bulunmuyor.",
                    "CSV İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"İşlemler içe aktarılamadı.\n\n{ex.Message}",
                "CSV İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private sealed record AccountOption(int? AccountId, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record ColumnOption(int? Index, string Label)
    {
        public override string ToString() => Label;
    }

    internal sealed class ImportPreviewRowVm(
        TransactionImportRow source,
        Brush statusBackground,
        Brush statusForeground,
        string statusLabel)
    {
        public TransactionImportRow Source { get; } = source;
        public bool IsSelected { get; set; } = source.SelectedByDefault;
        public string DateDisplay => Source.Date?.ToString("dd.MM.yyyy", Tr) ?? "—";
        public string Type => Source.Type;
        public string Description => Source.Description;
        public string Category { get; set; } = source.Category;
        public string CurrencyCode => Source.CurrencyCode;
        public string AmountDisplay => Source.Amount > 0m ? Source.Amount.ToString("N2", Tr) + $" {Source.CurrencyCode}" : "—";
        public string StatusLabel { get; } = statusLabel;
        public string? Reason => Source.DuplicateHash is null ? Source.Reason : $"{Source.Reason} [Hash: {Source.DuplicateHash}]";
        public Brush StatusBackground { get; } = statusBackground;
        public Brush StatusForeground { get; } = statusForeground;
    }
}
