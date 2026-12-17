using System.IO;
using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed record SavingsGoalSummary(
    Goal Goal,
    SavingsGoalMetrics Metrics,
    decimal? EstimatedMonthsToComplete);

/// <summary>Headless-testable ViewModel backing the Savings Goals module.</summary>
internal sealed class SavingsGoalsViewModel : ObservableObject
{
    private readonly IFinanceServices _services;
    private IReadOnlyList<SavingsGoalSummary> _goals = [];
    private decimal _totalTarget;
    private decimal _totalSaved;
    private decimal _totalRemaining;
    private int _goalCount;
    private decimal? _averageMonthlySavingsPace;
    private string _statusMessage = string.Empty;
    private string? _loadErrorMessage;

    internal SavingsGoalsViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        RefreshCommand = new RelayCommand(Refresh);
        AddGoalCommand = new RelayCommand<SavingsGoalWriteRecord>(record =>
        {
            if (record is not null)
                AddGoal(record);
        });
        UpdateGoalCommand = new RelayCommand<SavingsGoalWriteRecord>(record =>
        {
            if (record is not null)
                UpdateGoal(record);
        });
        AddContributionCommand = new RelayCommand<(int GoalId, decimal Amount)>(pair =>
        {
            if (pair.GoalId > 0)
                AddContribution(pair.GoalId, pair.Amount);
        });
        DeleteGoalCommand = new RelayCommand<int>(id =>
        {
            if (id > 0)
                DeleteGoal(id);
        });
    }

    public event Action? RecordsChanged;

    public IReadOnlyList<SavingsGoalSummary> Goals => _goals;

    public decimal TotalTarget
    {
        get => _totalTarget;
        private set => SetProperty(ref _totalTarget, value);
    }

    public decimal TotalSaved
    {
        get => _totalSaved;
        private set => SetProperty(ref _totalSaved, value);
    }

    public decimal TotalRemaining
    {
        get => _totalRemaining;
        private set => SetProperty(ref _totalRemaining, value);
    }

    public int GoalCount
    {
        get => _goalCount;
        private set => SetProperty(ref _goalCount, value);
    }

    public decimal? AverageMonthlySavingsPace
    {
        get => _averageMonthlySavingsPace;
        private set => SetProperty(ref _averageMonthlySavingsPace, value);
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
    public RelayCommand<SavingsGoalWriteRecord> AddGoalCommand { get; }
    public RelayCommand<SavingsGoalWriteRecord> UpdateGoalCommand { get; }
    public RelayCommand<(int GoalId, decimal Amount)> AddContributionCommand { get; }
    public RelayCommand<int> DeleteGoalCommand { get; }

    public void Refresh()
    {
        LoadErrorMessage = null;
        try
        {
            var store = _services.CreateReadOnlyStore();
            var rawGoals = store.LoadSavingsGoals();

            var today = DateTime.Today;
            var windowStart = new DateTime(today.Year, today.Month, 1).AddMonths(-2);
            var recentTx = store.LoadTransactionsBetween(windowStart, today);
            var distinctMonths = Math.Max(1, recentTx.Select(t => new DateTime(t.Date.Year, t.Date.Month, 1)).Distinct().Count());
            var netSavings = recentTx.Where(t => t.Type == "Gelir").Sum(t => t.Amount)
                - recentTx.Where(t => t.Type == "Gider").Sum(t => t.Amount);
            var monthlyPace = netSavings > 0m ? netSavings / distinctMonths : (decimal?)null;
            AverageMonthlySavingsPace = monthlyPace;

            _goals = rawGoals.Select(g =>
            {
                var metrics = SavingsGoalCalculator.Calculate(g.Target, g.Saved);
                decimal? etaMonths = metrics.IsComplete
                    ? 0m
                    : monthlyPace is > 0m
                        ? Math.Round(metrics.Remaining / monthlyPace.Value, 1)
                        : null;
                return new SavingsGoalSummary(g, metrics, etaMonths);
            }).ToList();

            TotalTarget = rawGoals.Sum(x => x.Target);
            TotalSaved = rawGoals.Sum(x => x.Saved);
            TotalRemaining = _goals.Sum(x => x.Metrics.Remaining);
            GoalCount = rawGoals.Count;
            StatusMessage = $"{GoalCount} birikim hedefi yüklendi.";

            OnPropertyChanged(nameof(Goals));
        }
        catch (Exception ex)
        {
            _goals = [];
            TotalTarget = TotalSaved = TotalRemaining = 0m;
            GoalCount = 0;
            AverageMonthlySavingsPace = null;
            LoadErrorMessage = ex is FileNotFoundException
                ? "Yerel finans veritabanı bulunamadı. Önce Windows Forms uygulamasında veritabanının oluşturulduğunu kontrol edin."
                : "Birikim hedefleri okunamadı. Veritabanındaki hedef tablosunu kontrol edin.";
            StatusMessage = LoadErrorMessage;
            OnPropertyChanged(nameof(Goals));
        }
    }

    public int AddGoal(SavingsGoalWriteRecord goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        var id = _services.CreateSavingsGoalWriteStore().Add(goal);
        Refresh();
        StatusMessage = "Birikim hedefi oluşturuldu. Girilen birikim tutarı gelir/gider kaydı oluşturmadı.";
        RecordsChanged?.Invoke();
        return id;
    }

    public void UpdateGoal(SavingsGoalWriteRecord goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        _services.CreateSavingsGoalWriteStore().Update(goal);
        Refresh();
        StatusMessage = "Birikim hedefi güncellendi. Birikim tutarı finansal hareket oluşturmadı.";
        RecordsChanged?.Invoke();
    }

    public void AddContribution(int goalId, decimal amount)
    {
        if (goalId <= 0)
            throw new ArgumentOutOfRangeException(nameof(goalId));
        if (amount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(amount), "Katkı tutarı sıfırdan büyük olmalıdır.");

        var current = _services.CreateReadOnlyStore().LoadSavingsGoals().FirstOrDefault(g => g.Id == goalId)
            ?? throw new InvalidOperationException("Katkı eklenecek birikim hedefi bulunamadı.");

        _services.CreateSavingsGoalWriteStore().Update(
            new SavingsGoalWriteRecord(current.Id, current.Name, current.Target, current.Saved + amount));
        Refresh();
        StatusMessage = $"‘{current.Name}’ hedefine katkı eklendi.";
        RecordsChanged?.Invoke();
    }

    public void DeleteGoal(int goalId)
    {
        _services.CreateSavingsGoalWriteStore().Delete(goalId);
        Refresh();
        StatusMessage = "Birikim hedefi silindi.";
        RecordsChanged?.Invoke();
    }
}
