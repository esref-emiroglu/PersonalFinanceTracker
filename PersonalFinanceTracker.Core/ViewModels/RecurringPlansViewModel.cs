using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed record RecurringPlanSummary(
    RecurringPlan Plan,
    DateTime? NextScheduledDate,
    decimal MonthlyEquivalent,
    string StatusLabel);

/// <summary>Headless-testable ViewModel backing Recurring Plans and due-plan posting.</summary>
internal sealed class RecurringPlansViewModel : ObservableObject
{
    private readonly IFinanceServices _services;
    private IReadOnlyList<RecurringPlanSummary> _plans = [];
    private IReadOnlyList<FinancialAccount> _eligibleAccounts = [];
    private int _activePlanCount;
    private decimal _monthlyPlannedIncome;
    private decimal _monthlyPlannedExpense;
    private int _duePendingCount;
    private bool _supportsRecurringSchema;
    private string _statusMessage = string.Empty;

    internal RecurringPlansViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        RefreshCommand = new RelayCommand(Refresh);
        CreatePlanCommand = new RelayCommand<RecurringPlanInput>(input =>
        {
            if (input is not null)
                CreatePlan(input);
        });
        UpdatePlanCommand = new RelayCommand<(int Id, RecurringPlanInput Input)>(pair =>
        {
            if (pair.Id > 0 && pair.Input is not null)
                UpdatePlan(pair.Id, pair.Input);
        });
        ToggleActiveCommand = new RelayCommand<int>(ToggleActive);
        CancelPlanCommand = new RelayCommand<int>(CancelPlan);
        PostDuePlansCommand = new RelayCommand(() => PostDuePlans());
    }

    public event Action? RecordsChanged;

    public IReadOnlyList<RecurringPlanSummary> Plans => _plans;
    public IReadOnlyList<FinancialAccount> EligibleAccounts => _eligibleAccounts;

    public int ActivePlanCount
    {
        get => _activePlanCount;
        private set => SetProperty(ref _activePlanCount, value);
    }

    public decimal MonthlyPlannedIncome
    {
        get => _monthlyPlannedIncome;
        private set => SetProperty(ref _monthlyPlannedIncome, value);
    }

    public decimal MonthlyPlannedExpense
    {
        get => _monthlyPlannedExpense;
        private set => SetProperty(ref _monthlyPlannedExpense, value);
    }

    public int DuePendingCount
    {
        get => _duePendingCount;
        private set => SetProperty(ref _duePendingCount, value);
    }

    public bool SupportsRecurringSchema
    {
        get => _supportsRecurringSchema;
        private set => SetProperty(ref _supportsRecurringSchema, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public RelayCommand<RecurringPlanInput> CreatePlanCommand { get; }
    public RelayCommand<(int Id, RecurringPlanInput Input)> UpdatePlanCommand { get; }
    public RelayCommand<int> ToggleActiveCommand { get; }
    public RelayCommand<int> CancelPlanCommand { get; }
    public ICommand PostDuePlansCommand { get; }

    public void Refresh()
    {
        try
        {
            SupportsRecurringSchema = _services.Database.SupportsRecurringSchema();
            if (!SupportsRecurringSchema)
            {
                _plans = [];
                _eligibleAccounts = [];
                ActivePlanCount = 0;
                MonthlyPlannedIncome = 0m;
                MonthlyPlannedExpense = 0m;
                DuePendingCount = 0;
                StatusMessage = "Veritabanı salt okunur kontrol edildi; şema değiştirilmedi.";
                OnPropertyChanged(nameof(Plans));
                OnPropertyChanged(nameof(EligibleAccounts));
                return;
            }

            var store = _services.CreateRecurringPlanStore();
            _eligibleAccounts = _services.CreateAccountStore().Load();
            var rawPlans = store.LoadPlans();
            var today = DateTime.Today;

            _plans = rawPlans.Select(plan =>
            {
                var nextDate = RecurrenceSchedule.Between(plan, today, plan.EndDate ?? today.AddYears(2)).FirstOrDefault();
                if (nextDate == default)
                    nextDate = RecurrenceSchedule.Between(plan, plan.StartDate, plan.EndDate ?? today.AddYears(2)).FirstOrDefault();

                var statusLabel = plan.IsCancelled ? "İptal edildi" : plan.IsActive ? "Aktif" : "Duraklatıldı";
                return new RecurringPlanSummary(
                    plan,
                    nextDate == default ? null : nextDate,
                    MonthlyEquivalent(plan),
                    statusLabel);
            }).ToList();

            var active = rawPlans.Where(x => x.IsActive && !x.IsCancelled).ToList();
            ActivePlanCount = active.Count;
            MonthlyPlannedIncome = active.Where(x => x.Type == "Gelir").Sum(MonthlyEquivalent);
            MonthlyPlannedExpense = active.Where(x => x.Type == "Gider").Sum(MonthlyEquivalent);

            if (active.Count > 0)
            {
                var minStart = active.Min(p => p.StartDate.Date);
                DuePendingCount = minStart <= today
                    ? store.LoadOccurrences(minStart, today).Count(o => o.Status == RecurrenceOccurrenceStatus.Pending)
                    : 0;
            }
            else
            {
                DuePendingCount = 0;
            }

            StatusMessage = "Plan oluşturmak tek başına finansal işlem kaydı üretmez.";
            OnPropertyChanged(nameof(Plans));
            OnPropertyChanged(nameof(EligibleAccounts));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Düzenli işlem planları yüklenemedi: {ex.Message}";
        }
    }

    public IReadOnlyList<string> LoadCustomCategories()
    {
        var custom = new List<string>();
        custom.AddRange(_plans.Select(p => p.Plan.Category).Where(c => !string.IsNullOrWhiteSpace(c)));
        try
        {
            custom.AddRange(_services.CreateReadOnlyStore().LoadBudgetCategories());
        }
        catch
        {
            // Keep UI resilient if DB is not yet created on first run
        }
        return custom.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<string> LoadCategories(string? transactionType = null) =>
        DefaultCategoryCatalog.MergeWithCustom(
            LoadCustomCategories(),
            transactionType,
            _services.LocalizationService.CurrentLanguageCode);

    public int CreatePlan(RecurringPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureSchema();
        var id = _services.CreateRecurringPlanStore().Create(input);
        Refresh();
        StatusMessage = "Düzenli işlem planı oluşturuldu. Henüz gelir/gider kaydı oluşmadı.";
        RecordsChanged?.Invoke();
        return id;
    }

    public void UpdatePlan(int planId, RecurringPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureSchema();
        _services.CreateRecurringPlanStore().Update(planId, input);
        Refresh();
        StatusMessage = "Plan güncellendi.";
        RecordsChanged?.Invoke();
    }

    public void ToggleActive(int planId)
    {
        EnsureSchema();
        var plan = _plans.Select(x => x.Plan).FirstOrDefault(p => p.Id == planId)
            ?? throw new InvalidOperationException("Plan bulunamadı.");
        if (plan.IsCancelled)
            throw new InvalidOperationException("İptal edilmiş plan yeniden etkinleştirilemez.");

        _services.CreateRecurringPlanStore().SetActive(plan.Id, !plan.IsActive);
        Refresh();
        StatusMessage = plan.IsActive ? "Plan duraklatıldı." : "Plan yeniden etkinleştirildi.";
        RecordsChanged?.Invoke();
    }

    public void CancelPlan(int planId)
    {
        EnsureSchema();
        var plan = _plans.Select(x => x.Plan).FirstOrDefault(p => p.Id == planId)
            ?? throw new InvalidOperationException("Plan bulunamadı.");
        if (plan.IsCancelled)
            throw new InvalidOperationException("Bu plan zaten iptal edilmiş.");

        _services.CreateRecurringPlanStore().CancelPlan(plan.Id);
        Refresh();
        StatusMessage = "Plan iptal edildi; geçmişi korundu.";
        RecordsChanged?.Invoke();
    }

    public int PostDuePlans(DateTime? asOfDate = null, int? planId = null)
    {
        EnsureSchema();
        var store = _services.CreateRecurringPlanStore();
        var cutoff = (asOfDate ?? DateTime.Today).Date;
        var active = store.LoadPlans()
            .Where(p => p.IsActive && !p.IsCancelled && (!planId.HasValue || p.Id == planId.Value))
            .ToList();

        if (active.Count == 0)
        {
            StatusMessage = "Vadesi gelen bekleyen plan bulunmuyor.";
            return 0;
        }

        var minStart = active.Min(p => p.StartDate.Date);
        if (minStart > cutoff)
        {
            StatusMessage = "Vadesi gelen bekleyen ödeme bulunmuyor.";
            return 0;
        }

        var dueOccurrences = store.LoadOccurrences(minStart, cutoff)
            .Where(o => o.Status == RecurrenceOccurrenceStatus.Pending
                && o.EffectiveDate.Date <= cutoff
                && (!planId.HasValue || o.PlanId == planId.Value))
            .OrderBy(o => o.EffectiveDate)
            .ThenBy(o => o.PlanId)
            .ToList();

        var posted = 0;
        foreach (var occ in dueOccurrences)
        {
            store.MarkPaid(occ.PlanId, occ.ScheduledDate);
            posted++;
        }

        Refresh();
        if (posted > 0)
        {
            StatusMessage = $"{posted} vadesi gelmiş planlı ödeme gerçek işleme dönüştürüldü.";
            RecordsChanged?.Invoke();
        }
        else
        {
            StatusMessage = "Vadesi gelen bekleyen ödeme bulunmuyor.";
        }

        return posted;
    }

    internal static string FrequencyLabel(RecurrenceFrequency frequency) => frequency switch
    {
        RecurrenceFrequency.Daily => "Günlük",
        RecurrenceFrequency.Weekly => "Haftalık",
        RecurrenceFrequency.Monthly => "Aylık",
        RecurrenceFrequency.Yearly => "Yıllık",
        _ => "—"
    };

    private static decimal MonthlyEquivalent(RecurringPlan plan) => plan.Frequency switch
    {
        RecurrenceFrequency.Daily => plan.Amount * 365m / 12m,
        RecurrenceFrequency.Weekly => plan.Amount * 52m / 12m,
        RecurrenceFrequency.Monthly => plan.Amount,
        RecurrenceFrequency.Yearly => plan.Amount / 12m,
        _ => 0m
    };

    private void EnsureSchema()
    {
        if (!_services.Database.SupportsRecurringSchema())
            throw new InvalidOperationException("Bu veritabanı sürümünde düzenli işlem desteği yok.");
    }
}
