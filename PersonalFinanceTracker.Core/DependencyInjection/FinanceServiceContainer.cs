using PersonalFinanceTracker.Core.Infrastructure;
using PersonalFinanceTracker.Core.Services;

namespace PersonalFinanceTracker.Core;

internal interface IFinanceServices : IServiceProvider
{
    FinanceDatabase Database { get; }
    WorkspaceContext WorkspaceContext { get; }
    WorkspaceDataVersion DataVersion { get; }
    NavigationContext NavigationContext { get; }
    WorkspaceStore WorkspaceStore { get; }
    FinancialReportService ReportService { get; }
    AdvancedFinancialAnalysisService AdvancedAnalysisService { get; }
    FinancialProjectionService ProjectionService { get; }
    FinancialInsightsService FinancialInsightsService { get; }
    FinancialForecastService FinancialForecastService { get; }
    PortfolioStrategyService PortfolioStrategyService { get; }
    SmartInsightsEngine SmartInsightsEngine { get; }
    LoanAmortizationService LoanAmortizationService { get; }
    ConsolidatedWealthService ConsolidatedWealthService { get; }
    AnnualTaxAndSummaryService AnnualTaxAndSummaryService { get; }
    DatabaseMaintenanceService DatabaseMaintenanceService { get; }
    AppSecurityService AppSecurityService { get; }
    IMarketDataProvider MarketDataProvider { get; }
    IMarketDiscoveryService MarketDiscoveryService { get; }
    MarketDataSyncService MarketDataSyncService { get; }
    MarketChartSeriesCache ChartSeriesCache { get; }
    TransactionImportService TransactionImportService { get; }
    SmartCsvImportService SmartCsvImportService { get; }
    AppPreferenceStore AppPreferenceStore { get; }
    BackupRestoreService BackupRestoreService { get; }
    EncryptedBackupService EncryptedBackupService { get; }
    GlobalSearchService GlobalSearchService { get; }
    AppUpdateService AppUpdateService { get; }
    PdfReceiptParserService PdfReceiptParserService { get; }
    PdfBankStatementImportService PdfBankStatementImportService { get; }
    MonthlyStatementSummaryService MonthlyStatementSummaryService { get; }
    SmartCategorySuggestionService SmartCategorySuggestionService { get; }
    LocalizationService LocalizationService { get; }

    ReadOnlyFinanceStore CreateReadOnlyStore();
    FinancialAccountStore CreateAccountStore();
    AccountMovementStore CreateAccountMovementStore();
    InstallmentPlanStore CreateInstallmentPlanStore();
    CreditCardStatementService CreateCreditCardStatementService();
    RecurringPlanStore CreateRecurringPlanStore();
    InvestmentStore CreateInvestmentStore();
    InvestmentTransactionStore CreateInvestmentTransactionStore();
    PortfolioSnapshotStore CreatePortfolioSnapshotStore();
    TargetAllocationStore CreateTargetAllocationStore();
    AlertCenterService CreateAlertCenterService();
    DemoWorkspaceSeeder CreateDemoWorkspaceSeeder();
    ExchangeRateStore CreateExchangeRateStore();
    NetWorthSnapshotStore CreateNetWorthSnapshotStore();
    CategoryRuleStore CreateCategoryRuleStore();
    BudgetWriteStore CreateBudgetWriteStore();
    SavingsGoalWriteStore CreateSavingsGoalWriteStore();
    TransactionWriteStore CreateTransactionWriteStore();
    TransactionTagStore CreateTransactionTagStore();
    TransactionSplitStore CreateTransactionSplitStore();
    FxAccountTransferStore CreateFxAccountTransferStore();
    LoanAndDebtStore CreateLoanAndDebtStore();
    AttachmentService CreateAttachmentService();
    StatementImportMetadataStore CreateStatementImportMetadataStore();
    MarketPriceHistoryStore CreateMarketPriceHistoryStore();
    WatchlistStore CreateWatchlistStore();
    MarketDataService CreateMarketDataService();
    MarketDataSyncService CreateMarketDataSyncService();
    TransactionImportService CreateTransactionImportService();

    T GetRequiredService<T>() where T : notnull;
}

/// <summary>Lightweight dependency injection container and composition root for core finance services.</summary>
internal sealed class FinanceServiceContainer : IFinanceServices
{
    private readonly Dictionary<Type, Func<object>> _registrations = new();

