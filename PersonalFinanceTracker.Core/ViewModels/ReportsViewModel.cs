using System.Globalization;
using System.IO;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed class ReportsViewModel : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;

    private DateTime? _startDate;
    private DateTime? _endDate;
    private string? _rangeError;
    private string _statusMessage = string.Empty;
    private string _netWorthHistorySummary = "Henüz kaydedilmiş net varlık anlık görüntüsü yok. 'Bugünü Kaydet' ile tarihçe oluşturabilirsiniz.";
    private bool _showNetWorthTrendChart = true;
    private bool _userSelectedChartMode;
    private bool _supportsRecurringSchema = true;
    private FinancialReportResult? _currentReport;
    private AdvancedFinancialAnalysis? _lastAnalysis;
    private FinancialForecastReport? _lastForecast;
    private IReadOnlyList<InvestmentHolding> _investments = [];
    private IReadOnlyList<NetWorthSnapshot> _snapshots = [];
    private IReadOnlyList<ExchangeRateQuote> _lastExchangeRates = [];
    private IReadOnlyList<FinancialAccount> _lastAccounts = [];
    private IReadOnlyList<RecurringPlan> _lastPlans = [];
    private IReadOnlyList<FinanceTransaction> _lastRecentTransactions = [];
    private IReadOnlyList<InstallmentScheduleItem> _lastUnpaidInstallments = [];
    private IReadOnlyList<CreditCardStatementSummary> _cardStatements = [];
    private PortfolioBaseValuation? _portfolioValuation;
    private FinancialHealthScoreBreakdown? _healthScore;
    private SmartInsightsReport? _smartInsights;
    private WhatIfSimulationResult? _whatIfResult;
    private IReadOnlyList<TagCostSummary> _tagSummaries = [];
    private ConsolidatedWealthReport? _consolidatedWealth;
    private AnnualTaxSummaryReport? _annualTaxSummary;
    private bool _excludeDemoFromConsolidatedWealth = true;
    private int _selectedTaxYear = DateTime.Today.Year;
    private IReadOnlyList<int> _availableTaxYears = [];
    private int _forecastHorizonMonths = 6;
    private decimal _expectedAnnualReturnPercent = 18m;
    private decimal _annualInflationPercent = 25m;
    private decimal _extraMonthlySavings;
    private decimal _oneTimeCashflowDelta;
    private decimal? _targetNetWorth;
    private bool _horizonInitialized;

    internal ReportsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        var today = DateTime.Today;
        _startDate = new DateTime(today.Year, today.Month, 1);
        _endDate = today;

        ThisMonthCommand = new RelayCommand(() =>
        {
            var d = DateTime.Today;
            SetRange(new DateTime(d.Year, d.Month, 1), d);
        });
        LastMonthCommand = new RelayCommand(() =>
        {
            var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
            SetRange(first, first.AddMonths(1).AddDays(-1));
        });
        LastThreeMonthsCommand = new RelayCommand(() =>
        {
            var d = DateTime.Today;
            SetRange(new DateTime(d.Year, d.Month, 1).AddMonths(-2), d);
        });
        ThisYearCommand = new RelayCommand(() => SetRange(new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today));
        RefreshCommand = new RelayCommand(Refresh);
        SaveSnapshotCommand = new RelayCommand(SaveCurrentSnapshot);
        ShowNetWorthTrendCommand = new RelayCommand(() => SelectForecastChartMode(true));
        ShowProjectionChartCommand = new RelayCommand(() => SelectForecastChartMode(false));
        RunWhatIfSimulationCommand = new RelayCommand(RunWhatIfSimulation);
    }

    public DateTime? StartDate
    {
        get => _startDate;
        set => SetProperty(ref _startDate, value);
    }

    public DateTime? EndDate
    {
        get => _endDate;
        set => SetProperty(ref _endDate, value);
    }

    public string? RangeError
    {
        get => _rangeError;
        private set => SetProperty(ref _rangeError, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string NetWorthHistorySummary
    {
        get => _netWorthHistorySummary;
        private set => SetProperty(ref _netWorthHistorySummary, value);
    }

    public bool ShowNetWorthTrendChart
    {
        get => _showNetWorthTrendChart;
        private set => SetProperty(ref _showNetWorthTrendChart, value);
    }

    public bool SupportsRecurringSchema
    {
        get => _supportsRecurringSchema;
        private set => SetProperty(ref _supportsRecurringSchema, value);
    }

    public FinancialReportResult? CurrentReport => _currentReport;
    public AdvancedFinancialAnalysis? LastAnalysis => _lastAnalysis;
    public FinancialForecastReport? LastForecast => _lastForecast;
    public IReadOnlyList<InvestmentHolding> Investments => _investments;
    public IReadOnlyList<NetWorthSnapshot> Snapshots => _snapshots;
    public IReadOnlyList<ExchangeRateQuote> LastExchangeRates => _lastExchangeRates;
    public IReadOnlyList<CreditCardStatementSummary> CardStatements => _cardStatements;
    public PortfolioBaseValuation? PortfolioValuation => _portfolioValuation;
    public FinancialHealthScoreBreakdown? HealthScore => _healthScore;
    public SmartInsightsReport? SmartInsights => _smartInsights;
    public WhatIfSimulationResult? WhatIfResult => _whatIfResult;
    public IReadOnlyList<TagCostSummary> TagSummaries => _tagSummaries;
    public ConsolidatedWealthReport? ConsolidatedWealth => _consolidatedWealth;
    public AnnualTaxSummaryReport? AnnualTaxSummary => _annualTaxSummary;
    public IReadOnlyList<int> AvailableTaxYears => _availableTaxYears;

    public bool ExcludeDemoFromConsolidatedWealth
    {
        get => _excludeDemoFromConsolidatedWealth;
        set
        {
            if (SetProperty(ref _excludeDemoFromConsolidatedWealth, value))
            {
                try
                {
                    _consolidatedWealth = _services.ConsolidatedWealthService.BuildReport(_excludeDemoFromConsolidatedWealth);
                    OnPropertyChanged(nameof(ConsolidatedWealth));
                }
                catch
                {
                    _consolidatedWealth = null;
                    OnPropertyChanged(nameof(ConsolidatedWealth));
                }
            }
        }
    }

    public int SelectedTaxYear
    {
        get => _selectedTaxYear;
        set
        {
            var clamped = Math.Clamp(value, 1900, 2100);
            if (SetProperty(ref _selectedTaxYear, clamped))
            {
                try
                {
                    var baseCurrency = _services.AppPreferenceStore.Load().BaseCurrency;
                    _annualTaxSummary = _services.AnnualTaxAndSummaryService.BuildAnnualSummary(
                        _services.Database, _services.WorkspaceContext.WorkspaceId, _selectedTaxYear, baseCurrency);
                    OnPropertyChanged(nameof(AnnualTaxSummary));
                }
                catch
                {
                    _annualTaxSummary = null;
                    OnPropertyChanged(nameof(AnnualTaxSummary));
                }
            }
        }
    }

    public int ForecastHorizonMonths
    {
        get => _forecastHorizonMonths;
        set
        {
            _horizonInitialized = true;
            var clamped = Math.Clamp(value, 1, 120);
            if (SetProperty(ref _forecastHorizonMonths, clamped))
                RunWhatIfSimulation();
        }
    }

    public decimal ExpectedAnnualReturnPercent
    {
        get => _expectedAnnualReturnPercent;
        set => SetProperty(ref _expectedAnnualReturnPercent, value);
    }

    public decimal AnnualInflationPercent
    {
        get => _annualInflationPercent;
        set => SetProperty(ref _annualInflationPercent, value);
    }

    public decimal ExtraMonthlySavings
    {
        get => _extraMonthlySavings;
        set => SetProperty(ref _extraMonthlySavings, value);
    }

    public decimal OneTimeCashflowDelta
    {
        get => _oneTimeCashflowDelta;
        set => SetProperty(ref _oneTimeCashflowDelta, value);
    }

    public decimal? TargetNetWorth
    {
        get => _targetNetWorth;
        set => SetProperty(ref _targetNetWorth, value);
    }

    public ICommand ThisMonthCommand { get; }
    public ICommand LastMonthCommand { get; }
    public ICommand LastThreeMonthsCommand { get; }
    public ICommand ThisYearCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand SaveSnapshotCommand { get; }
    public ICommand ShowNetWorthTrendCommand { get; }
    public ICommand ShowProjectionChartCommand { get; }
    public ICommand RunWhatIfSimulationCommand { get; }

    public void SetRange(DateTime start, DateTime end)
    {
        StartDate = start.Date;
        EndDate = end.Date;
        Refresh();
    }

    public void Refresh()
    {
        RangeError = null;
        var start = StartDate?.Date;
        var end = EndDate?.Date;
        if (start is null || end is null)
        {
            RangeError = "Başlangıç ve bitiş tarihlerini seçin.";
            return;
        }
        if (end.Value < start.Value)
        {
            RangeError = "Bitiş tarihi başlangıç tarihinden önce olamaz.";
            return;
        }

        try
        {
            var database = _services.Database;
            var store = _services.CreateReadOnlyStore();
            var periodDays = (end.Value - start.Value).Days + 1;
            var previousStart = start.Value.AddDays(-periodDays);
            var today = DateTime.Today;
            var recentStart = new DateTime(today.Year, today.Month, 1).AddMonths(-2);
            var insightLookbackStart = new DateTime(today.Year, today.Month, 1).AddMonths(-6);
            var unionStart = new[] { previousStart, recentStart, insightLookbackStart }.Min();
            var unionEnd = end.Value > today ? end.Value : today;

            var unionTransactions = store.LoadTransactionsBetween(unionStart, unionEnd);
            var allTransactions = unionTransactions
                .Where(x => x.Date.Date >= previousStart && x.Date.Date <= end.Value)
                .ToList();
            var transactions = allTransactions
                .Where(x => x.Date.Date >= start.Value && x.Date.Date <= end.Value)
                .ToList();
            var recentTx = unionTransactions
                .Where(x => x.Date.Date >= recentStart && x.Date.Date <= today)
                .ToList();
            var insightTx = unionTransactions
                .Where(x => x.Date.Date >= insightLookbackStart && x.Date.Date <= today)
                .ToList();

            var splitsByTx = _services.CreateTransactionSplitStore().LoadAllByTransaction();
            var report = _services.ReportService.Create(transactions, start.Value, end.Value, splitsByTx);
            var supportsAccounts = database.SupportsAccountsSchema();
            var supportsRecurring = database.SupportsRecurringSchema();
            IReadOnlyList<FinancialAccount> accounts = supportsAccounts
                ? _services.CreateAccountStore().Load(includeArchived: true)
                : [];
            IReadOnlyList<RecurringPlan> plans = supportsRecurring
                ? _services.CreateRecurringPlanStore().LoadPlans()
                : [];
            IReadOnlyList<RecurringOccurrence> occurrences = [];
            if (supportsRecurring && plans.Count > 0)
            {
                occurrences = _services.CreateRecurringPlanStore()
                    .LoadOccurrences(plans.Min(x => x.StartDate), today.AddDays(7));
            }

            var investments = _services.CreateInvestmentStore().Load();
            var investmentTransactions = _services.CreateInvestmentTransactionStore().Load();
            var exchangeRates = _services.CreateExchangeRateStore().LoadAll();
            var prefs = _services.AppPreferenceStore.Load();
            if (!_horizonInitialized)
            {
                _forecastHorizonMonths = Math.Clamp(prefs.DefaultForecastMonths, 3, 120);
                _horizonInitialized = true;
                OnPropertyChanged(nameof(ForecastHorizonMonths));
            }

            var analysis = _services.AdvancedAnalysisService.Create(
                start.Value, end.Value, allTransactions, accounts, plans, occurrences, investments, exchangeRates, splitsByTx);

            var currentBudgets = store.LoadBudgets(today.Year, today.Month, splitsByTx);
            var forecast = _services.ProjectionService.Build(today, recentTx, accounts, plans, currentBudgets, investments, exchangeRates);
            var unpaidInstallments = _services.CreateInstallmentPlanStore().LoadSchedule(includePaid: false, includeCancelled: false);
            var cardStatements = _services.CreateCreditCardStatementService().BuildAllCardSummaries(today);
            var portfolioValuation = _services.CreateMarketDataService()
                .EvaluatePortfolioInBaseCurrency(investments, investmentTransactions, exchangeRates, prefs.BaseCurrency);
            var exposure = _services.CreateLoanAndDebtStore().LoadDebtExposureSummary();
            var healthScore = _services.FinancialInsightsService.Evaluate(
                today, recentTx, accounts, currentBudgets, investments, exchangeRates, unpaidInstallments, prefs.BaseCurrency,
                exposure.ActiveLoanRemaining, exposure.OpenReceivables, exposure.OpenPayables);
            var smartInsights = _services.SmartInsightsEngine.Analyze(
                today, insightTx, plans, investments, exchangeRates, prefs.BaseCurrency);
            var tagSummaries = _services.CreateTransactionTagStore().BuildTagCostSummaries(transactions);
            var consolidatedWealth = _services.ConsolidatedWealthService.BuildReport(_excludeDemoFromConsolidatedWealth, prefs.BaseCurrency, exchangeRates);
            var annualTaxSummary = _services.AnnualTaxAndSummaryService.BuildAnnualSummary(
                database,
                _services.WorkspaceContext.WorkspaceId,
                _selectedTaxYear,
                prefs.BaseCurrency,
                preloadedRates: exchangeRates,
                preloadedHoldings: investments,
                preloadedInvTxs: investmentTransactions);

            var currentYear = today.Year;
            var yearCandidates = new SortedSet<int>(Enumerable.Range(currentYear - 4, 5));
            foreach (var txYear in allTransactions.Select(t => t.Date.Year))
                yearCandidates.Add(txYear);
            yearCandidates.Add(_selectedTaxYear);
            _availableTaxYears = yearCandidates.Reverse().ToList();

            _currentReport = report;
            _lastAnalysis = analysis;
            _lastForecast = forecast;
            _investments = investments;
            _lastExchangeRates = exchangeRates;
            _lastAccounts = accounts;
            _lastPlans = plans;
            _lastRecentTransactions = recentTx;
            _lastUnpaidInstallments = unpaidInstallments;
            _cardStatements = cardStatements;
            _portfolioValuation = portfolioValuation;
            _healthScore = healthScore;
            _smartInsights = smartInsights;
            _tagSummaries = tagSummaries;
            _consolidatedWealth = consolidatedWealth;
            _annualTaxSummary = annualTaxSummary;
            SupportsRecurringSchema = supportsRecurring;

            LoadNetWorthHistory();
            RunWhatIfSimulation();

            StatusMessage = transactions.Count == 0
                ? "Seçilen tarih aralığında işlem bulunmuyor. Tutarlar sıfır olarak gösteriliyor."
                : "Rapor, seçilen aralıktaki SQLite işlem kayıtlarından salt okunur olarak oluşturuldu.";

            OnPropertyChanged(nameof(CurrentReport));
            OnPropertyChanged(nameof(LastAnalysis));
            OnPropertyChanged(nameof(LastForecast));
            OnPropertyChanged(nameof(Investments));
            OnPropertyChanged(nameof(LastExchangeRates));
            OnPropertyChanged(nameof(CardStatements));
            OnPropertyChanged(nameof(PortfolioValuation));
            OnPropertyChanged(nameof(HealthScore));
            OnPropertyChanged(nameof(SmartInsights));
            OnPropertyChanged(nameof(TagSummaries));
            OnPropertyChanged(nameof(ConsolidatedWealth));
            OnPropertyChanged(nameof(AnnualTaxSummary));
            OnPropertyChanged(nameof(AvailableTaxYears));
        }
        catch (Exception ex)
        {
            _currentReport = null;
            _lastAnalysis = null;
            _lastForecast = null;
            _investments = [];
            _snapshots = [];
            _lastExchangeRates = [];
            _lastAccounts = [];
            _lastPlans = [];
            _lastRecentTransactions = [];
            _lastUnpaidInstallments = [];
            _cardStatements = [];
            _portfolioValuation = null;
            _healthScore = null;
            _smartInsights = null;
            _whatIfResult = null;
            _tagSummaries = [];
            _consolidatedWealth = null;
            _annualTaxSummary = null;
            _availableTaxYears = [];
            NetWorthHistorySummary = "Net varlık tarihçesi yüklenemedi.";
            StatusMessage = ex is FileNotFoundException
                ? "Yerel veritabanı henüz bulunamadı. Hiçbir veritabanı dosyası oluşturulmadı."
                : $"Rapor verileri okunamadı. Veritabanı veya beklenen tabloları kontrol edin. Ayrıntı: {ex.Message}";

            OnPropertyChanged(nameof(CurrentReport));
            OnPropertyChanged(nameof(LastAnalysis));
            OnPropertyChanged(nameof(LastForecast));
            OnPropertyChanged(nameof(Investments));
            OnPropertyChanged(nameof(Snapshots));
            OnPropertyChanged(nameof(LastExchangeRates));
            OnPropertyChanged(nameof(CardStatements));
            OnPropertyChanged(nameof(PortfolioValuation));
            OnPropertyChanged(nameof(HealthScore));
            OnPropertyChanged(nameof(SmartInsights));
            OnPropertyChanged(nameof(WhatIfResult));
            OnPropertyChanged(nameof(ConsolidatedWealth));
            OnPropertyChanged(nameof(AnnualTaxSummary));
            OnPropertyChanged(nameof(AvailableTaxYears));
        }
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

    public void SelectForecastChartMode(bool showNetWorthTrend)
    {
        _userSelectedChartMode = true;
        ShowNetWorthTrendChart = showNetWorthTrend;
    }

    public void SaveCurrentSnapshot()
    {
        if (_lastAnalysis is null)
            throw new InvalidOperationException("Önce geçerli bir rapor yüklenmelidir.");

        var cashTry = _lastAnalysis.CashAndBankAssets.Count > 0
            ? CurrencyConversionService.Consolidate(_lastAnalysis.CashAndBankAssets, _lastExchangeRates, "TRY").ConsolidatedAmount
            : 0m;
        var invTry = _lastAnalysis.InvestmentAssets.Count > 0
            ? CurrencyConversionService.Consolidate(_lastAnalysis.InvestmentAssets, _lastExchangeRates, "TRY").ConsolidatedAmount
            : 0m;
        var debtTry = _lastAnalysis.CreditCardDebt.Count > 0
            ? CurrencyConversionService.Consolidate(_lastAnalysis.CreditCardDebt, _lastExchangeRates, "TRY").ConsolidatedAmount
            : 0m;
        var netTry = _lastAnalysis.ConsolidatedNetWorth?.ConsolidatedAmount ?? (cashTry + invTry - debtTry);

        _services.CreateNetWorthSnapshotStore().UpsertSnapshot(
            new NetWorthSnapshot(_services.WorkspaceContext.WorkspaceId, DateTime.Today, cashTry, invTry, debtTry, netTry, DateTime.UtcNow));

        LoadNetWorthHistory();
        StatusMessage = "Bugünkü konsolide TRY net varlık anlık görüntüsü kaydedildi.";
    }

    public void RunWhatIfSimulation()
    {
        var prefs = _services.AppPreferenceStore.Load();
        _whatIfResult = _services.FinancialForecastService.Simulate(
            DateTime.Today,
            _lastRecentTransactions,
            _lastAccounts,
            _lastPlans,
            _investments,
            _lastExchangeRates,
            _lastUnpaidInstallments,
            new ForecastParameters(
                _forecastHorizonMonths,
                _expectedAnnualReturnPercent,
                _annualInflationPercent,
                _extraMonthlySavings,
                _oneTimeCashflowDelta,
                1,
                _targetNetWorth),
            prefs.BaseCurrency);
        OnPropertyChanged(nameof(WhatIfResult));
    }

    public ExecutiveReportData BuildExecutiveReportData()
    {
        if (_currentReport is null || _lastAnalysis is null || _lastForecast is null)
            throw new InvalidOperationException("Dışa aktarmak için önce geçerli bir rapor yüklenmelidir.");

        return new ExecutiveReportData(
            _services.WorkspaceContext.Selected.Name,
            _currentReport,
            _lastAnalysis,
            _lastForecast,
            _snapshots,
            _investments,
            DateTime.Now,
            _portfolioValuation,
            _healthScore,
            _cardStatements);
    }

    public ExcelWorkbookExportData BuildExcelWorkbookData()
    {
        if (_currentReport is null || _lastAnalysis is null)
            throw new InvalidOperationException("Dışa aktarmak için önce geçerli bir rapor yüklenmelidir.");

        var store = _services.CreateReadOnlyStore();
        var periodTransactions = store.LoadTransactionsBetween(_currentReport.StartDate, _currentReport.EndDate);
        var tagsByTx = _services.CreateTransactionTagStore().LoadAllTagsByTransaction();
        var accountNames = _lastAccounts.ToDictionary(a => a.Id, a => a.Name);
        var invTxs = _services.CreateInvestmentTransactionStore().Load();
        var budgets = store.LoadBudgets(DateTime.Today.Year, DateTime.Today.Month);
        var goals = store.Load().Goals;
        var baseCurrency = _services.AppPreferenceStore.Load().BaseCurrency;

        return new ExcelWorkbookExportData(
            _services.WorkspaceContext.Selected.Name,
            _currentReport.StartDate,
            _currentReport.EndDate,
            baseCurrency,
            DateTime.Now,
            _currentReport,
            _lastAnalysis,
            _healthScore,
            periodTransactions,
            tagsByTx,
            accountNames,
            _investments,
            _portfolioValuation,
            invTxs,
            _cardStatements,
            _lastUnpaidInstallments,
            budgets,
            goals,
            _tagSummaries,
            _services.CreateTransactionSplitStore().LoadAllByTransaction(),
            _annualTaxSummary);
    }

    private void LoadNetWorthHistory()
    {
        var snapshots = _services.CreateNetWorthSnapshotStore().LoadHistory(12);
        _snapshots = snapshots;
        if (!_userSelectedChartMode)
            ShowNetWorthTrendChart = snapshots.Count >= 2;

        if (snapshots.Count == 0)
        {
            NetWorthHistorySummary = "Henüz kaydedilmiş net varlık anlık görüntüsü yok. 'Bugünü Kaydet' ile tarihçe oluşturabilirsiniz.";
        }
        else if (snapshots.Count == 1)
        {
            var latest = snapshots[0];
            NetWorthHistorySummary = $"Son kayıt ({latest.SnapshotDate:dd.MM.yyyy}): {latest.ConsolidatedTryNetWorth.ToString("C2", Turkish)}";
        }
        else
        {
            var first = snapshots[0];
            var latest = snapshots[^1];
            var delta = latest.ConsolidatedTryNetWorth - first.ConsolidatedTryNetWorth;
            var deltaSign = delta > 0m ? "+" : string.Empty;
            var pctText = first.ConsolidatedTryNetWorth != 0m
                ? $" ({deltaSign}{(delta / Math.Abs(first.ConsolidatedTryNetWorth)) * 100m:0.#}%)"
                : string.Empty;
            NetWorthHistorySummary =
                $"{snapshots.Count} kayıt ({first.SnapshotDate:MMM yy} → {latest.SnapshotDate:MMM yy}): {first.ConsolidatedTryNetWorth.ToString("C2", Turkish)} → {latest.ConsolidatedTryNetWorth.ToString("C2", Turkish)} · {deltaSign}{delta.ToString("C2", Turkish)}{pctText}";
        }

        OnPropertyChanged(nameof(Snapshots));
    }
}
