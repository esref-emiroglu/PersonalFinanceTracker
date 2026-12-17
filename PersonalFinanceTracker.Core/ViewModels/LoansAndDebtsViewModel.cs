using System.Globalization;
using System.IO;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed class LoansAndDebtsViewModel : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;

    private IReadOnlyList<LoanWithSchedule> _loans = [];
    private LoanWithSchedule? _selectedLoan;
    private EarlyPayoffSimulation? _simulationResult;
    private IReadOnlyList<PersonalDebtRecord> _debts = [];
    private PersonalDebtRecord? _selectedDebt;
    private IReadOnlyList<PersonalDebtPaymentRecord> _selectedDebtPayments = [];
    private IReadOnlyList<FinancialAccount> _activeAccounts = [];
    private decimal _totalLoanRemainingBase;
    private decimal _totalReceivablesBase;
    private decimal _totalPayablesBase;
    private int _activeLoanCount;
    private int _openReceivableCount;
    private int _openPayableCount;
    private string _baseCurrency = "TRY";
    private bool _includeClosedLoans;
    private bool _includeSettledDebts;
    private string _statusMessage = "Kredi amortisman planları ve kişisel borç/alacak defteri hazır.";

    public LoansAndDebtsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        RefreshCommand = new RelayCommand(Refresh);
        Refresh();
    }

    public event Action? RecordsChanged;

    public ICommand RefreshCommand { get; }
    public IReadOnlyList<LoanWithSchedule> Loans => _loans;
    public IReadOnlyList<LoanAmortizationRow> SelectedLoanRows => _selectedLoan?.Summary.Rows ?? [];
    public EarlyPayoffSimulation? SimulationResult => _simulationResult;
    public IReadOnlyList<PersonalDebtRecord> Debts => _debts;
    public IReadOnlyList<PersonalDebtPaymentRecord> SelectedDebtPayments => _selectedDebtPayments;
    public IReadOnlyList<FinancialAccount> ActiveAccounts => _activeAccounts;
    public bool IsPrivacyModeEnabled => _services.AppSecurityService.IsPrivacyModeEnabled;

    public LoanWithSchedule? SelectedLoan
    {
        get => _selectedLoan;
        set
        {
            if (SetProperty(ref _selectedLoan, value))
            {
                _simulationResult = null;
                OnPropertyChanged(nameof(SelectedLoanRows));
                OnPropertyChanged(nameof(SimulationResult));
            }
        }
    }

    public PersonalDebtRecord? SelectedDebt
    {
        get => _selectedDebt;
        set
        {
            if (SetProperty(ref _selectedDebt, value))
                LoadSelectedDebtPayments();
        }
    }

    public decimal TotalLoanRemainingBase { get => _totalLoanRemainingBase; private set => SetProperty(ref _totalLoanRemainingBase, value); }
    public decimal TotalReceivablesBase { get => _totalReceivablesBase; private set => SetProperty(ref _totalReceivablesBase, value); }
    public decimal TotalPayablesBase { get => _totalPayablesBase; private set => SetProperty(ref _totalPayablesBase, value); }
    public int ActiveLoanCount { get => _activeLoanCount; private set => SetProperty(ref _activeLoanCount, value); }
    public int OpenReceivableCount { get => _openReceivableCount; private set => SetProperty(ref _openReceivableCount, value); }
    public int OpenPayableCount { get => _openPayableCount; private set => SetProperty(ref _openPayableCount, value); }
    public string BaseCurrency { get => _baseCurrency; private set => SetProperty(ref _baseCurrency, value); }
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

    public bool IncludeClosedLoans
    {
        get => _includeClosedLoans;
        set
        {
            if (SetProperty(ref _includeClosedLoans, value))
                Refresh();
        }
    }

    public bool IncludeSettledDebts
    {
        get => _includeSettledDebts;
        set
        {
            if (SetProperty(ref _includeSettledDebts, value))
                Refresh();
        }
    }

    public void RefreshPrivacyState() => OnPropertyChanged(nameof(IsPrivacyModeEnabled));

    public void Refresh()
    {
        try
        {
            if (!File.Exists(_services.Database.PathName))
            {
                ResetEmpty();
                return;
            }

            var store = _services.CreateLoanAndDebtStore();
            var selectedLoanId = _selectedLoan?.Loan.Id;
            var selectedDebtId = _selectedDebt?.Id;

            var allLoans = store.LoadLoansWithSchedules(includeClosed: true);
            var allDebts = store.LoadDebts(includeSettled: true);
            var rates = _services.CreateExchangeRateStore().LoadAll();
            var baseCurrency = _services.AppPreferenceStore.Load().BaseCurrency;
            BaseCurrency = baseCurrency;

            _loans = _includeClosedLoans
                ? allLoans
                : allLoans.Where(x => !x.Loan.IsClosed).ToList();

            _debts = _includeSettledDebts
                ? allDebts
                : allDebts.Where(x => !x.IsSettled).ToList();

            _activeAccounts = _services.Database.SupportsAccountsSchema()
                ? _services.CreateAccountStore().Load(includeArchived: false)
                    .Where(a => a.Type != FinancialAccountType.CreditCard)
                    .ToList()
                : [];

            var activeLoans = allLoans.Where(x => !x.Loan.IsClosed && x.Summary.RemainingPrincipal > 0m).ToList();
            var openReceivables = allDebts.Where(d => !d.IsSettled && d.Direction == PersonalDebtDirection.Receivable && d.RemainingAmount > 0m).ToList();
            var openPayables = allDebts.Where(d => !d.IsSettled && d.Direction == PersonalDebtDirection.Payable && d.RemainingAmount > 0m).ToList();

            ActiveLoanCount = activeLoans.Count;
            OpenReceivableCount = openReceivables.Count;
            OpenPayableCount = openPayables.Count;

            TotalLoanRemainingBase = activeLoans.Count > 0
                ? CurrencyConversionService.Consolidate(
                    activeLoans.GroupBy(x => x.Loan.CurrencyCode, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Sum(x => x.Summary.RemainingPrincipal), StringComparer.OrdinalIgnoreCase),
                    rates,
                    baseCurrency).ConsolidatedAmount
                : 0m;

            TotalReceivablesBase = openReceivables.Count > 0
                ? CurrencyConversionService.Consolidate(
                    openReceivables.GroupBy(x => x.CurrencyCode, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingAmount), StringComparer.OrdinalIgnoreCase),
                    rates,
                    baseCurrency).ConsolidatedAmount
                : 0m;

            TotalPayablesBase = openPayables.Count > 0
                ? CurrencyConversionService.Consolidate(
                    openPayables.GroupBy(x => x.CurrencyCode, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingAmount), StringComparer.OrdinalIgnoreCase),
                    rates,
                    baseCurrency).ConsolidatedAmount
                : 0m;

            _selectedLoan = (selectedLoanId.HasValue
                    ? _loans.FirstOrDefault(x => x.Loan.Id == selectedLoanId.Value)
                    : null)
                ?? _loans.FirstOrDefault();

            _selectedDebt = (selectedDebtId.HasValue
                    ? _debts.FirstOrDefault(x => x.Id == selectedDebtId.Value)
                    : null)
                ?? _debts.FirstOrDefault();

            _simulationResult = null;
            LoadSelectedDebtPayments();

            StatusMessage = $"{ActiveLoanCount} aktif kredi · {OpenReceivableCount} açık alacak · {OpenPayableCount} açık borç kaydı.";
            OnPropertyChanged(nameof(Loans));
            OnPropertyChanged(nameof(SelectedLoan));
            OnPropertyChanged(nameof(SelectedLoanRows));
            OnPropertyChanged(nameof(SimulationResult));
            OnPropertyChanged(nameof(Debts));
            OnPropertyChanged(nameof(SelectedDebt));
            OnPropertyChanged(nameof(SelectedDebtPayments));
            OnPropertyChanged(nameof(ActiveAccounts));
            OnPropertyChanged(nameof(IsPrivacyModeEnabled));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Kredi ve borç/alacak verileri yüklenemedi: {ex.Message}";
        }
    }

    public int CreateLoan(LoanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = _services.CreateLoanAndDebtStore().CreateLoan(input);
        Refresh();
        SelectLoan(id);
        StatusMessage = $"'{input.Name}' kredisi eklendi ({input.TermMonths} ay vade).";
        RecordsChanged?.Invoke();
        return id;
    }

    public void SelectLoan(int loanId)
    {
        SelectedLoan = _loans.FirstOrDefault(x => x.Loan.Id == loanId);
    }

    public LoanScheduleSummary PayNextInstallment(int loanId, int? accountId = null, DateTime? paymentDate = null)
    {
        var summary = _services.CreateLoanAndDebtStore()
            .RecordNextInstallmentPayment(loanId, accountId, paymentDate ?? DateTime.Today);
        Refresh();
        SelectLoan(loanId);
        StatusMessage = $"Taksit ödendi · Kalan anapara: {summary.RemainingPrincipal.ToString("N2", Turkish)}.";
        RecordsChanged?.Invoke();
        return summary;
    }

    public EarlyPayoffSimulation SimulateEarlyPayoff(
        int loanId,
        decimal payoffAmount,
        EarlyPayoffStrategy strategy = EarlyPayoffStrategy.ShortenTerm)
    {
        var item = _loans.FirstOrDefault(x => x.Loan.Id == loanId)
            ?? _services.CreateLoanAndDebtStore().LoadLoansWithSchedules(includeClosed: true).FirstOrDefault(x => x.Loan.Id == loanId)
            ?? throw new InvalidOperationException("Kredi kaydı bulunamadı.");

        var simulation = _services.LoanAmortizationService.SimulateEarlyPayoff(
            item.Summary.RemainingPrincipal,
            item.Loan.InterestRatePercent,
            item.Loan.RatePeriod,
            Math.Max(1, item.Summary.RemainingInstallments),
            payoffAmount,
            strategy);

        _simulationResult = simulation;
        OnPropertyChanged(nameof(SimulationResult));
        StatusMessage = $"Erken kapama simülasyonu: {simulation.InterestSaved.ToString("N2", Turkish)} {item.Loan.CurrencyCode} faiz tasarrufu.";
        return simulation;
    }

    public LoanScheduleSummary ApplyEarlyPayoff(int loanId, decimal payoffAmount, int? accountId = null, DateTime? paymentDate = null)
    {
        var summary = _services.CreateLoanAndDebtStore()
            .ApplyEarlyPayoff(loanId, payoffAmount, accountId, paymentDate ?? DateTime.Today);
        Refresh();
        SelectLoan(loanId);
        StatusMessage = $"Erken anapara ödemesi işlendi · Kalan anapara: {summary.RemainingPrincipal.ToString("N2", Turkish)}.";
        RecordsChanged?.Invoke();
        return summary;
    }

    public void DeleteLoan(int loanId)
    {
        _services.CreateLoanAndDebtStore().DeleteLoan(loanId);
        Refresh();
        StatusMessage = "Kredi kaydı silindi.";
        RecordsChanged?.Invoke();
    }

    public int CreateDebt(PersonalDebtInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var id = _services.CreateLoanAndDebtStore().CreateDebt(input);
        Refresh();
        SelectDebt(id);
        StatusMessage = $"'{input.Counterparty}' kaydı oluşturuldu.";
        RecordsChanged?.Invoke();
        return id;
    }

    public void SelectDebt(int debtId)
    {
        SelectedDebt = _debts.FirstOrDefault(x => x.Id == debtId);
    }

    public PersonalDebtRecord SettleDebt(
        int debtId,
        decimal amount,
        DateTime? paymentDate = null,
        int? accountId = null,
        string? notes = null)
    {
        var updated = _services.CreateLoanAndDebtStore()
            .RecordDebtSettlement(debtId, amount, paymentDate ?? DateTime.Today, accountId, notes);
        Refresh();
        SelectDebt(debtId);
        StatusMessage = updated.IsSettled
            ? $"'{updated.Counterparty}' hesabı tamamen kapatıldı."
            : $"'{updated.Counterparty}' kalan bakiye: {updated.RemainingAmount.ToString("N2", Turkish)} {updated.CurrencyCode}.";
        RecordsChanged?.Invoke();
        return updated;
    }

    public void DeleteDebt(int debtId)
    {
        _services.CreateLoanAndDebtStore().DeleteDebt(debtId);
        Refresh();
        StatusMessage = "Borç/alacak kaydı silindi.";
        RecordsChanged?.Invoke();
    }

    private void LoadSelectedDebtPayments()
    {
        _selectedDebtPayments = _selectedDebt is null
            ? []
            : _services.CreateLoanAndDebtStore().LoadDebtPayments(_selectedDebt.Id);
        OnPropertyChanged(nameof(SelectedDebtPayments));
    }

    private void ResetEmpty()
    {
        _loans = [];
        _selectedLoan = null;
        _simulationResult = null;
        _debts = [];
        _selectedDebt = null;
        _selectedDebtPayments = [];
        _activeAccounts = [];
        TotalLoanRemainingBase = TotalReceivablesBase = TotalPayablesBase = 0m;
        ActiveLoanCount = OpenReceivableCount = OpenPayableCount = 0;
        OnPropertyChanged(nameof(Loans));
        OnPropertyChanged(nameof(SelectedLoan));
        OnPropertyChanged(nameof(SelectedLoanRows));
        OnPropertyChanged(nameof(SimulationResult));
        OnPropertyChanged(nameof(Debts));
        OnPropertyChanged(nameof(SelectedDebt));
        OnPropertyChanged(nameof(SelectedDebtPayments));
        OnPropertyChanged(nameof(ActiveAccounts));
    }
}