    private FinanceServiceContainer(
        FinanceDatabase database,
        WorkspaceContext workspaceContext,
        IMarketDataProvider marketDataProvider,
        AppUpdateService? appUpdateService = null,
        IMarketDiscoveryService? marketDiscoveryService = null)
    {
        Database = database ?? throw new ArgumentNullException(nameof(database));
        WorkspaceContext = workspaceContext ?? throw new ArgumentNullException(nameof(workspaceContext));
        DataVersion = new WorkspaceDataVersion();
        MarketDataProvider = marketDataProvider ?? throw new ArgumentNullException(nameof(marketDataProvider));
        MarketDiscoveryService = marketDiscoveryService ?? new MarketDiscoveryService(MarketDataProvider);

        NavigationContext = new NavigationContext();
        LocalizationService = new LocalizationService();
        WorkspaceStore = new WorkspaceStore(Database);
        ReportService = new FinancialReportService();
        AdvancedAnalysisService = new AdvancedFinancialAnalysisService();
        ProjectionService = new FinancialProjectionService();
        FinancialInsightsService = new FinancialInsightsService();
        FinancialForecastService = new FinancialForecastService();
        PortfolioStrategyService = new PortfolioStrategyService();
        SmartInsightsEngine = new SmartInsightsEngine(LocalizationService);
        LoanAmortizationService = new LoanAmortizationService();
        ConsolidatedWealthService = new ConsolidatedWealthService(Database);
        AnnualTaxAndSummaryService = new AnnualTaxAndSummaryService();
        AppSecurityService = new AppSecurityService(Database);
        WorkspaceContext.Changed += () => DataVersion.MarkDirty("workspace-changed");
        AppSecurityService.PrivacyModeChanged += () => DataVersion.MarkDirty("privacy-changed");
        MarketDataSyncService = new MarketDataSyncService(Database, WorkspaceContext.WorkspaceId, MarketDataProvider);
        ChartSeriesCache = new MarketChartSeriesCache();
        TransactionImportService = new TransactionImportService();
        SmartCsvImportService = new SmartCsvImportService();
        AppPreferenceStore = new AppPreferenceStore(Database);
        try { LocalizationService.SetLanguage(AppPreferenceStore.Load().LanguageCode); } catch { }
        BackupRestoreService = new BackupRestoreService(Database);
        DatabaseMaintenanceService = new DatabaseMaintenanceService(Database, BackupRestoreService);
        EncryptedBackupService = new EncryptedBackupService(Database, BackupRestoreService);
        GlobalSearchService = new GlobalSearchService(this);
        AppUpdateService = appUpdateService ?? new AppUpdateService();
        PdfReceiptParserService = new PdfReceiptParserService();
        SmartCategorySuggestionService = new SmartCategorySuggestionService();
        PdfBankStatementImportService = new PdfBankStatementImportService(SmartCategorySuggestionService);
        MonthlyStatementSummaryService = new MonthlyStatementSummaryService();

        RegisterSingleton<IFinanceServices>(this);
        RegisterSingleton(Database);
        RegisterSingleton(WorkspaceContext);
        RegisterSingleton(DataVersion);
        RegisterSingleton(NavigationContext);
        RegisterSingleton(WorkspaceStore);
        RegisterSingleton(ReportService);
        RegisterSingleton(AdvancedAnalysisService);
        RegisterSingleton(ProjectionService);
        RegisterSingleton(FinancialInsightsService);
        RegisterSingleton(FinancialForecastService);
        RegisterSingleton(PortfolioStrategyService);
        RegisterSingleton(SmartInsightsEngine);
        RegisterSingleton(LoanAmortizationService);
        RegisterSingleton(ConsolidatedWealthService);
        RegisterSingleton(AnnualTaxAndSummaryService);
        RegisterSingleton(DatabaseMaintenanceService);
        RegisterSingleton(AppSecurityService);
        RegisterSingleton(MarketDataProvider);
        RegisterSingleton(MarketDiscoveryService);
        RegisterSingleton(MarketDataSyncService);
        RegisterSingleton(ChartSeriesCache);
        RegisterSingleton(TransactionImportService);
        RegisterSingleton(SmartCsvImportService);
        RegisterSingleton(AppPreferenceStore);
        RegisterSingleton(BackupRestoreService);
        RegisterSingleton(EncryptedBackupService);
        RegisterSingleton(GlobalSearchService);
        RegisterSingleton(AppUpdateService);
        RegisterSingleton(PdfReceiptParserService);
        RegisterSingleton(PdfBankStatementImportService);
        RegisterSingleton(MonthlyStatementSummaryService);
        RegisterSingleton(SmartCategorySuggestionService);
        RegisterSingleton(LocalizationService);

        RegisterTransient(CreateReadOnlyStore);
        RegisterTransient(CreateAccountStore);
        RegisterTransient(CreateAccountMovementStore);
        RegisterTransient(CreateInstallmentPlanStore);
        RegisterTransient(CreateCreditCardStatementService);
        RegisterTransient(CreateRecurringPlanStore);
        RegisterTransient(CreateInvestmentStore);
        RegisterTransient(CreateInvestmentTransactionStore);
        RegisterTransient(CreatePortfolioSnapshotStore);
        RegisterTransient(CreateTargetAllocationStore);
        RegisterTransient(CreateAlertCenterService);
        RegisterTransient(CreateDemoWorkspaceSeeder);
        RegisterTransient(CreateExchangeRateStore);
        RegisterTransient(CreateNetWorthSnapshotStore);
        RegisterTransient(CreateCategoryRuleStore);
        RegisterTransient(CreateBudgetWriteStore);
        RegisterTransient(CreateSavingsGoalWriteStore);
        RegisterTransient(CreateTransactionWriteStore);
        RegisterTransient(CreateTransactionTagStore);
        RegisterTransient(CreateTransactionSplitStore);
        RegisterTransient(CreateFxAccountTransferStore);
        RegisterTransient(CreateLoanAndDebtStore);
        RegisterTransient(CreateAttachmentService);
        RegisterTransient(CreateStatementImportMetadataStore);
        RegisterTransient(CreateMarketPriceHistoryStore);
        RegisterTransient(CreateWatchlistStore);
        RegisterTransient(CreateMarketDataService);
        RegisterTransient(() => new DashboardViewModel(this));
        RegisterTransient(() => new TransactionsViewModel(this));
        RegisterTransient(() => new AccountsViewModel(this));
        RegisterTransient(() => new LoansAndDebtsViewModel(this));
        RegisterTransient(() => new InvestmentsViewModel(this));
        RegisterTransient(() => new BudgetsViewModel(this));
        RegisterTransient(() => new SavingsGoalsViewModel(this));
        RegisterTransient(() => new RecurringPlansViewModel(this));
        RegisterTransient(() => new PaymentCalendarViewModel(this));
        RegisterTransient(() => new ReportsViewModel(this));
        RegisterTransient(() => new SettingsViewModel(this));
        RegisterTransient(() => new CommandPaletteViewModel(GlobalSearchService));
        RegisterTransient(() => new AlertCenterViewModel(this));
    }

