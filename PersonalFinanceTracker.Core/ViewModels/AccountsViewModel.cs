using System.Globalization;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed record AccountTimelineItem(
    string Title,
    string Subtitle,
    decimal Amount,
    string CurrencyCode,
    bool IsIncoming,
    DateTime Date);

/// <summary>Headless-testable ViewModel backing the Accounts & Credit Cards module.</summary>
internal sealed class AccountsViewModel : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;

    private IReadOnlyList<FinancialAccount> _allAccounts = [];
    private IReadOnlyList<FinancialAccount> _filteredAccounts = [];
    private FinancialAccount? _selectedAccount;
    private int? _selectedAccountId;
    private IReadOnlyList<AccountTimelineItem> _selectedAccountTimeline = [];
    private IReadOnlyList<CreditCardStatementSummary> _cardStatements = [];
    private CreditCardStatementSummary? _selectedCardStatement;
    private IReadOnlyList<FxAccountTransfer> _fxTransfers = [];

    private FinancialAccountType? _selectedTypeFilter;
    private bool _includeArchived;
    private bool _supportsAccountsSchema;
    private bool _supportsAccountMovementsSchema;
    private decimal _totalTryAssets;
    private decimal _totalTryCardDebt;
    private int _activeAccountCount;
    private string _activeCurrencies = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _hasLoadError;

    internal AccountsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        RefreshCommand = new RelayCommand(Refresh);
        SelectAccountCommand = new RelayCommand<int>(SelectAccount);
        CreateAccountCommand = new RelayCommand<FinancialAccountInput>(input =>
        {
            if (input is not null)
                CreateAccount(input);
        });
        UpdateAccountCommand = new RelayCommand<(int Id, FinancialAccountInput Input)>(pair =>
        {
            if (pair.Id > 0 && pair.Input is not null)
                UpdateAccount(pair.Id, pair.Input);
        });
        ToggleArchiveCommand = new RelayCommand<int>(ToggleArchive);
        DeleteAccountCommand = new RelayCommand<int>(DeleteAccount);
        AddInstallmentCommand = new RelayCommand<InstallmentPlanInput>(input =>
        {
            if (input is not null)
                CreateInstallmentPurchase(input);
        });
        PayStatementCommand = new RelayCommand<(int CardAccountId, int SourceAccountId, decimal Amount, DateTime PaymentDate)>(p =>
        {
            if (p.CardAccountId > 0 && p.SourceAccountId > 0 && p.Amount > 0m)
                PayStatement(p.CardAccountId, p.SourceAccountId, p.Amount, p.PaymentDate);
        });
    }

    public event Action? RecordsChanged;

    public IReadOnlyList<FinancialAccount> AllAccounts => _allAccounts;
    public IReadOnlyList<FinancialAccount> FilteredAccounts => _filteredAccounts;
    public FinancialAccount? SelectedAccount => _selectedAccount;
    public int? SelectedAccountId => _selectedAccountId;
    public IReadOnlyList<AccountTimelineItem> SelectedAccountTimeline => _selectedAccountTimeline;
    public IReadOnlyList<CreditCardStatementSummary> CardStatements => _cardStatements;
    public CreditCardStatementSummary? SelectedCardStatement => _selectedCardStatement;
    public bool IsPrivacyModeEnabled => _services.AppSecurityService.IsPrivacyModeEnabled;

    public FinancialAccountType? SelectedTypeFilter
    {
        get => _selectedTypeFilter;
        set
        {
            if (SetProperty(ref _selectedTypeFilter, value))
                ApplyFilters();
            OnPropertyChanged(nameof(IsPrivacyModeEnabled));
        }
    }

    public bool IncludeArchived
    {
        get => _includeArchived;
        set
        {
            if (SetProperty(ref _includeArchived, value))
                ApplyFilters();
            OnPropertyChanged(nameof(IsPrivacyModeEnabled));
        }
    }

    public bool SupportsAccountsSchema
    {
        get => _supportsAccountsSchema;
        private set => SetProperty(ref _supportsAccountsSchema, value);
    }

    public bool SupportsAccountMovementsSchema
    {
        get => _supportsAccountMovementsSchema;
        private set => SetProperty(ref _supportsAccountMovementsSchema, value);
    }

    public decimal TotalTryAssets
    {
        get => _totalTryAssets;
        private set => SetProperty(ref _totalTryAssets, value);
    }

    public decimal TotalTryCardDebt
    {
        get => _totalTryCardDebt;
        private set => SetProperty(ref _totalTryCardDebt, value);
    }

    public int ActiveAccountCount
    {
        get => _activeAccountCount;
        private set => SetProperty(ref _activeAccountCount, value);
    }

    public string ActiveCurrencies
    {
        get => _activeCurrencies;
        private set => SetProperty(ref _activeCurrencies, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool HasLoadError
    {
        get => _hasLoadError;
        private set => SetProperty(ref _hasLoadError, value);
    }

    public ICommand RefreshCommand { get; }
    public RelayCommand<int> SelectAccountCommand { get; }
    public RelayCommand<FinancialAccountInput> CreateAccountCommand { get; }
    public RelayCommand<(int Id, FinancialAccountInput Input)> UpdateAccountCommand { get; }
    public RelayCommand<int> ToggleArchiveCommand { get; }
    public RelayCommand<int> DeleteAccountCommand { get; }
    public RelayCommand<InstallmentPlanInput> AddInstallmentCommand { get; }
    public RelayCommand<(int CardAccountId, int SourceAccountId, decimal Amount, DateTime PaymentDate)> PayStatementCommand { get; }

    public void Refresh()
    {
        HasLoadError = false;
        try
        {
            SupportsAccountsSchema = _services.Database.SupportsAccountsSchema();
            if (!SupportsAccountsSchema)
            {
                _allAccounts = [];
                _cardStatements = [];
                _selectedCardStatement = null;
                SupportsAccountMovementsSchema = false;
                StatusMessage = "Şema 1 veritabanı korunuyor. Hesaplar yalnızca test şema 2 veritabanında kullanılabilir.";
                ApplyFilters();
                return;
            }

            SupportsAccountMovementsSchema = _services.Database.SupportsAccountMovementsSchema();
            _allAccounts = _services.CreateAccountStore().Load(includeArchived: true).ToList();
            _cardStatements = _services.CreateCreditCardStatementService().BuildAllCardSummaries(DateTime.Today);
            _fxTransfers = _services.CreateFxAccountTransferStore().Load(includeCancelled: false);

            StatusMessage = !SupportsAccountMovementsSchema
                ? "Şema 2 hesap yönetimini destekliyor; transfer ve kart ödemeleri için şema 3 gerekir. Uygulama kendiliğinden migration yapmaz."
                : _allAccounts.Select(x => x.CurrencyCode).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
                    ? "Farklı para birimleri çevrim yapılmadan ayrı gösterilir; özet kartları yalnızca TRY hesaplarını toplar."
                    : "Hesaplar seçili çalışma alanına göre listelenir.";

            ApplyFilters();
            OnPropertyChanged(nameof(IsPrivacyModeEnabled));
        }
        catch (Exception ex)
        {
            HasLoadError = true;
            _allAccounts = [];
            SupportsAccountsSchema = false;
            SupportsAccountMovementsSchema = false;
            StatusMessage = $"Hesaplar yüklenemedi: {ex.Message}";
            ApplyFilters();
            OnPropertyChanged(nameof(IsPrivacyModeEnabled));
        }
    }

    public void ApplyFilters()
    {
        var active = _allAccounts.Where(x => !x.IsArchived).ToList();
        TotalTryAssets = active.Where(x => x.Type != FinancialAccountType.CreditCard && x.CurrencyCode == "TRY").Sum(x => x.Balance);
        TotalTryCardDebt = active.Where(x => x.Type == FinancialAccountType.CreditCard && x.CurrencyCode == "TRY").Sum(x => x.Debt);
        ActiveAccountCount = active.Count;
        ActiveCurrencies = string.Join(" · ", active.Select(x => x.CurrencyCode).Distinct().OrderBy(x => x));

        _filteredAccounts = _allAccounts
            .Where(x => (_includeArchived || !x.IsArchived) && (_selectedTypeFilter is null || x.Type == _selectedTypeFilter.Value))
            .ToList();

        if (_selectedAccountId is null || _filteredAccounts.All(x => x.Id != _selectedAccountId.Value))
            _selectedAccountId = _filteredAccounts.FirstOrDefault()?.Id;

        _selectedAccount = _filteredAccounts.FirstOrDefault(x => x.Id == _selectedAccountId);
        _selectedCardStatement = _selectedAccount is { Type: FinancialAccountType.CreditCard } card
            ? _cardStatements.FirstOrDefault(s => s.AccountId == card.Id)
            : null;
        LoadSelectedAccountTimeline();

        OnPropertyChanged(nameof(AllAccounts));
        OnPropertyChanged(nameof(FilteredAccounts));
        OnPropertyChanged(nameof(SelectedAccount));
        OnPropertyChanged(nameof(SelectedAccountId));
        OnPropertyChanged(nameof(CardStatements));
        OnPropertyChanged(nameof(SelectedCardStatement));
    }

    public void SelectAccount(int accountId)
    {
        _selectedAccountId = accountId;
        _selectedAccount = _filteredAccounts.FirstOrDefault(x => x.Id == accountId)
            ?? _allAccounts.FirstOrDefault(x => x.Id == accountId);
        _selectedCardStatement = _selectedAccount is { Type: FinancialAccountType.CreditCard } card
            ? _cardStatements.FirstOrDefault(s => s.AccountId == card.Id)
            : null;
        LoadSelectedAccountTimeline();

        OnPropertyChanged(nameof(SelectedAccountId));
        OnPropertyChanged(nameof(SelectedAccount));
        OnPropertyChanged(nameof(SelectedCardStatement));
    }

    public int CreateAccount(FinancialAccountInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = _services.CreateAccountStore().Create(input);
        _selectedAccountId = id;
        Refresh();
        RecordsChanged?.Invoke();
        return id;
    }

    public void UpdateAccount(int accountId, FinancialAccountInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _services.CreateAccountStore().Update(accountId, input);
        Refresh();
        RecordsChanged?.Invoke();
    }

    public void SetAccountArchived(int accountId, bool archived)
    {
        _services.CreateAccountStore().SetArchived(accountId, archived);
        Refresh();
        RecordsChanged?.Invoke();
    }

    public void ToggleArchive(int accountId)
    {
        var account = _allAccounts.FirstOrDefault(x => x.Id == accountId);
        if (account is null)
            throw new InvalidOperationException("Hesap bulunamadı.");

        SetAccountArchived(accountId, !account.IsArchived);
    }

    public void DeleteAccount(int accountId)
    {
        var name = _allAccounts.FirstOrDefault(x => x.Id == accountId)?.Name;
        _services.CreateAccountStore().Delete(accountId);
        Refresh();
        if (!string.IsNullOrEmpty(name))
            StatusMessage = $"‘{name}’ hesabı silindi.";
        RecordsChanged?.Invoke();
    }

    public int CreateMovement(AccountMovementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = _services.CreateAccountMovementStore().Create(input);
        Refresh();
        StatusMessage = $"Hareket #{id} kaydedildi. Gelir ve gider toplamlarını etkilemez.";
        RecordsChanged?.Invoke();
        return id;
    }

    public void UpdateMovement(int movementId, AccountMovementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _services.CreateAccountMovementStore().Update(movementId, input);
        Refresh();
        StatusMessage = "Hareket güncellendi.";
        RecordsChanged?.Invoke();
    }

    public int CreateInstallmentPurchase(InstallmentPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var planId = _services.CreateCreditCardStatementService().CreateInstallmentPurchase(input);
        _selectedAccountId = input.AccountId;
        Refresh();
        StatusMessage = $"{input.InstallmentCount} taksitli '{input.Description}' ({input.TotalAmount:C2}) kaydedildi; kart limitinden düşüldü.";
        RecordsChanged?.Invoke();
        return planId;
    }

    public int PayStatement(int cardAccountId, int sourceAccountId, decimal amount, DateTime paymentDate, string? description = null)
    {
        var movementId = _services.CreateCreditCardStatementService().PayStatement(cardAccountId, sourceAccountId, amount, paymentDate, description);
        _selectedAccountId = cardAccountId;
        Refresh();
        StatusMessage = $"{amount:C2} ekstre ödemesi kaydedildi; kart borcu ve kullanılabilir limit güncellendi.";
        RecordsChanged?.Invoke();
        return movementId;
    }

    public IReadOnlyList<FxAccountTransfer> FxTransfers => _fxTransfers;

    public int CreateFxTransfer(FxAccountTransferInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var transferId = _services.CreateFxAccountTransferStore().CreateTransfer(input);
        _selectedAccountId = input.SourceAccountId;
        Refresh();
        StatusMessage = $"Döviz transferi kaydedildi: {input.SourceAmount:N2} → {input.TargetAmount:N2} (Kur: {input.ExchangeRate:N4}).";
        RecordsChanged?.Invoke();
        return transferId;
    }

    public void CancelFxTransfer(int transferId)
    {
        _services.CreateFxAccountTransferStore().CancelTransfer(transferId);
        Refresh();
        StatusMessage = "Döviz transferi iptal edildi ve hesap bakiyeleri güncellendi.";
        RecordsChanged?.Invoke();
    }

    public void RefreshTimeline() => LoadSelectedAccountTimeline();

    private void LoadSelectedAccountTimeline()
    {
        var account = _selectedAccount;
        if (account is null)
        {
            _selectedAccountTimeline = [];
            OnPropertyChanged(nameof(SelectedAccountTimeline));
            return;
        }

        var rows = new List<AccountTimelineItem>();
        try
        {
            var transactions = _services.CreateReadOnlyStore().Load().Transactions
                .Where(x => x.AccountId == account.Id)
                .Select(x => new AccountTimelineItem(
                    x.Description,
                    $"{x.Category} · {x.Date.ToString("dd MMM yyyy", Turkish)}",
                    x.Amount,
                    account.CurrencyCode,
                    x.Type == "Gelir",
                    x.Date));
            rows.AddRange(transactions);

            if (SupportsAccountMovementsSchema)
            {
                var movements = _services.CreateAccountMovementStore().Load(includeCancelled: false)
                    .Where(x => x.SourceAccountId == account.Id || x.TargetAccountId == account.Id)
                    .Select(movement =>
                    {
                        var outgoing = movement.SourceAccountId == account.Id;
                        var title = movement.Type == AccountMovementType.Transfer
                            ? (outgoing ? "Transfer çıkışı" : "Transfer girişi")
                            : (outgoing ? "Kart borcu ödemesi" : "Kart ödemesi alındı");
                        var counterpart = outgoing ? movement.TargetName : movement.SourceName;
                        return new AccountTimelineItem(
                            title,
                            $"{counterpart} · {movement.Date.ToString("dd MMM yyyy", Turkish)}",
                            movement.Amount,
                            movement.CurrencyCode,
                            !outgoing,
                            movement.Date);
                    });
                rows.AddRange(movements);
            }

            if (_fxTransfers.Count > 0)
            {
                var accountMap = _allAccounts.ToDictionary(a => a.Id, a => a.Name);
                var fxItems = _fxTransfers
                    .Where(x => !x.IsCancelled && (x.SourceAccountId == account.Id || x.TargetAccountId == account.Id))
                    .Select(fx =>
                    {
                        var outgoing = fx.SourceAccountId == account.Id;
                        var counterpartId = outgoing ? fx.TargetAccountId : fx.SourceAccountId;
                        var counterpartName = accountMap.GetValueOrDefault(counterpartId, "Diğer Hesap");
                        return new AccountTimelineItem(
                            outgoing ? "Döviz transfer çıkışı" : "Döviz transfer girişi",
                            $"{counterpartName} · Kur {fx.ExchangeRate:N4} · {fx.TransferDate:dd MMM yyyy}",
                            outgoing ? fx.SourceAmount : fx.TargetAmount,
                            outgoing ? fx.SourceCurrency : fx.TargetCurrency,
                            !outgoing,
                            fx.TransferDate);
                    });
                rows.AddRange(fxItems);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Hesap hareketleri yüklenemedi: {ex.Message}";
        }

        _selectedAccountTimeline = rows.OrderByDescending(x => x.Date).Take(5).ToList();
        OnPropertyChanged(nameof(SelectedAccountTimeline));
    }
}
