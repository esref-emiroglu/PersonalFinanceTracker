using System.Globalization;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

/// <summary>Headless-testable ViewModel backing the Payment Calendar module.</summary>
internal sealed class PaymentCalendarViewModel : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;

    private string _selectedFilterKey = "upcoming";
    private bool _supportsRecurringSchema;
    private IReadOnlyList<RecurringOccurrence> _visibleOccurrences = [];
    private IReadOnlyList<RecurringPlan> _allPlans = [];
    private IReadOnlyList<InstallmentScheduleItem> _upcomingInstallments = [];
    private IReadOnlyList<UpcomingLoanPaymentItem> _upcomingLoanPayments = [];
    private IReadOnlyList<PersonalDebtRecord> _upcomingDebts = [];
    private RecurringOccurrence? _selectedOccurrence;
    private DateTime _deferTargetDate = DateTime.Today.AddDays(1);
    private int _visibleCount;
    private int _pendingCount;
    private int _overdueCount;
    private int _completedCount;
    private decimal _pendingTotalAmount;
    private decimal _upcomingInstallmentTotal;
    private decimal _upcomingLoanAndDebtTotal;
    private string _summaryText = string.Empty;
    private string _statusMessage = string.Empty;

    internal PaymentCalendarViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        RefreshCommand = new RelayCommand(Refresh);
        MarkPaidCommand = new RelayCommand<RecurringOccurrence>(occ =>
        {
            if (occ is not null)
                MarkPaid(occ.PlanId, occ.ScheduledDate);
        });
        DeferCommand = new RelayCommand<(RecurringOccurrence Occurrence, DateTime NewDate)>(pair =>
        {
            if (pair.Occurrence is not null)
                Defer(pair.Occurrence.PlanId, pair.Occurrence.ScheduledDate, pair.NewDate);
        });
        SkipCommand = new RelayCommand<RecurringOccurrence>(occ =>
        {
            if (occ is not null)
                Skip(occ.PlanId, occ.ScheduledDate);
        });
    }

    public event Action? RecordsChanged;

    public string SelectedFilterKey
    {
        get => _selectedFilterKey;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? "upcoming" : value.Trim().ToLowerInvariant();
            if (SetProperty(ref _selectedFilterKey, normalized))
                Refresh();
        }
    }

    public bool SupportsRecurringSchema
    {
        get => _supportsRecurringSchema;
        private set => SetProperty(ref _supportsRecurringSchema, value);
    }

    public IReadOnlyList<RecurringOccurrence> VisibleOccurrences => _visibleOccurrences;
    public IReadOnlyList<RecurringPlan> AllPlans => _allPlans;
    public IReadOnlyList<InstallmentScheduleItem> UpcomingInstallments => _upcomingInstallments;
    public IReadOnlyList<UpcomingLoanPaymentItem> UpcomingLoanPayments => _upcomingLoanPayments;
    public IReadOnlyList<PersonalDebtRecord> UpcomingDebts => _upcomingDebts;

    public decimal UpcomingInstallmentTotal
    {
        get => _upcomingInstallmentTotal;
        private set => SetProperty(ref _upcomingInstallmentTotal, value);
    }

    public decimal UpcomingLoanAndDebtTotal
    {
        get => _upcomingLoanAndDebtTotal;
        private set => SetProperty(ref _upcomingLoanAndDebtTotal, value);
    }

    public RecurringOccurrence? SelectedOccurrence
    {
        get => _selectedOccurrence;
        set => SetProperty(ref _selectedOccurrence, value);
    }

    public DateTime DeferTargetDate
    {
        get => _deferTargetDate;
        set => SetProperty(ref _deferTargetDate, value.Date);
    }

    public int VisibleCount
    {
        get => _visibleCount;
        private set => SetProperty(ref _visibleCount, value);
    }

    public int PendingCount
    {
        get => _pendingCount;
        private set => SetProperty(ref _pendingCount, value);
    }

    public int OverdueCount
    {
        get => _overdueCount;
        private set => SetProperty(ref _overdueCount, value);
    }

    public int CompletedCount
    {
        get => _completedCount;
        private set => SetProperty(ref _completedCount, value);
    }

    public decimal PendingTotalAmount
    {
        get => _pendingTotalAmount;
        private set => SetProperty(ref _pendingTotalAmount, value);
    }

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public RelayCommand<RecurringOccurrence> MarkPaidCommand { get; }
    public RelayCommand<(RecurringOccurrence Occurrence, DateTime NewDate)> DeferCommand { get; }
    public RelayCommand<RecurringOccurrence> SkipCommand { get; }

    public void SelectFilter(string key) => SelectedFilterKey = key;

    public void Refresh()
    {
        try
        {
            SupportsRecurringSchema = _services.Database.SupportsRecurringSchema();
            if (!SupportsRecurringSchema)
            {
                _visibleOccurrences = [];
                _allPlans = [];
                _selectedOccurrence = null;
                VisibleCount = PendingCount = OverdueCount = CompletedCount = 0;
                PendingTotalAmount = 0m;
                SummaryText = string.Empty;
                StatusMessage = "Ödeme takvimi için şema 4 gerekir. Gerçek veritabanı değiştirilmedi.";
                OnPropertyChanged(nameof(VisibleOccurrences));
                OnPropertyChanged(nameof(AllPlans));
                OnPropertyChanged(nameof(SelectedOccurrence));
                return;
            }

            var store = _services.CreateRecurringPlanStore();
            _allPlans = store.LoadPlans();
            var today = DateTime.Today;

            if (_selectedFilterKey == "plans")
            {
                _visibleOccurrences = [];
                _selectedOccurrence = null;
                VisibleCount = _allPlans.Count;
                PendingCount = OverdueCount = CompletedCount = 0;
                PendingTotalAmount = 0m;
                SummaryText = $"{_allPlans.Count} plan";
                StatusMessage = _allPlans.Count == 0 ? "Henüz düzenli işlem planı yok." : $"{_allPlans.Count} plan listelendi.";
                OnPropertyChanged(nameof(VisibleOccurrences));
                OnPropertyChanged(nameof(AllPlans));
                OnPropertyChanged(nameof(SelectedOccurrence));
                return;
            }

            DateTime start, end;
            if (_selectedFilterKey == "overdue")
            {
                start = _allPlans.Where(p => p.IsActive && !p.IsCancelled).Select(p => p.StartDate).DefaultIfEmpty(today).Min();
                end = today.AddDays(-1);
            }
            else if (_selectedFilterKey == "month")
            {
                start = new DateTime(today.Year, today.Month, 1);
                end = start.AddMonths(1).AddDays(-1);
            }
            else
            {
                start = today;
                end = today.AddDays(6);
            }

            var occurrences = store.LoadOccurrences(start, end);
            var visible = _selectedFilterKey == "overdue"
                ? occurrences.Where(x => x.Status == RecurrenceOccurrenceStatus.Pending && x.EffectiveDate.Date < today).ToList()
                : _selectedFilterKey == "upcoming"
                    ? occurrences.Where(x => x.Status == RecurrenceOccurrenceStatus.Pending).ToList()
                    : occurrences.ToList();

            var allPendingInstallments = _services.CreateInstallmentPlanStore()
                .LoadSchedule(includePaid: false, includeCancelled: false);
            _upcomingInstallments = allPendingInstallments;
            UpcomingInstallmentTotal = allPendingInstallments.Sum(x => x.Amount);

            var matchingInstallments = allPendingInstallments
                .Where(item => item.DueDate.Date >= start.Date && item.DueDate.Date <= end.Date)
                .Where(item => _selectedFilterKey != "overdue" || item.DueDate.Date < today)
                .Select(item => new RecurringOccurrence(
                    null,
                    -item.PlanId,
                    $"{item.Description} ({item.InstallmentNumber}/{item.TotalInstallments} Taksit)",
                    "Gider",
                    item.Amount,
                    item.Category,
                    item.AccountId,
                    item.AccountName,
                    item.DueDate,
                    item.DueDate,
                    RecurrenceOccurrenceStatus.Pending,
                    $"Kart Ekstre Son Ödeme · {item.CurrencyCode}",
                    null))
                .ToList();

            if (matchingInstallments.Count > 0)
            {
                visible = visible
                    .Concat(matchingInstallments)
                    .OrderBy(x => x.EffectiveDate)
                    .ThenBy(x => x.PlanName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }

            var loanStore = _services.CreateLoanAndDebtStore();
            var loanHorizonEnd = _selectedFilterKey == "overdue" ? today.AddDays(-1) : today.AddMonths(12);
            var loanHorizonStart = _selectedFilterKey == "overdue" ? today.AddYears(-2) : today.AddDays(-90);
            _upcomingLoanPayments = loanStore.LoadUpcomingLoanPayments(loanHorizonStart, loanHorizonEnd);
            _upcomingDebts = loanStore.LoadDebts(includeSettled: false)
                .Where(d => d.DueDate.HasValue && d.RemainingAmount > 0m)
                .OrderBy(d => d.DueDate!.Value)
                .ToList();

            UpcomingLoanAndDebtTotal = _upcomingLoanPayments.Sum(x => x.InstallmentAmount)
                + _upcomingDebts.Where(d => d.Direction == PersonalDebtDirection.Payable).Sum(d => d.RemainingAmount);

            var matchingLoanOccurrences = _upcomingLoanPayments
                .Where(item => item.DueDate.Date >= start.Date && item.DueDate.Date <= end.Date)
                .Where(item => _selectedFilterKey != "overdue" || item.DueDate.Date < today)
                .Select(item => new RecurringOccurrence(
                    null,
                    -(1_000_000 + item.LoanId),
                    $"{item.LoanName} ({item.InstallmentNumber}. Kredi Taksiti)",
                    "Gider",
                    item.InstallmentAmount,
                    "Kredi Ödemesi",
                    item.LinkedAccountId,
                    item.LenderName,
                    item.DueDate,
                    item.DueDate,
                    RecurrenceOccurrenceStatus.Pending,
                    $"Kredi Taksiti · {item.CurrencyCode}",
                    null))
                .ToList();

            var matchingDebtOccurrences = _upcomingDebts
                .Where(d => d.DueDate!.Value.Date >= start.Date && d.DueDate!.Value.Date <= end.Date)
                .Where(d => _selectedFilterKey != "overdue" || d.DueDate!.Value.Date < today)
                .Select(d => new RecurringOccurrence(
                    null,
                    -(2_000_000 + d.Id),
                    $"{d.Counterparty} — {(d.Direction == PersonalDebtDirection.Receivable ? "Alacak Vadesi" : "Borç Vadesi")}",
                    d.Direction == PersonalDebtDirection.Receivable ? "Gelir" : "Gider",
                    d.RemainingAmount,
                    d.Direction == PersonalDebtDirection.Receivable ? "Alacak Tahsilatı" : "Borç Ödemesi",
                    d.LinkedAccountId,
                    d.Counterparty,
                    d.DueDate!.Value,
                    d.DueDate!.Value,
                    RecurrenceOccurrenceStatus.Pending,
                    $"{d.DirectionLabel} Vadesi · {d.CurrencyCode}",
                    null))
                .ToList();

            if (matchingLoanOccurrences.Count > 0 || matchingDebtOccurrences.Count > 0)
            {
                visible = visible
                    .Concat(matchingLoanOccurrences)
                    .Concat(matchingDebtOccurrences)
                    .OrderBy(x => x.EffectiveDate)
                    .ThenBy(x => x.PlanName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }

            _visibleOccurrences = visible;
            var pending = visible.Where(x => x.Status == RecurrenceOccurrenceStatus.Pending).ToList();
            VisibleCount = visible.Count;
            OverdueCount = pending.Count(x => x.EffectiveDate.Date < today);
            PendingCount = pending.Count(x => x.EffectiveDate.Date >= today);
            CompletedCount = visible.Count(x => x.Status == RecurrenceOccurrenceStatus.Paid);
            PendingTotalAmount = pending.Sum(x => x.Amount);
            SummaryText = $"{pending.Count} bekleyen · {PendingTotalAmount.ToString("C2", Turkish)}";
            StatusMessage = "Onaylanan ödeme, işlem kaydı ve ödeme durumu tek veritabanı işlemiyle kaydedilir.";

            if (_selectedOccurrence is not null)
            {
                _selectedOccurrence = visible.FirstOrDefault(x =>
                    x.PlanId == _selectedOccurrence.PlanId && x.ScheduledDate.Date == _selectedOccurrence.ScheduledDate.Date);
            }

            OnPropertyChanged(nameof(VisibleOccurrences));
            OnPropertyChanged(nameof(AllPlans));
            OnPropertyChanged(nameof(UpcomingInstallments));
            OnPropertyChanged(nameof(UpcomingLoanPayments));
            OnPropertyChanged(nameof(UpcomingDebts));
            OnPropertyChanged(nameof(SelectedOccurrence));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ödeme takvimi yüklenemedi: {ex.Message}";
        }
    }

    public void MarkPaid(int planId, DateTime scheduledDate)
    {
        EnsureSchema();
        _services.CreateRecurringPlanStore().MarkPaid(planId, scheduledDate);
        Refresh();
        StatusMessage = "Ödeme kaydedildi ve ilgili finansal ekranlar yenilendi.";
        RecordsChanged?.Invoke();
    }

    public void Defer(int planId, DateTime scheduledDate, DateTime newDate)
    {
        EnsureSchema();
        _services.CreateRecurringPlanStore().Defer(planId, scheduledDate, newDate);
        Refresh();
        StatusMessage = "Ödeme yeni tarihe ertelendi.";
        RecordsChanged?.Invoke();
    }

    public void Skip(int planId, DateTime scheduledDate)
    {
        EnsureSchema();
        _services.CreateRecurringPlanStore().Skip(planId, scheduledDate);
        Refresh();
        StatusMessage = "Bu dönem atlandı; ödeme kaydı oluşturulmadı.";
        RecordsChanged?.Invoke();
    }

    private void EnsureSchema()
    {
        if (!_services.Database.SupportsRecurringSchema())
            throw new InvalidOperationException("Ödeme takvimi için şema 4 gerekir. Gerçek veritabanı değiştirilmedi.");
    }
}