    public FinanceDatabase Database { get; }
    public WorkspaceContext WorkspaceContext { get; }
    public WorkspaceDataVersion DataVersion { get; }
    public NavigationContext NavigationContext { get; }
    public WorkspaceStore WorkspaceStore { get; }
    public FinancialReportService ReportService { get; }
    public AdvancedFinancialAnalysisService AdvancedAnalysisService { get; }
    public FinancialProjectionService ProjectionService { get; }
    public FinancialInsightsService FinancialInsightsService { get; }
    public FinancialForecastService FinancialForecastService { get; }
    public PortfolioStrategyService PortfolioStrategyService { get; }
    public SmartInsightsEngine SmartInsightsEngine { get; }
    public LoanAmortizationService LoanAmortizationService { get; }
    public ConsolidatedWealthService ConsolidatedWealthService { get; }
    public AnnualTaxAndSummaryService AnnualTaxAndSummaryService { get; }
    public DatabaseMaintenanceService DatabaseMaintenanceService { get; }
    public AppSecurityService AppSecurityService { get; }
    public IMarketDataProvider MarketDataProvider { get; }
    public IMarketDiscoveryService MarketDiscoveryService { get; }
    public MarketDataSyncService MarketDataSyncService { get; }
    public MarketChartSeriesCache ChartSeriesCache { get; }
    public TransactionImportService TransactionImportService { get; }
    public SmartCsvImportService SmartCsvImportService { get; }
    public AppPreferenceStore AppPreferenceStore { get; }
    public BackupRestoreService BackupRestoreService { get; }
    public EncryptedBackupService EncryptedBackupService { get; }
    public GlobalSearchService GlobalSearchService { get; }
    public AppUpdateService AppUpdateService { get; }
    public PdfReceiptParserService PdfReceiptParserService { get; }
    public PdfBankStatementImportService PdfBankStatementImportService { get; }
    public MonthlyStatementSummaryService MonthlyStatementSummaryService { get; }
    public SmartCategorySuggestionService SmartCategorySuggestionService { get; }
    public LocalizationService LocalizationService { get; }

    internal static FinanceServiceContainer CreateDefault()
        => new(FinanceDatabase.ForApplication(), new WorkspaceContext(), new CompositeMarketDataProvider());

