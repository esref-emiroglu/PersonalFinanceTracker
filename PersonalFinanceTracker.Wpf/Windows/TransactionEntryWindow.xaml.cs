using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PersonalFinanceTracker.Wpf;

public partial class TransactionEntryWindow : Window
{
    private string selectedType = "Gelir";
    private readonly int editingId;
    private readonly Func<string, string>? _resolveStoredAttachmentPath;
    private readonly PdfReceiptParserService _pdfParser;
    private readonly IReadOnlyList<CategoryRule> _customRules;
    private readonly List<AttachmentItemVm> _attachments = [];
    private readonly List<int> _removedAttachmentIds = [];
    private readonly List<SplitLineVm> _splitLines = [];
    private static readonly System.Globalization.CultureInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    internal FinanceTransaction? Result { get; private set; }
    internal IReadOnlyList<string> EnteredTags { get; private set; } = [];
    internal IReadOnlyList<TransactionSplitInput> EnteredSplits { get; private set; } = [];
    internal IReadOnlyList<string> PendingAttachmentPaths => _attachments
        .Where(a => a.PendingSourcePath is not null)
        .Select(a => a.PendingSourcePath!)
        .ToList();
    internal IReadOnlyList<int> RemovedAttachmentIds => _removedAttachmentIds;

    internal TransactionEntryWindow(
        IEnumerable<string> categories,
        FinanceTransaction? existing = null,
        IEnumerable<FinancialAccount>? accounts = null,
        IEnumerable<string>? existingTags = null,
        IEnumerable<TransactionAttachment>? existingAttachments = null,
        Func<string, string>? resolveStoredAttachmentPath = null,
        IEnumerable<TransactionSplitItem>? existingSplits = null,
        PdfReceiptParserService? pdfParser = null,
        IReadOnlyList<CategoryRule>? customRules = null)
    {
        InitializeComponent();
        editingId = existing?.Id ?? 0;
        _resolveStoredAttachmentPath = resolveStoredAttachmentPath;
        _pdfParser = pdfParser ?? new PdfReceiptParserService();
        _customRules = customRules ?? [];
        DateBox.SelectedDate = existing?.Date ?? DateTime.Today;
        var availableCategories = categories.ToList();
        if (existing is not null) availableCategories.Add(existing.Category);
        foreach (var category in availableCategories.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().OrderBy(value => value))
        {
            CategoryBox.Items.Add(category);
            SplitCategoryBox.Items.Add(category);
        }
        CategoryBox.Text = existing?.Category ?? "Diğer";
        SplitCategoryBox.Text = existing?.Category ?? "Market";
        var accountList = (accounts ?? []).Where(a => a.CurrencyCode == "TRY" && (!a.IsArchived || a.Id == existing?.AccountId)).ToList();
        if (accountList.Count > 0 || existing?.AccountId is not null)
        {
            AccountLabel.Visibility = AccountBox.Visibility = Visibility.Visible;
            AccountBox.Items.Add("Hesap seçilmedi");
            foreach (var account in accountList) AccountBox.Items.Add(account);
            AccountBox.DisplayMemberPath = "Name";
            AccountBox.SelectedIndex = 0;
            if (existing?.AccountId is int accountId)
                for (var i = 1; i < AccountBox.Items.Count; i++)
                    if (AccountBox.Items[i] is FinancialAccount account && account.Id == accountId) AccountBox.SelectedIndex = i;
        }
        if (existing is not null)
        {
            Title = "İşlemi Düzenle";
            DialogTitle.Text = "İşlemi düzenle";
            DialogSubtitle.Text = "Kayıt bilgilerini güncelleyin";
            SaveButton.Content = "Değişiklikleri Kaydet";
            AmountBox.Text = existing.Amount.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
            DescriptionBox.Text = existing.Description;
        }
        SetType(existing?.Type ?? "Gelir");

        if (existingTags is not null)
            TagsBox.Text = string.Join(", ", existingTags);
        if (existingAttachments is not null)
        {
            foreach (var att in existingAttachments)
            {
                _attachments.Add(new AttachmentItemVm(
                    att.Id,
                    att.OriginalFileName,
                    $"{Math.Max(1, att.FileSizeBytes / 1024)} KB · {att.CreatedAtUtc.ToLocalTime():dd.MM.yyyy}",
                    att.StoredFileName,
                    null));
            }
        }
        RefreshAttachmentsList();

        if (existingSplits is not null)
        {
            foreach (var split in existingSplits)
                _splitLines.Add(new SplitLineVm(split.Category, split.Amount, split.Amount.ToString("C2", Tr)));
        }
        if (_splitLines.Count > 0)
        {
            SplitEnabledCheckBox.IsChecked = true;
            SplitSectionCard.Visibility = Visibility.Visible;
        }
        RefreshSplitsList();

        var workArea = SystemParameters.WorkArea;
        MinHeight = Math.Min(440, Math.Max(360, workArea.Height - 40));
        MinWidth = Math.Min(460, Math.Max(360, workArea.Width - 40));
        MaxHeight = Math.Max(MinHeight, workArea.Height - 40);
        MaxWidth = Math.Max(MinWidth, Math.Min(540, workArea.Width - 40));
        Width = Math.Min(Width, MaxWidth);
    }

