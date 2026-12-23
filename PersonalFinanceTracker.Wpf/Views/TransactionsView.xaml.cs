using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PersonalFinanceTracker.Core.Infrastructure;
using System.Windows.Threading;

namespace PersonalFinanceTracker.Wpf;
public partial class TransactionsView : UserControl
{
    private const double HorizontalScrollThreshold = 780;
    private readonly IFinanceServices _services;
    private readonly TransactionsViewModel _viewModel;
    private readonly WorkspaceContext _workspaceContext;
    private readonly FinanceDatabase _database;
    private readonly DispatcherTimer _searchDebounceTimer;
    private bool _suppressFilterEvents;
    private int _lastPdfImportYear = DateTime.Today.Year;
    private int _lastPdfImportMonth = DateTime.Today.Month;
    public event Action? RecordsChanged;

    public TransactionsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal TransactionsView(WorkspaceContext workspaceContext, FinanceDatabase? database = null)
        : this(FinanceServiceContainer.CreateForDatabase(database ?? FinanceDatabase.ForApplication(), workspaceContext)) { }

    internal TransactionsView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _database = _services.Database;
        _workspaceContext = _services.WorkspaceContext;
        _viewModel = _services.GetRequiredService<TransactionsViewModel>();
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchDebounceTimer.Tick += SearchDebounceTimer_Tick;
        DataContext = _viewModel;
        InitializeComponent();
        Loaded += TransactionsView_Loaded;
        Unloaded += TransactionsView_Unloaded;
        LoadRecords();
    }

    private void OnViewModelRecordsChanged() => RecordsChanged?.Invoke();

    private void TransactionsView_Loaded(object sender, RoutedEventArgs e)
    {
        var pending = _services.NavigationContext.ConsumePendingTransactionFilter();
        if (pending is not null)
            ApplyFilterRequest(pending);
    }

    private void TransactionsView_Unloaded(object sender, RoutedEventArgs e)
        => _searchDebounceTimer.Stop();

    private void SearchDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _searchDebounceTimer.Stop();
        if (!_suppressFilterEvents)
            ApplyFilter();
    }

    internal void DetachEvents()
    {
        _viewModel.RecordsChanged -= OnViewModelRecordsChanged;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Tick -= SearchDebounceTimer_Tick;
        Loaded -= TransactionsView_Loaded;
        Unloaded -= TransactionsView_Unloaded;
    }

    public void Refresh() => LoadRecords();

    private void LoadRecords()
    {
        _viewModel.Refresh();
        SyncCategories();
        SyncTags();

        var pending = _services.NavigationContext.ConsumePendingTransactionFilter();
        if (pending is not null)
        {
            ApplyFilterRequestInternal(pending);
            return;
        }

        SyncFromViewModel();
    }

    internal void ApplyFilterRequest(TransactionFilterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_viewModel.AllTransactions.Count == 0 && _viewModel.LoadErrorMessage is null)
            _viewModel.Refresh();
        SyncCategories();
        SyncTags();
        ApplyFilterRequestInternal(request);
    }

    private void ApplyFilterRequestInternal(TransactionFilterRequest request)
    {
        _viewModel.ApplyFilterRequest(request);
        _suppressFilterEvents = true;
        try
        {
            TypeFilter.SelectedItem = TypeFilter.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Content?.ToString(), _viewModel.SelectedType ?? "Tüm türler", StringComparison.OrdinalIgnoreCase))
                ?? TypeFilter.Items.OfType<ComboBoxItem>().FirstOrDefault();

            CategoryFilter.SelectedItem = CategoryFilter.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Content?.ToString(), _viewModel.SelectedCategory ?? "Tüm kategoriler", StringComparison.OrdinalIgnoreCase))
                ?? CategoryFilter.Items.OfType<ComboBoxItem>().FirstOrDefault();

            if (TagFilter is not null)
            {
                TagFilter.SelectedItem = TagFilter.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals(i.Content?.ToString(), _viewModel.SelectedTag ?? "Tüm etiketler", StringComparison.OrdinalIgnoreCase))
                    ?? TagFilter.Items.OfType<ComboBoxItem>().FirstOrDefault();
            }

            SearchBox.Text = _viewModel.SearchQuery;
            FromDate.SelectedDate = _viewModel.FromDate;
            ToDate.SelectedDate = _viewModel.ToDate;
            ResetPresetHighlights();
        }
        finally
        {
            _suppressFilterEvents = false;
        }

        SyncFromViewModel();
    }

    internal void SelectTagFilter(string tag)
    {
        LoadRecords();
        var normalized = tag.Trim();
        var match = TagFilter.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Content?.ToString(), normalized, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            TagFilter.SelectedItem = match;
            ApplyFilter();
        }
        else
        {
            SearchBox.Text = normalized;
            ApplyFilter();
        }
    }

    private void SyncTags()
    {
        if (TagFilter is null) return;
        var previousTag = (TagFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        while (TagFilter.Items.Count > 1)
            TagFilter.Items.RemoveAt(1);
        foreach (var tag in _viewModel.AvailableTags)
            TagFilter.Items.Add(new ComboBoxItem { Content = tag });

        if (!string.IsNullOrWhiteSpace(previousTag))
        {
            var match = TagFilter.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Content?.ToString(), previousTag, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                TagFilter.SelectedItem = match;
        }
    }

    private void SyncCategories()
    {
        var previousCategory = (CategoryFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        while (CategoryFilter.Items.Count > 1)
            CategoryFilter.Items.RemoveAt(1);
        foreach (var category in _viewModel.AvailableCategories)
            CategoryFilter.Items.Add(new ComboBoxItem { Content = category });

        if (!string.IsNullOrWhiteSpace(previousCategory))
        {
            var match = CategoryFilter.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Content?.ToString(), previousCategory, StringComparison.Ordinal));
            if (match is not null)
                CategoryFilter.SelectedItem = match;
        }

        if (BulkCategoryCombo is not null)
        {
            var prevText = BulkCategoryCombo.Text;
            BulkCategoryCombo.ItemsSource = _viewModel.AvailableCategories;
            if (!string.IsNullOrWhiteSpace(prevText))
                BulkCategoryCombo.Text = prevText;
        }
    }

    private void SyncFromViewModel()
    {
        if (TransactionsGrid is null) return;
        if (_viewModel.LoadErrorMessage is not null)
        {
            TransactionsGrid.ItemsSource = null;
            CountLabel.Text = "0 işlem";
            FilteredIncomeText.Text = FormatSummaryMoney(0m);
            FilteredExpenseText.Text = FormatSummaryMoney(0m);
            FilteredNetText.Text = FormatSummaryMoney(0m);
            FilteredNetText.Foreground = (Brush)FindResource("Theme.TextPrimary");
            if (EmptyMessageTitle is not null)
                EmptyMessageTitle.Text = _viewModel.LoadErrorMessage;
            EmptyMessage.Visibility = Visibility.Visible;
            UpdateBulkActionsBar();
            return;
        }

        TransactionsGrid.ItemsSource = _viewModel.FilteredTransactions;
        var hasRows = _viewModel.FilteredCount > 0;
        TransactionsGrid.Visibility = hasRows ? Visibility.Visible : Visibility.Collapsed;
        EmptyMessage.Visibility = hasRows ? Visibility.Collapsed : Visibility.Visible;
        if (!hasRows)
        {
            if (_viewModel.AllTransactions.Count == 0)
            {
                EmptyMessageTitle.Text = "Bu çalışma alanında henüz işlem kaydı bulunmuyor.";
                if (EmptyActionButton is not null) EmptyActionButton.Content = "+ Yeni İşlem Ekle";
            }
            else
            {
                EmptyMessageTitle.Text = "Seçili filtrelere uygun işlem bulunamadı.";
                if (EmptyActionButton is not null) EmptyActionButton.Content = "Filtreleri Temizle";
            }
        }
        CountLabel.Text = $"{_viewModel.FilteredCount:N0} işlem";

        var filteredIncome = _viewModel.FilteredTransactions
            .Where(t => string.Equals(t.Type, "Gelir", StringComparison.Ordinal))
            .Sum(t => t.Amount);
        var filteredExpense = _viewModel.FilteredTransactions
            .Where(t => string.Equals(t.Type, "Gider", StringComparison.Ordinal))
            .Sum(t => t.Amount);
        var filteredNet = filteredIncome - filteredExpense;

        FilteredIncomeText.Text = FormatSummaryMoney(filteredIncome);
        FilteredExpenseText.Text = FormatSummaryMoney(filteredExpense);
        FilteredNetText.Text = FormatSummaryMoney(filteredNet);
        FilteredNetText.Foreground = filteredNet >= 0m
            ? (Brush)FindResource(filteredNet == 0m ? "Theme.TextPrimary" : "Theme.Income")
            : (Brush)FindResource("Theme.Expense");

        UpdateBulkActionsBar();

        string FormatSummaryMoney(decimal amount) => _services.AppSecurityService.IsPrivacyModeEnabled
            ? _services.AppSecurityService.FormatMoney(amount, "TRY")
            : amount.ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressFilterEvents) return;
        ApplyFilter();
    }
    private void TransactionsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var visibility = TransactionsGrid.ActualWidth < HorizontalScrollThreshold
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
        ScrollViewer.SetHorizontalScrollBarVisibility(TransactionsGrid, visibility);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressFilterEvents && TransactionsGrid is not null)
        {
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }
    }

    private void ApplyFilter()
    {
        if (TransactionsGrid is null) return;
        _viewModel.SelectedType = (TypeFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        _viewModel.SelectedCategory = (CategoryFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (TagFilter is not null)
            _viewModel.SelectedTag = (TagFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        _viewModel.SearchQuery = SearchBox.Text ?? string.Empty;
        _viewModel.FromDate = FromDate.SelectedDate?.Date;
        _viewModel.ToDate = ToDate.SelectedDate?.Date;
        SyncFromViewModel();
    }

    private void ImportPdfStatement_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new PdfStatementImportWindow(_services)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true) return;
            _services.DataVersion.MarkDirty("pdf-statement-import");
            LoadRecords();
            RecordsChanged?.Invoke();
            if (dialog.ImportedCount > 0)
            {
                ShowPdfImportBanner(
                    dialog.ImportedCount,
                    dialog.ImportedPeriodYear ?? DateTime.Today.Year,
                    dialog.ImportedPeriodMonth ?? DateTime.Today.Month);
            }
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"PDF ekstre içe aktarma penceresi açılamadı.\n\n{ex.Message}",
                "PDF Ekstre İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal void ShowPdfImportBanner(int importedCount, int year, int month)
    {
        if (importedCount <= 0 || month is < 1 or > 12) return;
        _lastPdfImportYear = year;
        _lastPdfImportMonth = month;

        var culture = LocalizationManager.CurrentLanguageCode.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? System.Globalization.CultureInfo.GetCultureInfo("en-US")
            : System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        var periodLabel = new DateTime(year, month, 1).ToString("MMMM yyyy", culture);
        var format = LocalizationManager.GetString(
            "Str.Transactions.PdfImportBannerFormat",
            "{0} işlem PDF hesap özetinden içe aktarıldı ({1}).");
        PdfImportBannerText.Text = string.Format(culture, format, importedCount, periodLabel);
        PdfImportSuccessBanner.Visibility = Visibility.Visible;
    }

    private void ViewMonthlySummaryBanner_Click(object sender, RoutedEventArgs e)
    {
        PdfImportSuccessBanner.Visibility = Visibility.Collapsed;
        _services.NavigationContext.RequestMonthlySummary(_lastPdfImportYear, _lastPdfImportMonth);
    }

    private void DismissPdfImportBanner_Click(object sender, RoutedEventArgs e)
        => PdfImportSuccessBanner.Visibility = Visibility.Collapsed;

    private void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new TransactionImportWindow(_services)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true) return;
            LoadRecords();
            RecordsChanged?.Invoke();
            if (dialog.ImportedCount > 0)
            {
                ThemedMessageDialog.Show(Window.GetWindow(this), $"{dialog.ImportedCount:N0} işlem başarıyla içe aktarıldı.",
                    "CSV İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"CSV içe aktarma penceresi açılamadı.\n\n{ex.Message}",
                "CSV İçe Aktar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.FilteredCount == 0)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), "Dışa aktarılacak işlem bulunmuyor. Önce filtreleri kontrol edin.", "CSV dışa aktarma", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "İşlemleri CSV olarak dışa aktar",
            Filter = "CSV dosyası (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = $"islemler-{DateTime.Today:yyyy-MM-dd}.csv",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            var exportedCount = _viewModel.FilteredCount;
            _viewModel.ExportFilteredToCsv(dialog.FileName);
            ThemedMessageDialog.Show(Window.GetWindow(this), $"{exportedCount:N0} işlem CSV dosyasına aktarıldı.", "Dışa aktarma tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"CSV dosyası oluşturulamadı.\n\n{ex.Message}", "Dışa aktarma başarısız", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.AllTransactions.Count == 0)
            NewTransaction_Click(sender, e);
        else
            AllTime_Click(sender, e);
    }

    private void ThisMonth_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SelectThisMonthCommand.Execute(null);
        FromDate.SelectedDate = _viewModel.FromDate;
        ToDate.SelectedDate = _viewModel.ToDate;
        SetActive(ThisMonthButton);
        SyncFromViewModel();
    }
    private void LastMonth_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SelectLastMonthCommand.Execute(null);
        FromDate.SelectedDate = _viewModel.FromDate;
        ToDate.SelectedDate = _viewModel.ToDate;
        SetActive(LastMonthButton);
        SyncFromViewModel();
    }
    private void AllTime_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SelectAllTimeCommand.Execute(null);
        FromDate.SelectedDate = null;
        ToDate.SelectedDate = null;
        TypeFilter.SelectedIndex = 0;
        CategoryFilter.SelectedIndex = 0;
        if (TagFilter is not null) TagFilter.SelectedIndex = 0;
        SearchBox.Clear();
        SetActive(AllTimeButton);
        SyncFromViewModel();
    }
    private void SetActive(Button active)
    {
        var activeBg = (Brush)FindResource("Theme.SelectedSurface");
        var idleBg = (Brush)FindResource("Theme.ButtonBg");
        var activeFg = (Brush)FindResource("Theme.TextPrimary");
        var idleFg = (Brush)FindResource("Theme.TextSecondary");
        var activeBorder = (Brush)FindResource("Theme.AccentPrimary");
        var idleBorder = (Brush)FindResource("Theme.ButtonBorder");

        foreach (var b in new[] { ThisMonthButton, LastMonthButton, AllTimeButton })
        {
            b.Background = b == active ? activeBg : idleBg;
            b.Foreground = b == active ? activeFg : idleFg;
            b.BorderBrush = b == active ? activeBorder : idleBorder;
        }
    }

    private void ResetPresetHighlights()
    {
        var idleBg = (Brush)FindResource("Theme.ButtonBg");
        var idleFg = (Brush)FindResource("Theme.TextSecondary");
        var idleBorder = (Brush)FindResource("Theme.ButtonBorder");
        foreach (var b in new[] { ThisMonthButton, LastMonthButton, AllTimeButton })
        {
            b.Background = idleBg;
            b.Foreground = idleFg;
            b.BorderBrush = idleBorder;
        }
    }

    private void TransactionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => UpdateBulkActionsBar();

    private void UpdateBulkActionsBar()
    {
        if (BulkActionsBar is null || TransactionsGrid is null) return;
        var count = TransactionsGrid.SelectedItems.Count;
        BulkActionsBar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (BulkSelectedCountText is not null)
            BulkSelectedCountText.Text = $"{count:N0} işlem seçili";
    }

    private List<int> GetSelectedTransactionIds()
        => TransactionsGrid.SelectedItems
            .OfType<FinanceTransaction>()
            .Select(x => x.Id)
            .Distinct()
            .ToList();

    private void BulkAssignCategory_Click(object sender, RoutedEventArgs e)
    {
        var ids = GetSelectedTransactionIds();
        if (ids.Count == 0) return;

        var category = (BulkCategoryCombo.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(category))
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), "Lütfen atanacak kategori adını seçin veya yazın.",
                "Toplu Kategori Atama", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var updated = _viewModel.BulkAssignCategory(ids, category);
            SyncCategories();
            SyncFromViewModel();
            ThemedMessageDialog.Show(Window.GetWindow(this), $"{updated:N0} işlemin kategorisi '{category}' olarak güncellendi.",
                "Toplu Kategori Atama", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Toplu kategori ataması başarısız.\n\n{ex.Message}",
                "Toplu Kategori Atama", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BulkAddTags_Click(object sender, RoutedEventArgs e)
    {
        var ids = GetSelectedTransactionIds();
        if (ids.Count == 0) return;

        var rawTags = BulkTagsBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(rawTags))
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), "Lütfen eklenecek en az bir #etiket girin.",
                "Toplu Etiket Ekleme", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var tags = TransactionTagStore.ParseTagInput(rawTags);
            if (tags.Count == 0)
                throw new ArgumentException("Geçerli bir etiket bulunamadı.");
            var updated = _viewModel.BulkAddTags(ids, tags);
            BulkTagsBox.Clear();
            SyncTags();
            SyncFromViewModel();
            ThemedMessageDialog.Show(Window.GetWindow(this), $"{updated:N0} işleme etiket(ler) eklendi ({string.Join(" ", tags)}).",
                "Toplu Etiket Ekleme", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Toplu etiket ekleme başarısız.\n\n{ex.Message}",
                "Toplu Etiket Ekleme", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BulkDelete_Click(object sender, RoutedEventArgs e)
    {
        var ids = GetSelectedTransactionIds();
        if (ids.Count == 0) return;

        var owner = Window.GetWindow(this);
        var confirm = ThemedMessageDialog.Show(
            owner,
            $"Seçili {ids.Count:N0} işlem kalıcı olarak silinecek (bağlı etiket, bölünmüş satır ve ek belgeler de temizlenir).\n\nDevam etmeden önce otomatik güvenlik yedeği alınır. Devam edilsin mi?",
            "Toplu İşlem Silme",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var deleted = _viewModel.BulkDeleteTransactions(ids);
            SyncCategories();
            SyncTags();
            SyncFromViewModel();
            ThemedMessageDialog.Show(owner, $"{deleted:N0} işlem başarıyla silindi.",
                "Toplu İşlem Silme", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(owner, $"Toplu silme tamamlanamadı.\n\n{ex.Message}",
                "Toplu İşlem Silme", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BulkClearSelection_Click(object sender, RoutedEventArgs e)
    {
        TransactionsGrid.UnselectAll();
        UpdateBulkActionsBar();
    }
    private void NewTransaction_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var customRules = _services.CreateCategoryRuleStore().LoadCustomRules();
            var dialog = new TransactionEntryWindow(
                _viewModel.AllTransactions.Select(x => x.Category),
                accounts: _viewModel.LoadEligibleAccounts(),
                pdfParser: _services.PdfReceiptParserService,
                customRules: customRules,
                historicalTransactions: _viewModel.AllTransactions,
                categorySuggestionService: _services.SmartCategorySuggestionService,
                languageCode: _services.LocalizationService.CurrentLanguageCode)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            var createdId = _viewModel.AddTransaction(dialog.Result);
            if (dialog.EnteredTags.Count > 0)
                _viewModel.SetTransactionTags(createdId, dialog.EnteredTags);
            if (dialog.EnteredSplits.Count > 0)
                _viewModel.SetTransactionSplits(createdId, dialog.EnteredSplits);
            foreach (var filePath in dialog.PendingAttachmentPaths)
                _viewModel.AttachReceipt(createdId, filePath);
            SyncCategories();
            SyncTags();
            SyncFromViewModel();
            RecordsChanged?.Invoke();
            ThemedMessageDialog.Show(Window.GetWindow(this), "İşlem başarıyla kaydedildi.", "Kayıt tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ThemedMessageDialog.Show(Window.GetWindow(this), $"İşlem penceresi açılamadı veya kayıt tamamlanamadı. Veritabanına yazma işlemi yapılmadı.\n\n{ex}", "İşlem başarısız", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void DuplicateTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FinanceTransaction transaction }) return;
        try
        {
            var copy = _viewModel.DuplicateTransaction(transaction.Id, DateTime.Today);
            SyncCategories();
            SyncTags();
            SyncFromViewModel();
            var match = _viewModel.FilteredTransactions.FirstOrDefault(t => t.Id == copy.Id);
            if (match is not null)
            {
                TransactionsGrid.SelectedItem = match;
                TransactionsGrid.ScrollIntoView(match);
            }
            RecordsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"İşlem kopyalanamadı.\n\n{ex.Message}", "İşlem Tekrarla", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void EditTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FinanceTransaction transaction }) return;
        try
        {
            var existingTags = _viewModel.LoadTransactionTags(transaction.Id);
            var existingAttachments = _viewModel.LoadTransactionAttachments(transaction.Id);
            var existingSplits = _viewModel.LoadTransactionSplits(transaction.Id);
            var dialog = new TransactionEntryWindow(
                _viewModel.AllTransactions.Select(x => x.Category),
                transaction,
                _viewModel.LoadEligibleAccounts(transaction.AccountId),
                existingTags,
                existingAttachments,
                _viewModel.ResolveAttachmentPath,
                existingSplits,
                languageCode: _services.LocalizationService.CurrentLanguageCode)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;

            _viewModel.UpdateTransaction(dialog.Result);
            _viewModel.SetTransactionTags(transaction.Id, dialog.EnteredTags);
            if (dialog.EnteredSplits.Count > 0 || existingSplits.Count > 0)
                _viewModel.SetTransactionSplits(transaction.Id, dialog.EnteredSplits);
            foreach (var removedId in dialog.RemovedAttachmentIds)
                _viewModel.RemoveAttachment(removedId);
            foreach (var filePath in dialog.PendingAttachmentPaths)
                _viewModel.AttachReceipt(transaction.Id, filePath);

            SyncCategories();
            SyncTags();
            SyncFromViewModel();
            RecordsChanged?.Invoke();
            ThemedMessageDialog.Show(Window.GetWindow(this), "İşlem başarıyla güncellendi.", "Düzenleme tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"İşlem güncellenemedi. Yedekleme tamamlanmadıysa kayıt değiştirilmemiştir.\n\n{ex.Message}", "Düzenleme başarısız", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FinanceTransaction transaction }) return;
        var owner = Window.GetWindow(this);
        var confirmation = new TransactionConfirmWindow(transaction) { Owner = owner };
        if (confirmation.ShowDialog() != true) return;

        try
        {
            _viewModel.DeleteTransaction(transaction.Id);
            SyncCategories();
            SyncTags();
            SyncFromViewModel();
            ThemedMessageDialog.Show(owner, "İşlem başarıyla silindi.", "Silme tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(owner, $"İşlem silinemedi. Yedekleme tamamlanmadıysa kayıt değiştirilmemiştir.\n\n{ex.Message}", "Silme başarısız", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}