    internal static FinanceServiceContainer CreateForDatabase(
        FinanceDatabase database,
        WorkspaceContext? workspaceContext = null,
        IMarketDataProvider? marketDataProvider = null,
        AppUpdateService? appUpdateService = null,
        IMarketDiscoveryService? marketDiscoveryService = null)
        => new(database, workspaceContext ?? new WorkspaceContext(), marketDataProvider ?? new CompositeMarketDataProvider(), appUpdateService, marketDiscoveryService);

    internal void RegisterSingleton<TService>(TService instance) where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(instance);
        _registrations[typeof(TService)] = () => instance;
    }

    internal void RegisterTransient<TService>(Func<TService> factory) where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(factory);
        _registrations[typeof(TService)] = () => factory();
    }

    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return _registrations.TryGetValue(serviceType, out var factory) ? factory() : null;
    }

    public T GetRequiredService<T>() where T : notnull
    {
        if (GetService(typeof(T)) is T typed)
            return typed;

        throw new InvalidOperationException($"Hizmet kaydı bulunamadı: {typeof(T).FullName}");
    }

    public ReadOnlyFinanceStore CreateReadOnlyStore() => new(Database, WorkspaceContext.WorkspaceId);
    public FinancialAccountStore CreateAccountStore() => new(Database, WorkspaceContext.WorkspaceId);
    public AccountMovementStore CreateAccountMovementStore() => new(Database, WorkspaceContext.WorkspaceId);
    public InstallmentPlanStore CreateInstallmentPlanStore() => new(Database, WorkspaceContext.WorkspaceId);
    public CreditCardStatementService CreateCreditCardStatementService() => new(Database, WorkspaceContext.WorkspaceId);
    public RecurringPlanStore CreateRecurringPlanStore() => new(Database, WorkspaceContext.WorkspaceId);
    public InvestmentStore CreateInvestmentStore() => new(Database, WorkspaceContext.WorkspaceId);
    public InvestmentTransactionStore CreateInvestmentTransactionStore() => new(Database, WorkspaceContext.WorkspaceId);
    public PortfolioSnapshotStore CreatePortfolioSnapshotStore() => new(Database, WorkspaceContext.WorkspaceId);
    public TargetAllocationStore CreateTargetAllocationStore() => new(Database, WorkspaceContext.WorkspaceId);
    public AlertCenterService CreateAlertCenterService() => new(Database, WorkspaceContext.WorkspaceId, BackupRestoreService, LocalizationService);
    public DemoWorkspaceSeeder CreateDemoWorkspaceSeeder() => new(Database);
    public ExchangeRateStore CreateExchangeRateStore() => new(Database);
    public NetWorthSnapshotStore CreateNetWorthSnapshotStore() => new(Database, WorkspaceContext.WorkspaceId);
    public CategoryRuleStore CreateCategoryRuleStore() => new(Database, WorkspaceContext.WorkspaceId);
    public BudgetWriteStore CreateBudgetWriteStore() => new(Database, WorkspaceContext.WorkspaceId);
    public SavingsGoalWriteStore CreateSavingsGoalWriteStore() => new(Database, WorkspaceContext.WorkspaceId);
    public TransactionWriteStore CreateTransactionWriteStore() => new(Database, WorkspaceContext.WorkspaceId);
    public TransactionTagStore CreateTransactionTagStore() => new(Database, WorkspaceContext.WorkspaceId);
    public TransactionSplitStore CreateTransactionSplitStore() => new(Database, WorkspaceContext.WorkspaceId);
    public FxAccountTransferStore CreateFxAccountTransferStore() => new(Database, WorkspaceContext.WorkspaceId);
    public LoanAndDebtStore CreateLoanAndDebtStore() => new(Database, WorkspaceContext.WorkspaceId, LoanAmortizationService);
    public AttachmentService CreateAttachmentService() => new(Database, WorkspaceContext.WorkspaceId);
    public StatementImportMetadataStore CreateStatementImportMetadataStore() => new(Database, WorkspaceContext.WorkspaceId);
    public MarketPriceHistoryStore CreateMarketPriceHistoryStore() => new(Database);
    public WatchlistStore CreateWatchlistStore() => new(Database, WorkspaceContext.WorkspaceId);
    public MarketDataService CreateMarketDataService() => new(Database, WorkspaceContext.WorkspaceId, MarketDataProvider);
    public MarketDataSyncService CreateMarketDataSyncService() => new(Database, WorkspaceContext.WorkspaceId, MarketDataProvider);
    public TransactionImportService CreateTransactionImportService() => TransactionImportService;
}