    private void Income_Click(object sender, RoutedEventArgs e) => SetType("Gelir");
    private void Expense_Click(object sender, RoutedEventArgs e) => SetType("Gider");

    private void SetType(string type)
    {
        selectedType = type;
        bool income = type == "Gelir";
        var inactiveBg = (Brush)FindResource("Theme.ButtonBg");
        var inactiveBorder = (Brush)FindResource("Theme.Border");
        var inactiveFg = (Brush)FindResource("Theme.TextSecondary");
        IncomeButton.Background = income ? (Brush)FindResource("Theme.IncomeSurface") : inactiveBg;
        IncomeButton.BorderBrush = income ? (Brush)FindResource("Theme.Income") : inactiveBorder;
        IncomeButton.Foreground = income ? (Brush)FindResource("Theme.Income") : inactiveFg;
        ExpenseButton.Background = !income ? (Brush)FindResource("Theme.ExpenseSurface") : inactiveBg;
        ExpenseButton.BorderBrush = !income ? (Brush)FindResource("Theme.Expense") : inactiveBorder;
        ExpenseButton.Foreground = !income ? (Brush)FindResource("Theme.Expense") : inactiveFg;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TurkishAmountParser.TryParse(AmountBox.Text, out var amount) || amount <= 0)
        {
            Warn("Sıfırdan büyük geçerli bir tutar girin. Örnek: 1250,50");
            AmountBox.Focus();
            return;
        }

        var description = DescriptionBox.Text.Trim();
        if (description.Length == 0)
        {
            Warn("Açıklama boş bırakılamaz.");
            DescriptionBox.Focus();
            return;
        }

        var category = CategoryBox.Text.Trim();
        if (category.Length == 0)
        {
            Warn("Kategori seçin veya yazın.");
            CategoryBox.Focus();
            return;
        }

        if (!DateBox.SelectedDate.HasValue)
        {
            Warn("Geçerli bir işlem tarihi seçin.");
            DateBox.Focus();
            return;
        }

        try
        {
            EnteredTags = TransactionTagStore.ParseTagInput(TagsBox.Text);
        }
        catch (ArgumentException ex)
        {
            Warn(ex.Message);
            TagsBox.Focus();
            return;
        }

        if (SplitEnabledCheckBox.IsChecked == true && _splitLines.Count > 0)
        {
            var splitSum = Math.Round(_splitLines.Sum(s => s.Amount), 2, MidpointRounding.AwayFromZero);
            var targetTotal = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            if (splitSum != targetTotal)
            {
                Warn($"Bölünmüş kategori satırlarının toplamı ({splitSum:N2} TL) işlem tutarına ({targetTotal:N2} TL) eşit olmalıdır.");
                SplitAmountBox.Focus();
                return;
            }
            EnteredSplits = _splitLines.Select(s => new TransactionSplitInput(s.Category, s.Amount)).ToList();
        }
        else
        {
            EnteredSplits = [];
        }

