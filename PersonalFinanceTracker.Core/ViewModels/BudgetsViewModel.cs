using System.IO;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal enum BudgetHealthStatus
{
    Normal,
    Warning,
    Exceeded
}

internal sealed record BudgetItemSummary(
    MonthlyBudget Budget,
    int Year,
    int Month,
    decimal RemainingAmount,
    decimal UsagePercent,
    BudgetHealthStatus Status);

/// <summary>Headless-testable ViewModel backing the Budgets module.</summary>
internal sealed class BudgetsViewModel : ObservableObject
{
    private readonly IFinanceServices _services;
    private int _selectedYear;
    private int _selectedMonth;
    private IReadOnlyList<BudgetItemSummary> _budgets = [];
    private decimal _totalBudget;
    private decimal _totalSpent;
    private decimal _totalRemaining;
    private int _warningCount;
    private int _exceededCount;
    private string _statusMessage = string.Empty;
    private string? _loadErrorMessage;

    internal BudgetsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        var today = DateTime.Today;
        _selectedYear = today.Year;
        _selectedMonth = today.Month;

        RefreshCommand = new RelayCommand(Refresh);
        AddBudgetCommand = new RelayCommand<BudgetWriteRecord>(record =>
        {
            if (record is not null)
                AddBudget(record);
        });
        UpdateBudgetCommand = new RelayCommand<BudgetWriteRecord>(record =>
        {
            if (record is not null)
                UpdateBudget(record);
        });
        DeleteBudgetCommand = new RelayCommand<int>(id =>
        {
            if (id > 0)
                DeleteBudget(id);
        });
    }

    public event Action? RecordsChanged;

    public int SelectedYear
    {
        get => _selectedYear;
        set
        {
            if (SetProperty(ref _selectedYear, value))
                Refresh();
        }
    }

    public int SelectedMonth
    {
        get => _selectedMonth;
        set
        {
            var clamped = Math.Clamp(value, 1, 12);
            if (SetProperty(ref _selectedMonth, clamped))
                Refresh();
        }
    }

    public IReadOnlyList<BudgetItemSummary> Budgets => _budgets;

    public decimal TotalBudget
    {
        get => _totalBudget;
        private set => SetProperty(ref _totalBudget, value);
    }

    public decimal TotalSpent
    {
        get => _totalSpent;
        private set => SetProperty(ref _totalSpent, value);
    }

    public decimal TotalRemaining
    {
        get => _totalRemaining;
        private set => SetProperty(ref _totalRemaining, value);
    }

    public int WarningCount
    {
        get => _warningCount;
        private set => SetProperty(ref _warningCount, value);
    }

    public int ExceededCount
    {
        get => _exceededCount;
        private set => SetProperty(ref _exceededCount, value);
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
    public RelayCommand<BudgetWriteRecord> AddBudgetCommand { get; }
    public RelayCommand<BudgetWriteRecord> UpdateBudgetCommand { get; }
    public RelayCommand<int> DeleteBudgetCommand { get; }

    public void SetPeriod(int year, int month)
    {
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), "Ay 1 ile 12 arasında olmalıdır.");

        _selectedYear = year;
        _selectedMonth = month;
        OnPropertyChanged(nameof(SelectedYear));
        OnPropertyChanged(nameof(SelectedMonth));
        Refresh();
    }

    public void Refresh()
    {
        LoadErrorMessage = null;
        try
        {
            var rows = _services.CreateReadOnlyStore().LoadBudgets(_selectedYear, _selectedMonth);
            _budgets = rows.Select(budget =>
            {
                var usage = budget.LimitAmount <= 0m ? 0m : budget.SpentAmount / budget.LimitAmount * 100m;
                var status = usage >= 100m || (budget.LimitAmount <= 0m && budget.SpentAmount > 0m)
                    ? BudgetHealthStatus.Exceeded
                    : usage >= 80m
                        ? BudgetHealthStatus.Warning
                        : BudgetHealthStatus.Normal;
                return new BudgetItemSummary(
                    budget,
                    _selectedYear,
                    _selectedMonth,
                    budget.LimitAmount - budget.SpentAmount,
                    usage,
                    status);
            }).ToList();

            TotalBudget = rows.Sum(x => x.LimitAmount);
            TotalSpent = rows.Sum(x => x.SpentAmount);
            TotalRemaining = TotalBudget - TotalSpent;
            WarningCount = _budgets.Count(x => x.Status == BudgetHealthStatus.Warning);
            ExceededCount = _budgets.Count(x => x.Status == BudgetHealthStatus.Exceeded);
            StatusMessage = $"{_budgets.Count} kategori için limit";

            OnPropertyChanged(nameof(Budgets));
        }
        catch (Exception ex)
        {
            _budgets = [];
            TotalBudget = TotalSpent = TotalRemaining = 0m;
            WarningCount = ExceededCount = 0;
            LoadErrorMessage = ex is FileNotFoundException
                ? "Yerel finans veritabanı bulunamadı. Önce Windows Forms uygulamasında veritabanının oluşturulduğunu kontrol edin."
                : "Bütçe verileri okunamadı. Veritabanı tablosu veya kayıt biçimi beklenen yapıda olmayabilir.";
            StatusMessage = "Veriler yüklenemedi";
            OnPropertyChanged(nameof(Budgets));
        }
    }

    public IReadOnlyList<string> LoadCategories()
    {
        IReadOnlyList<string> dbCategories = [];
        try
        {
            dbCategories = _services.CreateReadOnlyStore().LoadBudgetCategories();
        }
        catch
        {
            // Keep UI resilient when database file has not been created yet
        }

        return DefaultCategoryCatalog.MergeWithCustom(
            dbCategories,
            "Gider",
            _services.LocalizationService.CurrentLanguageCode);
    }

    public int AddBudget(BudgetWriteRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var id = _services.CreateBudgetWriteStore().Add(record);
        Refresh();
        StatusMessage = "Bütçe başarıyla oluşturuldu.";
        RecordsChanged?.Invoke();
        return id;
    }

    public void UpdateBudget(BudgetWriteRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _services.CreateBudgetWriteStore().Update(record);
        Refresh();
        StatusMessage = "Bütçe başarıyla güncellendi.";
        RecordsChanged?.Invoke();
    }

    public void DeleteBudget(int id)
    {
        _services.CreateBudgetWriteStore().Delete(id);
        Refresh();
        StatusMessage = "Bütçe başarıyla silindi.";
        RecordsChanged?.Invoke();
    }
}
