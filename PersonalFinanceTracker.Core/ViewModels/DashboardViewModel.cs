using System.Globalization;
using System.IO;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed record DashboardMonthlyTrendPoint(DateTime Month, decimal Income, decimal Expense);
internal sealed record DashboardCategoryBreakdown(string Category, decimal Amount);
internal sealed record DashboardInvestmentSummary(
    int HoldingCount,
    IReadOnlyList<string> Currencies,
    string ActiveCurrency,
    PortfolioSummary Portfolio,
    ConsolidatedNetWorthSummary? ConsolidatedTry,
    IReadOnlyList<InvestmentHolding> TopHoldings,
    PortfolioBaseValuation? BaseValuation = null,
    IReadOnlyList<PortfolioSnapshot>? PortfolioHistory = null);
internal sealed record DashboardReminderSummary(
    string SummaryText,
    IReadOnlyList<RecurringOccurrence> UpcomingReminders);

/// <summary>Headless-testable ViewModel backing the Overview Dashboard.</summary>
internal sealed class DashboardViewModel : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;

    private IReadOnlyList<FinanceTransaction> _transactions = [];
    private IReadOnlyList<FinanceTransaction> _recentTransactions = [];
    private IReadOnlyList<Goal> _goals = [];
    private IReadOnlyList<DashboardMonthlyTrendPoint> _cashflowTrend = [];
    private IReadOnlyList<DashboardCategoryBreakdown> _categoryExpenses = [];
    private IReadOnlyList<FinancialAccount> _activeAccounts = [];
    private IReadOnlyList<MonthlyBudget> _currentMonthBudgets = [];
    private DashboardInvestmentSummary? _investmentSummary;
    private DashboardReminderSummary _reminderSummary = new("Yaklaşan veya gecikmiş planlı ödeme yok.", []);
    private FinancialHealthScoreBreakdown? _healthScore;
    private SmartInsightsReport? _smartInsights;
    private bool _isWorkspaceEmpty;

    private int _cashflowPeriodMonths = 6;
    private decimal _totalIncome;
    private decimal _totalExpense;
    private decimal _cumulativeNetBalance;
    private decimal _currentMonthNet;
    private bool _supportsAccountsSchema;
    private bool _supportsRecurringSchema;
    private bool _hasLoadError;
    private string _statusMessage = string.Empty;

    internal DashboardViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        RefreshCommand = new RelayCommand(Refresh);
        SetCashflowPeriodCommand = new RelayCommand<int>(SetCashflowPeriod);
    }

    public IReadOnlyList<FinanceTransaction> Transactions => _transactions;
    public IReadOnlyList<FinanceTransaction> RecentTransactions => _recentTransactions;
    public IReadOnlyList<Goal> Goals => _goals;
    public IReadOnlyList<DashboardMonthlyTrendPoint> CashflowTrend => _cashflowTrend;
    public IReadOnlyList<DashboardCategoryBreakdown> CategoryExpenses => _categoryExpenses;
    public IReadOnlyList<FinancialAccount> ActiveAccounts => _activeAccounts;
    public IReadOnlyList<MonthlyBudget> CurrentMonthBudgets => _currentMonthBudgets;
    public DashboardInvestmentSummary? InvestmentSummary => _investmentSummary;
    public DashboardReminderSummary ReminderSummary => _reminderSummary;
    public FinancialHealthScoreBreakdown? HealthScore => _healthScore;
    public SmartInsightsReport? SmartInsights => _smartInsights;

    public bool IsWorkspaceEmpty
    {
        get => _isWorkspaceEmpty;
        private set => SetProperty(ref _isWorkspaceEmpty, value);
    }

    public int CashflowPeriodMonths
    {
        get => _cashflowPeriodMonths;
        set
        {
            var clamped = Math.Max(1, value);
            if (SetProperty(ref _cashflowPeriodMonths, clamped))
            {
                RecomputeCashflowTrend();
            }
        }
    }

    public decimal TotalIncome
    {
        get => _totalIncome;
        private set => SetProperty(ref _totalIncome, value);
    }

    public decimal TotalExpense
    {
        get => _totalExpense;
        private set => SetProperty(ref _totalExpense, value);
    }

    public decimal CumulativeNetBalance
    {
        get => _cumulativeNetBalance;
        private set => SetProperty(ref _cumulativeNetBalance, value);
    }

    public decimal CurrentMonthNet
    {
        get => _currentMonthNet;
        private set => SetProperty(ref _currentMonthNet, value);
    }

    public bool SupportsAccountsSchema
    {
        get => _supportsAccountsSchema;
        private set => SetProperty(ref _supportsAccountsSchema, value);
    }

    public bool SupportsRecurringSchema
    {
        get => _supportsRecurringSchema;
        private set => SetProperty(ref _supportsRecurringSchema, value);
    }

    public bool HasLoadError
    {
        get => _hasLoadError;
        private set => SetProperty(ref _hasLoadError, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public RelayCommand<int> SetCashflowPeriodCommand { get; }

    public void SetCashflowPeriod(int months) => CashflowPeriodMonths = months;

    public void Refresh()
    {
        HasLoadError = false;
        try
        {
            var store = _services.CreateReadOnlyStore();
            var data = store.Load();
            _transactions = data.Transactions;
            _recentTransactions = data.Transactions.Take(5).ToList();
            _goals = data.Goals.Take(4).ToList();

            decimal totalIncome = 0m, totalExpense = 0m, monthIncome = 0m, monthExpense = 0m;
            var today = DateTime.Today;
            var currentYear = today.Year;
            var currentMonthNum = today.Month;
            var expenseTransactions = new List<FinanceTransaction>();

            foreach (var x in data.Transactions)
            {
                if (x.Type == "Gelir")
                {
                    totalIncome += x.Amount;
                    if (x.Date.Year == currentYear && x.Date.Month == currentMonthNum)
                        monthIncome += x.Amount;
                }
                else if (x.Type == "Gider")
                {
                    totalExpense += x.Amount;
                    expenseTransactions.Add(x);
                    if (x.Date.Year == currentYear && x.Date.Month == currentMonthNum)
                        monthExpense += x.Amount;
                }
            }

            TotalIncome = totalIncome;
            TotalExpense = totalExpense;
            CumulativeNetBalance = totalIncome - totalExpense;
            CurrentMonthNet = monthIncome - monthExpense;

            var splitsByTx = _services.CreateTransactionSplitStore().LoadAllByTransaction();
            _categoryExpenses = TransactionSplitStore
                .ExpandForCategoryAnalytics(expenseTransactions, splitsByTx)
                .GroupBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
                .Select(g => new DashboardCategoryBreakdown(g.First().Category, g.Sum(x => x.Amount)))
                .OrderByDescending(x => x.Amount)
                .ToList();

            RecomputeCashflowTrend();

            SupportsAccountsSchema = _services.Database.SupportsAccountsSchema();
            var allAccounts = SupportsAccountsSchema
                ? _services.CreateAccountStore().Load(includeArchived: true)
                : [];
            var activeNonArchivedAccounts = allAccounts.Where(account => !account.IsArchived).ToList();
            _activeAccounts = activeNonArchivedAccounts
                .OrderBy(account => account.Type == FinancialAccountType.CreditCard)
                .ThenBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(3)
                .ToList();

            var currentMonthBudgets = store.LoadBudgets(currentYear, currentMonthNum, splitsByTx);
            _currentMonthBudgets = currentMonthBudgets
                .OrderByDescending(budget => budget.LimitAmount > 0 ? budget.SpentAmount / budget.LimitAmount : 0)
                .Take(5)
                .ToList();

            var (holdings, rates, baseCurrency) = LoadInvestments();
            var activePlans = LoadReminders(today);
            LoadHealthScore(today, data.Transactions, activeNonArchivedAccounts, currentMonthBudgets, holdings, rates, baseCurrency, activePlans);
            IsWorkspaceEmpty = data.Transactions.Count == 0
                && allAccounts.Count == 0
                && holdings.Count == 0
                && _services.CreateDemoWorkspaceSeeder().IsWorkspaceEmpty(_services.WorkspaceContext.WorkspaceId);

            StatusMessage = data.Transactions.Count == 0
                ? "Seçili çalışma alanında işlem kaydı bulunamadı. Özetler mevcut veriler üzerinden gösteriliyor."
                : "Seçili çalışma alanının verileri SQLite veritabanından yüklendi.";

            NotifyCollectionUpdates();
        }
        catch (Exception ex)
        {
            HasLoadError = true;
            _transactions = [];
            _recentTransactions = [];
            _goals = [];
            _categoryExpenses = [];
            _activeAccounts = [];
            _currentMonthBudgets = [];
            _investmentSummary = null;
            _reminderSummary = new("Hatırlatmalar yüklenemedi.", []);
            _healthScore = null;
            _smartInsights = null;
            IsWorkspaceEmpty = false;
            TotalIncome = TotalExpense = CumulativeNetBalance = CurrentMonthNet = 0m;
            RecomputeCashflowTrend();

            StatusMessage = ex is FileNotFoundException
                ? ex.Message
                : "Finans kayıtları okunamadı. Veritabanı veya beklenen tablolar bulunamayabilir.";

            NotifyCollectionUpdates();
        }
    }

    private (IReadOnlyList<InvestmentHolding> Holdings, IReadOnlyList<ExchangeRateQuote> Rates, string BaseCurrency) LoadInvestments()
    {
        var baseCurrency = _services.AppPreferenceStore.Load().BaseCurrency;
        var holdings = _services.CreateInvestmentStore().Load();
        if (holdings.Count == 0)
        {
            _investmentSummary = null;
            return (holdings, [], baseCurrency);
        }

        var portfolio = PortfolioAnalyticsService.Calculate(holdings);
        var activeCurrency = portfolio.ActiveCurrency;
        var rates = _services.CreateExchangeRateStore().LoadAll();
        var invTransactions = _services.CreateInvestmentTransactionStore().Load();
        var baseValuation = _services.CreateMarketDataService()
            .EvaluatePortfolioInBaseCurrency(holdings, invTransactions, rates, baseCurrency);
        var history = _services.CreatePortfolioSnapshotStore().LoadHistory(30);

        ConsolidatedNetWorthSummary? consolidated = null;
        if (portfolio.ByCurrency.Count > 1 || !string.Equals(activeCurrency, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            consolidated = CurrencyConversionService.Consolidate(
                portfolio.ByCurrency.ToDictionary(c => c.CurrencyCode, c => c.TotalMarketValue, StringComparer.OrdinalIgnoreCase),
                rates,
                baseCurrency);
        }

        var topHoldings = holdings
            .OrderByDescending(h => h.CurrencyCode.Equals(activeCurrency, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(h => h.MarketValue)
            .Take(3)
            .ToList();

        _investmentSummary = new DashboardInvestmentSummary(
            holdings.Count,
            portfolio.Currencies,
            activeCurrency,
            portfolio,
            consolidated,
            topHoldings,
            baseValuation,
            history);
        return (holdings, rates, baseCurrency);
    }

    private IReadOnlyList<RecurringPlan> LoadReminders(DateTime today)
    {
        SupportsRecurringSchema = _services.Database.SupportsRecurringSchema();
        if (!SupportsRecurringSchema)
        {
            _reminderSummary = new("Ödeme takvimi desteği, yalnızca şema 4 veritabanında kullanılabilir.", []);
            return [];
        }

        try
        {
            var store = _services.CreateRecurringPlanStore();
            var allPlans = store.LoadPlans();
            var activePlans = allPlans.Where(p => p.IsActive && !p.IsCancelled).ToList();
            if (activePlans.Count == 0)
            {
                _reminderSummary = new("Yaklaşan veya gecikmiş planlı ödeme yok.", []);
                return allPlans;
            }

            var start = activePlans.Min(p => p.StartDate);
            var rows = store.LoadOccurrences(start, today.AddDays(7))
                .Where(x => x.Status == RecurrenceOccurrenceStatus.Pending)
                .ToList();
            var overdue = rows.Where(x => x.EffectiveDate.Date < today).ToList();
            var dueToday = rows.Where(x => x.EffectiveDate.Date == today).ToList();
            var nextSeven = rows.Where(x => x.EffectiveDate.Date >= today && x.EffectiveDate.Date <= today.AddDays(7)).ToList();
            var pendingTotal = overdue.Concat(nextSeven).Sum(x => x.Amount);
            var summary = $"Bugün {dueToday.Count} · 7 günde {nextSeven.Count} · Gecikmiş {overdue.Count} · {pendingTotal.ToString("C2", Turkish)} bekliyor";
            var upcoming = overdue.Concat(nextSeven).OrderBy(x => x.EffectiveDate).Take(2).ToList();
            _reminderSummary = new DashboardReminderSummary(summary, upcoming);
            return allPlans;
        }
        catch (Exception ex)
        {
            _reminderSummary = new($"Hatırlatmalar yüklenemedi: {ex.Message}", []);
            return [];
        }
    }

    private void RecomputeCashflowTrend()
    {
        var count = Math.Max(1, _cashflowPeriodMonths);
        var currentMonthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var periodStart = currentMonthStart.AddMonths(-(count - 1));
        var incomeBuckets = new decimal[count];
        var expenseBuckets = new decimal[count];

        foreach (var x in _transactions)
        {
            if (x.Date < periodStart) continue;
            var idx = (x.Date.Year - periodStart.Year) * 12 + (x.Date.Month - periodStart.Month);
            if ((uint)idx >= (uint)count) continue;
            if (x.Type == "Gelir") incomeBuckets[idx] += x.Amount;
            else if (x.Type == "Gider") expenseBuckets[idx] += x.Amount;
        }

        var points = new List<DashboardMonthlyTrendPoint>(count);
        for (var i = 0; i < count; i++)
            points.Add(new DashboardMonthlyTrendPoint(periodStart.AddMonths(i), incomeBuckets[i], expenseBuckets[i]));

        _cashflowTrend = points;
        OnPropertyChanged(nameof(CashflowTrend));
    }

    private void NotifyCollectionUpdates()
    {
        OnPropertyChanged(nameof(Transactions));
        OnPropertyChanged(nameof(RecentTransactions));
        OnPropertyChanged(nameof(Goals));
        OnPropertyChanged(nameof(CategoryExpenses));
        OnPropertyChanged(nameof(ActiveAccounts));
        OnPropertyChanged(nameof(CurrentMonthBudgets));
        OnPropertyChanged(nameof(InvestmentSummary));
        OnPropertyChanged(nameof(ReminderSummary));
        OnPropertyChanged(nameof(HealthScore));
        OnPropertyChanged(nameof(SmartInsights));
    }

    public int ConvertDiscoveredSubscription(DiscoveredSubscription subscription, int? accountId = null)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var planId = _services.SmartInsightsEngine.ConvertSubscriptionToRecurringPlan(
            _services.Database,
            _services.WorkspaceContext.WorkspaceId,
            subscription,
            accountId);
        Refresh();
        StatusMessage = $"'{subscription.Description}' düzenli plana dönüştürüldü.";
        return planId;
    }

    private void LoadHealthScore(
        DateTime today,
        IReadOnlyList<FinanceTransaction> allTransactions,
        IReadOnlyList<FinancialAccount> accounts,
        IReadOnlyList<MonthlyBudget> budgets,
        IReadOnlyList<InvestmentHolding> investments,
        IReadOnlyList<ExchangeRateQuote> rates,
        string baseCurrency,
        IReadOnlyList<RecurringPlan> plans)
    {
        try
        {
            var recentStart = new DateTime(today.Year, today.Month, 1).AddMonths(-2);
            var recentTx = allTransactions.Where(t => t.Date.Date >= recentStart && t.Date.Date <= today).ToList();
            var effectiveRates = rates.Count > 0 || investments.Count == 0
                ? rates
                : _services.CreateExchangeRateStore().LoadAll();
            var unpaidInstallments = _services.CreateInstallmentPlanStore().LoadSchedule(includePaid: false, includeCancelled: false);
            var exposure = _services.CreateLoanAndDebtStore().LoadDebtExposureSummary();

            _healthScore = _services.FinancialInsightsService.Evaluate(
                today, recentTx, accounts, budgets, investments, effectiveRates, unpaidInstallments, baseCurrency,
                exposure.ActiveLoanRemaining, exposure.OpenReceivables, exposure.OpenPayables);
            _smartInsights = _services.SmartInsightsEngine.Analyze(
                today, allTransactions, plans, investments, effectiveRates, baseCurrency);
        }
        catch
        {
            _healthScore = null;
            _smartInsights = null;
        }
    }
}