        var selectedAccountId = AccountBox.SelectedItem is FinancialAccount selectedAccount ? selectedAccount.Id : (int?)null;
        Result = new FinanceTransaction(editingId, selectedType, description, amount, category, DateBox.SelectedDate.Value.Date, selectedAccountId);
        DialogResult = true;
    }

    private void ScanPdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "e-Fatura veya Banka Dekontu PDF Seç",
            Filter = "PDF Belgeleri (*.pdf)|*.pdf|Tüm Dosyalar (*.*)|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var draft = ApplyScannedPdf(dialog.FileName);
        if (!draft.Success)
            Warn(draft.StatusMessage);
    }

    internal ParsedReceiptDraft ApplyScannedPdf(string pdfPath)
    {
        var draft = _pdfParser.ParseFile(pdfPath, _customRules);
        PdfScanStatusText.Visibility = Visibility.Visible;
        PdfScanStatusText.Text = draft.StatusMessage;

        if (!draft.Success)
        {
            PdfScanStatusText.Foreground = (Brush)FindResource("Theme.Expense");
            return draft;
        }

        PdfScanStatusText.Foreground = (Brush)FindResource("Theme.Income");
        SetType(string.Equals(draft.SuggestedTransactionType, "Gelir", StringComparison.OrdinalIgnoreCase)
            ? "Gelir"
            : "Gider");

        if (draft.Amount is > 0m)
            AmountBox.Text = draft.Amount.Value.ToString("N2", Tr);

        if (draft.Date is DateTime parsedDate)
            DateBox.SelectedDate = parsedDate.Date;

        if (!string.IsNullOrWhiteSpace(draft.Description))
            DescriptionBox.Text = draft.Description;

        if (!string.IsNullOrWhiteSpace(draft.SuggestedCategory))
        {
            var hasCategory = CategoryBox.Items
                .OfType<object>()
                .Any(x => string.Equals(x?.ToString(), draft.SuggestedCategory, StringComparison.OrdinalIgnoreCase));
            if (!hasCategory)
                CategoryBox.Items.Add(draft.SuggestedCategory);
            CategoryBox.Text = draft.SuggestedCategory;
        }

        if (draft.SuggestedTags.Count > 0)
        {
            var mergedTags = TagsBox.Text
                .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(t => t.StartsWith('#') ? t : "#" + t)
                .ToList();
            foreach (var tag in draft.SuggestedTags)
            {
                var normalized = tag.StartsWith('#') ? tag : "#" + tag;
                if (!mergedTags.Any(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)))
                    mergedTags.Add(normalized);
            }
            TagsBox.Text = string.Join(", ", mergedTags);
        }

        TryQueuePendingAttachment(pdfPath, warnUser: false);
        RefreshAttachmentsList();
        return draft;
    }

    private void AttachFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Fiş veya Fatura Belgesi Seç",
            Filter = "Desteklenen Belgeler (*.pdf;*.png;*.jpg;*.jpeg)|*.pdf;*.png;*.jpg;*.jpeg|Tüm Dosyalar (*.*)|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        foreach (var file in dialog.FileNames)
            TryQueuePendingAttachment(file, warnUser: true);

        RefreshAttachmentsList();
    }

    private void TryQueuePendingAttachment(string file, bool warnUser)
    {
        if (!AttachmentService.IsSupportedExtension(file))
        {
            if (warnUser)
                Warn($"'{Path.GetFileName(file)}' desteklenmiyor. Yalnızca PDF, PNG veya JPG/JPEG dosyaları eklenebilir.");
            return;
        }

        var info = new FileInfo(file);
        if (!info.Exists || info.Length <= 0 || info.Length > AttachmentService.MaxFileSizeBytes)
        {
            if (warnUser)
                Warn($"'{Path.GetFileName(file)}' boş veya 15 MB sınırını aşıyor.");
            return;
        }

        if (_attachments.Any(a => string.Equals(a.PendingSourcePath, file, StringComparison.OrdinalIgnoreCase)))
            return;

        _attachments.Add(new AttachmentItemVm(
            null,
            info.Name,
            $"{Math.Max(1, info.Length / 1024)} KB · Kaydedilince eklenecek",
            null,
            file));
    }

    private void OpenAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AttachmentItemVm item })
            return;

        try
        {
            var path = item.PendingSourcePath
                ?? (item.StoredFileName is not null && _resolveStoredAttachmentPath is not null
                    ? _resolveStoredAttachmentPath(item.StoredFileName)
                    : null);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                Warn("Belge dosyası disk üzerinde bulunamadı.");
                return;
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn($"Belge açılamadı: {ex.Message}");
        }
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AttachmentItemVm item })
            return;

        if (item.ExistingAttachmentId is { } attId && !_removedAttachmentIds.Contains(attId))
            _removedAttachmentIds.Add(attId);

        _attachments.Remove(item);
        RefreshAttachmentsList();
    }

    private void RefreshAttachmentsList()
    {
        AttachmentsList.ItemsSource = null;
        AttachmentsList.ItemsSource = _attachments;
        NoAttachmentsText.Visibility = _attachments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record AttachmentItemVm(
        int? ExistingAttachmentId,
        string FileName,
        string Detail,
        string? StoredFileName,
        string? PendingSourcePath);

    private sealed record SplitLineVm(string Category, decimal Amount, string AmountDisplay);

    private void AmountBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (IsInitialized)
            RefreshSplitsList();
    }

    private void SplitEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        SplitSectionCard.Visibility = SplitEnabledCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RefreshSplitsList();
    }

    private void AddSplitLine_Click(object sender, RoutedEventArgs e)
    {
        var category = SplitCategoryBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(category))
        {
            Warn("Alt satır kategorisi boş olamaz.");
            SplitCategoryBox.Focus();
            return;
        }

        if (!TurkishAmountParser.TryParse(SplitAmountBox.Text, out var lineAmount) || lineAmount <= 0m)
        {
            Warn("Alt satır için sıfırdan büyük tutar girin.");
            SplitAmountBox.Focus();
            return;
        }

        var rounded = Math.Round(lineAmount, 2, MidpointRounding.AwayFromZero);
        _splitLines.Add(new SplitLineVm(category, rounded, rounded.ToString("C2", Tr)));
        SplitAmountBox.Clear();
        RefreshSplitsList();
    }

    private void RemoveSplitLine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SplitLineVm line }) return;
        _splitLines.Remove(line);
        RefreshSplitsList();
    }

    private void RefreshSplitsList()
    {
        SplitsList.ItemsSource = null;
        SplitsList.ItemsSource = _splitLines;
        var sum = Math.Round(_splitLines.Sum(s => s.Amount), 2, MidpointRounding.AwayFromZero);
        if (TurkishAmountParser.TryParse(AmountBox.Text, out var total) && total > 0m)
        {
            var diff = Math.Round(total - sum, 2, MidpointRounding.AwayFromZero);
            SplitBalanceText.Text = diff == 0m
                ? $"Toplam dağılım tamamlandı ({sum:C2})."
                : diff > 0m
                    ? $"Dağıtılan: {sum:C2} · Kalan tutar: {diff:C2}"
                    : $"Dağıtılan: {sum:C2} · Fazla tutar: {Math.Abs(diff):C2}";
            SplitBalanceText.Foreground = (Brush)FindResource(diff == 0m ? "Theme.Income" : diff > 0m ? "Theme.TextSecondary" : "Theme.Expense");
        }
        else
        {
            SplitBalanceText.Text = $"Dağıtılan tutar: {sum:C2}";
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Warn(string message) => MessageBox.Show(this, message, "Bilgileri kontrol edin", MessageBoxButton.OK, MessageBoxImage.Warning);
}
