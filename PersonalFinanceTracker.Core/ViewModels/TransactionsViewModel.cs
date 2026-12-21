using System.IO;
using System.Windows.Input;
using PersonalFinanceTracker.Core.Infrastructure;

namespace PersonalFinanceTracker.Core;

internal enum TransactionDatePreset
{
    AllTime,
    ThisMonth,
    LastMonth,
    Custom
}

/// <summary>Headless-testable ViewModel backing the Transactions module.</summary>
internal sealed class TransactionsViewModel : ObservableObject
{
    private readonly IFinanceServices _services;

    private IReadOnlyList<FinanceTransaction> _allTransactions = [];
    private IReadOnlyList<FinanceTransaction> _filteredTransactions = [];
    private IReadOnlyList<string> _availableCategories = [];
    private IReadOnlyList<string> _availableTags = [];
    private Dictionary<int, IReadOnlyList<string>> _tagsByTransaction = new();
    private Dictionary<int, IReadOnlyList<TransactionSplitItem>> _splitsByTransaction = new();
    private Dictionary<int, int> _attachmentCountsByTransaction = new();
    private string? _selectedType;
    private string? _selectedCategory;
    private string? _selectedTag;
    private string _searchQuery = string.Empty;
    private DateTime? _fromDate;
    private DateTime? _toDate;
    private TransactionDatePreset _activePreset = TransactionDatePreset.AllTime;
    private string _statusMessage = string.Empty;
    private string? _loadErrorMessage;

    internal TransactionsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        RefreshCommand = new RelayCommand(Refresh);
        SelectThisMonthCommand = new RelayCommand(SetThisMonth);
        SelectLastMonthCommand = new RelayCommand(SetLastMonth);
        SelectAllTimeCommand = new RelayCommand(SetAllTime);
        AddTransactionCommand = new RelayCommand<FinanceTransaction>(tx =>
        {
            if (tx is not null)
                AddTransaction(tx);
        });
        UpdateTransactionCommand = new RelayCommand<FinanceTransaction>(tx =>
        {
            if (tx is not null)
                UpdateTransaction(tx);
        });
        DeleteTransactionCommand = new RelayCommand<int>(id =>
        {
            if (id > 0)
                DeleteTransaction(id);
        });
        ExportCsvCommand = new RelayCommand<string>(path =>
        {
            if (!string.IsNullOrWhiteSpace(path))
                ExportFilteredToCsv(path);
        });
        ImportCsvBatchCommand = new AsyncRelayCommand(async () =>
        {
            if (_pendingImportBatch is { } batch)
            {
                await ImportTransactionsAsync(batch);
                _pendingImportBatch = null;
            }
        });
    }

    private IReadOnlyList<FinanceTransaction>? _pendingImportBatch;

    public event Action? RecordsChanged;

    public IReadOnlyList<FinanceTransaction> AllTransactions => _allTransactions;
    public IReadOnlyList<FinanceTransaction> FilteredTransactions => _filteredTransactions;
    public IReadOnlyList<string> AvailableCategories => _availableCategories;
    public IReadOnlyList<string> AvailableTags => _availableTags;
    public IReadOnlyDictionary<int, IReadOnlyList<string>> TagsByTransaction => _tagsByTransaction;
    public IReadOnlyDictionary<int, IReadOnlyList<TransactionSplitItem>> SplitsByTransaction => _splitsByTransaction;
    public IReadOnlyDictionary<int, int> AttachmentCountsByTransaction => _attachmentCountsByTransaction;
    public int FilteredCount => _filteredTransactions.Count;
    public bool IsPrivacyModeEnabled => _services.AppSecurityService.IsPrivacyModeEnabled;

    public string? SelectedTag
    {
        get => _selectedTag;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) || value == "Tüm etiketler" ? null : value.Trim();
            if (SetProperty(ref _selectedTag, normalized))
                ApplyFilters();
        }
    }

    public string? SelectedType
    {
        get => _selectedType;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) || value == "Tüm türler" ? null : value.Trim();
            if (SetProperty(ref _selectedType, normalized))
                ApplyFilters();
        }
    }

    public string? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) || value == "Tüm kategoriler" ? null : value.Trim();
            if (SetProperty(ref _selectedCategory, normalized))
                ApplyFilters();
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _searchQuery, normalized))
                ApplyFilters();
        }
    }

    public DateTime? FromDate
    {
        get => _fromDate;
        set
        {
            if (SetProperty(ref _fromDate, value?.Date))
                ApplyFilters();
        }
    }

    public DateTime? ToDate
    {
        get => _toDate;
        set
        {
            if (SetProperty(ref _toDate, value?.Date))
                ApplyFilters();
        }
    }

    public TransactionDatePreset ActivePreset
    {
        get => _activePreset;
        private set => SetProperty(ref _activePreset, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string? LoadErrorMessage
    {
        get => _loadErrorMessage;
        private set => SetProperty(ref _loadErrorMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public ICommand SelectThisMonthCommand { get; }
    public ICommand SelectLastMonthCommand { get; }
    public ICommand SelectAllTimeCommand { get; }
    public RelayCommand<FinanceTransaction> AddTransactionCommand { get; }
    public RelayCommand<FinanceTransaction> UpdateTransactionCommand { get; }
    public RelayCommand<int> DeleteTransactionCommand { get; }
    public RelayCommand<string> ExportCsvCommand { get; }
    public AsyncRelayCommand ImportCsvBatchCommand { get; }

    public void Refresh()
    {
        LoadErrorMessage = null;
        try
        {
            _allTransactions = _services.CreateReadOnlyStore().Load().Transactions;
            var dbCategories = _allTransactions
                .Select(x => x.Category)
                .Where(x => !string.IsNullOrWhiteSpace(x));
            _availableCategories = DefaultCategoryCatalog.MergeWithCustom(
                dbCategories,
                transactionType: null,
                languageCode: _services.LocalizationService.CurrentLanguageCode).ToList();

            var tagStore = _services.CreateTransactionTagStore();
            _tagsByTransaction = tagStore.LoadAllTagsByTransaction();
            _availableTags = _tagsByTransaction.Values
                .SelectMany(t => t)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _attachmentCountsByTransaction = _services.CreateAttachmentService().LoadAttachmentCountsByTransaction();
            _splitsByTransaction = _services.CreateTransactionSplitStore().LoadAllByTransaction();

            if (_selectedCategory is not null && !_availableCategories.Contains(_selectedCategory))
                _selectedCategory = null;
            if (_selectedTag is not null && !_availableTags.Contains(_selectedTag, StringComparer.OrdinalIgnoreCase))
                _selectedTag = null;

            ApplyFilters();

            StatusMessage = $"{_filteredTransactions.Count:N0} işlem";
            OnPropertyChanged(nameof(AllTransactions));
            OnPropertyChanged(nameof(AvailableCategories));
            OnPropertyChanged(nameof(AvailableTags));
            OnPropertyChanged(nameof(TagsByTransaction));
            OnPropertyChanged(nameof(SplitsByTransaction));
            OnPropertyChanged(nameof(AttachmentCountsByTransaction));
            OnPropertyChanged(nameof(SelectedCategory));
            OnPropertyChanged(nameof(SelectedTag));
            OnPropertyChanged(nameof(IsPrivacyModeEnabled));
        }
        catch (Exception ex)
        {
            _allTransactions = [];
            _filteredTransactions = [];
            _availableCategories = DefaultCategoryCatalog.MergeWithCustom(
                null,
                transactionType: null,
                languageCode: _services.LocalizationService.CurrentLanguageCode).ToList();
            _availableTags = [];
            _tagsByTransaction = new();
            _splitsByTransaction = new();
            _attachmentCountsByTransaction = new();
            LoadErrorMessage = ex is FileNotFoundException
                ? ex.Message
                : "İşlemler veritabanından okunamadı.";
            StatusMessage = LoadErrorMessage;

            OnPropertyChanged(nameof(AllTransactions));
            OnPropertyChanged(nameof(FilteredTransactions));
            OnPropertyChanged(nameof(AvailableCategories));
            OnPropertyChanged(nameof(FilteredCount));
        }
    }

    public void ApplyFilters()
    {
        var q = _searchQuery.Trim();
        _filteredTransactions = _allTransactions.Where(x =>
                (_selectedType is null || x.Type == _selectedType)
                && (_selectedCategory is null || x.Category == _selectedCategory)
                && (_selectedTag is null || (_tagsByTransaction.TryGetValue(x.Id, out var txTags)
                    && txTags.Contains(_selectedTag, StringComparer.OrdinalIgnoreCase)))
                && (q.Length == 0
                    || x.Description.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                    || (_tagsByTransaction.TryGetValue(x.Id, out var qTags)
                        && qTags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))))
                && (!_fromDate.HasValue || x.Date.Date >= _fromDate.Value.Date)
                && (!_toDate.HasValue || x.Date.Date <= _toDate.Value.Date))
            .ToList();

        OnPropertyChanged(nameof(FilteredTransactions));
        OnPropertyChanged(nameof(FilteredCount));
        StatusMessage = $"{_filteredTransactions.Count:N0} işlem";
    }

    public void SetThisMonth()
    {
        var now = DateTime.Today;
        _fromDate = new DateTime(now.Year, now.Month, 1);
        _toDate = now;
        ActivePreset = TransactionDatePreset.ThisMonth;
        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        ApplyFilters();
    }

    public void SetLastMonth()
    {
        var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        _fromDate = first;
        _toDate = first.AddMonths(1).AddDays(-1);
        ActivePreset = TransactionDatePreset.LastMonth;
        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        ApplyFilters();
    }

    public void SetAllTime()
    {
        _fromDate = null;
        _toDate = null;
        _selectedType = null;
        _selectedCategory = null;
        _selectedTag = null;
        _searchQuery = string.Empty;
        ActivePreset = TransactionDatePreset.AllTime;

        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        OnPropertyChanged(nameof(SelectedType));
        OnPropertyChanged(nameof(SelectedCategory));
        OnPropertyChanged(nameof(SelectedTag));
        OnPropertyChanged(nameof(SearchQuery));
        ApplyFilters();
    }

    public void ApplyFilterRequest(TransactionFilterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        _selectedType = string.IsNullOrWhiteSpace(request.TransactionType) || request.TransactionType == "Tüm türler"
            ? null
            : request.TransactionType.Trim();
        _selectedCategory = string.IsNullOrWhiteSpace(request.Category) || request.Category == "Tüm kategoriler"
            ? null
            : request.Category.Trim();
        _selectedTag = string.IsNullOrWhiteSpace(request.Tag) || request.Tag == "Tüm etiketler"
            ? null
            : request.Tag.Trim();
        _searchQuery = request.SearchQuery?.Trim() ?? string.Empty;
        _fromDate = request.FromDate?.Date;
        _toDate = request.ToDate?.Date;

        ActivePreset = (_fromDate.HasValue || _toDate.HasValue)
            ? TransactionDatePreset.Custom
            : TransactionDatePreset.AllTime;

        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        OnPropertyChanged(nameof(SelectedType));
        OnPropertyChanged(nameof(SelectedCategory));
        OnPropertyChanged(nameof(SelectedTag));
        OnPropertyChanged(nameof(SearchQuery));
        ApplyFilters();
    }

    public int BulkAssignCategory(IEnumerable<int> transactionIds, string category)
    {
        var updated = _services.CreateTransactionWriteStore().BulkUpdateCategory(transactionIds, category);
        if (updated > 0)
        {
            Refresh();
            StatusMessage = $"{updated:N0} işlemin kategorisi '{category.Trim()}' olarak güncellendi.";
            RecordsChanged?.Invoke();
        }

        return updated;
    }

    public int BulkAddTags(IEnumerable<int> transactionIds, IEnumerable<string> tags)
    {
        var updated = _services.CreateTransactionTagStore().BulkAddTags(transactionIds, tags);
        if (updated > 0)
        {
            _services.DataVersion.MarkDirty("tx-bulk-tags");
            Refresh();
            StatusMessage = $"{updated:N0} işleme etiket eklendi.";
            RecordsChanged?.Invoke();
        }

        return updated;
    }

    public int BulkDeleteTransactions(IEnumerable<int> transactionIds)
    {
        var deleted = _services.CreateTransactionWriteStore().BulkDelete(transactionIds);
        if (deleted > 0)
        {
            _services.DataVersion.MarkDirty("tx-bulk-delete");
            Refresh();
            StatusMessage = $"{deleted:N0} işlem silindi.";
            RecordsChanged?.Invoke();
        }

        return deleted;
    }

    public IReadOnlyList<string> LoadTransactionTags(int transactionId)
        => _services.CreateTransactionTagStore().LoadTagsForTransaction(transactionId);

    public void SetTransactionTags(int transactionId, IEnumerable<string> tags)
    {
        _services.CreateTransactionTagStore().SetTagsForTransaction(transactionId, tags);
        _services.DataVersion.MarkDirty("tx-tags");
        Refresh();
    }

    public IReadOnlyList<TransactionSplitItem> LoadTransactionSplits(int transactionId)
        => _services.CreateTransactionSplitStore().LoadForTransaction(transactionId);

    public void SetTransactionSplits(int transactionId, IReadOnlyList<TransactionSplitInput> splits)
    {
        _services.CreateTransactionSplitStore().SetSplits(transactionId, splits);
        _services.DataVersion.MarkDirty("tx-splits");
        Refresh();
        StatusMessage = splits.Count == 0
            ? "Bölünmüş kategori satırları temizlendi."
            : $"İşlem {splits.Count} kategori satırına bölündü.";
        RecordsChanged?.Invoke();
    }

    public IReadOnlyList<TransactionAttachment> LoadTransactionAttachments(int transactionId)
        => _services.CreateAttachmentService().LoadForTransaction(transactionId);

    public TransactionAttachment AttachReceipt(int transactionId, string sourceFilePath)
    {
        var attachment = _services.CreateAttachmentService().AttachFile(transactionId, sourceFilePath);
        Refresh();
        return attachment;
    }

    public void RemoveAttachment(int attachmentId)
    {
        _services.CreateAttachmentService().RemoveAttachment(attachmentId);
        Refresh();
    }

    public string ResolveAttachmentPath(string storedFileName)
        => _services.CreateAttachmentService().ResolveAttachmentPath(storedFileName);

    public int AddTransaction(FinanceTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var id = _services.CreateTransactionWriteStore().Add(transaction);
        _services.DataVersion.MarkDirty("tx-add");
        Refresh();
        StatusMessage = "İşlem başarıyla kaydedildi.";
        RecordsChanged?.Invoke();
        return id;
    }

    public FinanceTransaction DuplicateTransaction(int sourceTransactionId, DateTime? targetDate = null)
    {
        var source = _allTransactions.FirstOrDefault(t => t.Id == sourceTransactionId)
            ?? _services.CreateReadOnlyStore().Load().Transactions.FirstOrDefault(t => t.Id == sourceTransactionId)
            ?? throw new InvalidOperationException("Kopyalanacak işlem bulunamadı.");

        var copyDate = (targetDate ?? DateTime.Today).Date;
        var clone = new FinanceTransaction(
            0,
            source.Type,
            source.Description,
            source.Amount,
            source.Category,
            copyDate,
            source.AccountId);

        var existingTags = _tagsByTransaction.TryGetValue(source.Id, out var cachedTags)
            ? cachedTags
            : _services.CreateTransactionTagStore().LoadTagsForTransaction(source.Id);
        var existingSplits = _splitsByTransaction.TryGetValue(source.Id, out var cachedSplits)
            ? cachedSplits
            : _services.CreateTransactionSplitStore().LoadForTransaction(source.Id);

        var newId = _services.CreateTransactionWriteStore().Add(clone);
        if (existingTags.Count > 0)
            _services.CreateTransactionTagStore().SetTagsForTransaction(newId, existingTags);
        if (existingSplits.Count > 0)
        {
            var splitInputs = existingSplits
                .Select(s => new TransactionSplitInput(s.Category, s.Amount))
                .ToList();
            _services.CreateTransactionSplitStore().SetSplits(newId, splitInputs);
        }

        _services.DataVersion.MarkDirty("tx-duplicate");
        Refresh();
        var created = _allTransactions.FirstOrDefault(t => t.Id == newId)
            ?? clone with { Id = newId };
        StatusMessage = $"İşlem bugünün tarihiyle kopyalandı: {created.Description}";
        RecordsChanged?.Invoke();
        return created;
    }

    public void UpdateTransaction(FinanceTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        _services.CreateTransactionWriteStore().Update(transaction);
        _services.DataVersion.MarkDirty("tx-update");
        Refresh();
        StatusMessage = "İşlem başarıyla güncellendi.";
        RecordsChanged?.Invoke();
    }

    public void DeleteTransaction(int id)
    {
        _services.CreateTransactionWriteStore().Delete(id);
        _services.DataVersion.MarkDirty("tx-delete");
        Refresh();
        StatusMessage = "İşlem başarıyla silindi.";
        RecordsChanged?.Invoke();
    }

    public IReadOnlyList<FinancialAccount> LoadEligibleAccounts(int? currentAccountId = null)
    {
        if (!_services.Database.SupportsAccountsSchema())
            return [];

        return _services.CreateAccountStore()
            .Load(includeArchived: true)
            .Where(account => account.CurrencyCode == "TRY" && (!account.IsArchived || account.Id == currentAccountId))
            .ToList();
    }

    public void ExportFilteredToCsv(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_filteredTransactions.Count == 0)
            throw new InvalidOperationException("Dışa aktarılacak işlem bulunmuyor.");

        TransactionCsvExporter.Export(path, _filteredTransactions);
        StatusMessage = $"{_filteredTransactions.Count:N0} işlem CSV dosyasına aktarıldı.";
    }

    public Task<int> ImportTransactionsAsync(IEnumerable<FinanceTransaction> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var inserted = _services.CreateTransactionWriteStore().AddBatch(rows);
        if (inserted > 0)
            _services.DataVersion.MarkDirty("tx-import");
        Refresh();
        if (inserted > 0)
        {
            StatusMessage = $"{inserted:N0} işlem başarıyla içe aktarıldı.";
            RecordsChanged?.Invoke();
        }
        return Task.FromResult(inserted);
    }

    internal void QueueBatchForCommand(IReadOnlyList<FinanceTransaction> rows) => _pendingImportBatch = rows;
}
