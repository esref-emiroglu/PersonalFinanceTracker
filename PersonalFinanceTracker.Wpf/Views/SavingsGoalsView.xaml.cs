using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class SavingsGoalsView : UserControl
{
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;
    private readonly SavingsGoalsViewModel _viewModel;

    public event Action? RecordsChanged;

    public SavingsGoalsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal SavingsGoalsView(WorkspaceContext workspaceContext, FinanceDatabase? database = null)
        : this(FinanceServiceContainer.CreateForDatabase(database ?? FinanceDatabase.ForApplication(), workspaceContext)) { }

    internal SavingsGoalsView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _viewModel = _services.GetRequiredService<SavingsGoalsViewModel>();
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        _services.AppSecurityService.PrivacyModeChanged += OnPrivacyModeChanged;
        DataContext = _viewModel;
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    private void OnViewModelRecordsChanged() => RecordsChanged?.Invoke();

    private void OnPrivacyModeChanged()
    {
        if (Dispatcher.CheckAccess()) Refresh();
        else Dispatcher.BeginInvoke(Refresh);
    }

    internal void DetachEvents()
    {
        _viewModel.RecordsChanged -= OnViewModelRecordsChanged;
        _services.AppSecurityService.PrivacyModeChanged -= OnPrivacyModeChanged;
    }

    public void Refresh()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        _viewModel.Refresh();
        if (_viewModel.LoadErrorMessage is not null)
        {
            GoalList.ItemsSource = null;
            TotalTargetText.Text = TotalSavedText.Text = RemainingTargetText.Text = GoalCountText.Text = "—";
            GoalSectionTitle.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Collapsed;
            ErrorText.Text = _viewModel.LoadErrorMessage;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var rows = _viewModel.Goals.Select(summary => new SavingsGoalCardRow(summary, Money)).ToList();
        GoalList.ItemsSource = rows;
        TotalTargetText.Text = Money(_viewModel.TotalTarget);
        TotalSavedText.Text = Money(_viewModel.TotalSaved);
        RemainingTargetText.Text = Money(_viewModel.TotalRemaining);
        GoalCountText.Text = _viewModel.GoalCount.ToString(TurkishCulture);
        GoalSectionTitle.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NewGoal_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SavingsGoalEntryWindow { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _viewModel.AddGoal(dialog.Result);
            Refresh();
            ShowFeedback("Birikim hedefi oluşturuldu. Girilen birikim tutarı gelir/gider kaydı oluşturmadı.");
        }
        catch (Exception ex) { ShowWriteError("Hedef oluşturulamadı", ex); }
    }

    private void EditGoal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SavingsGoalCardRow row }) return;
        var dialog = new SavingsGoalEntryWindow(row.Record) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _viewModel.UpdateGoal(dialog.Result);
            Refresh();
            ShowFeedback("Birikim hedefi güncellendi. Birikim tutarı finansal hareket oluşturmadı.");
        }
        catch (Exception ex) { ShowWriteError("Hedef güncellenemedi", ex); }
    }

    private void DeleteGoal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SavingsGoalCardRow row }) return;
        var confirmation = new SavingsGoalConfirmWindow(row.Record) { Owner = Window.GetWindow(this) };
        if (confirmation.ShowDialog() != true) return;

        try
        {
            _viewModel.DeleteGoal(row.Record.Id);
            Refresh();
            ShowFeedback("Birikim hedefi silindi.");
        }
        catch (Exception ex) { ShowWriteError("Hedef silinemedi", ex); }
    }

    private void ShowWriteError(string title, Exception ex)
    {
        ErrorText.Text = ex switch
        {
            FileNotFoundException => "Veritabanı bulunamadı. Hiçbir kayıt değiştirilmedi.",
            IOException => $"Güvenli veritabanı yedeği oluşturulamadı. Hiçbir kayıt değiştirilmedi.\n{ex.Message}",
            InvalidOperationException => ex.Message,
            ArgumentException => ex.Message,
            _ => $"İşlem tamamlanamadı.\n{ex.Message}"
        };
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ShowFeedback(string message)
    {
        ErrorText.Text = message;
        ErrorText.Foreground = (Brush)FindResource("Theme.Income");
        ErrorText.Visibility = Visibility.Visible;
    }

    private string Money(decimal amount) => _services.AppSecurityService.IsPrivacyModeEnabled
        ? "₺ ••••"
        : amount.ToString("C2", TurkishCulture);

    private sealed class SavingsGoalCardRow
    {
        internal SavingsGoalCardRow(SavingsGoalSummary summary, Func<decimal, string> formatMoney)
        {
            var goal = summary.Goal;
            var metrics = summary.Metrics;
            Record = new SavingsGoalWriteRecord(goal.Id, goal.Name, goal.Target, goal.Saved);
            Name = goal.Name;
            TargetLine = $"Hedef: {formatMoney(goal.Target)}";
            SavedText = formatMoney(goal.Saved);
            RemainingText = formatMoney(metrics.Remaining);
            PercentageText = $"{metrics.Percentage.ToString("0.#", TurkishCulture)}%";
            ProgressValue = metrics.ProgressValue;
            StatusText = metrics.IsExceeded ? "Hedef aşıldı" : metrics.IsComplete ? "Hedef tamamlandı" : "Birikim devam ediyor";
            ExtraText = metrics.IsExceeded
                ? $"Hedefin {formatMoney(goal.Saved - goal.Target)} üzerindesiniz"
                : summary.EstimatedMonthsToComplete is > 0m
                    ? $"Hedefe kalan tutar (~{summary.EstimatedMonthsToComplete.Value.ToString("0.#", TurkishCulture)} ay)"
                    : "Hedefe kalan tutar";
            var color = metrics.IsComplete ? Color.FromRgb(34, 197, 94) : Color.FromRgb(79, 110, 247);
            StatusBrush = new SolidColorBrush(color);
            ProgressBrush = new SolidColorBrush(color);
        }

        internal SavingsGoalWriteRecord Record { get; }
        public string Name { get; }
        public string TargetLine { get; }
        public string SavedText { get; }
        public string RemainingText { get; }
        public string PercentageText { get; }
        public double ProgressValue { get; }
        public string StatusText { get; }
        public string ExtraText { get; }
        public Brush StatusBrush { get; }
        public Brush ProgressBrush { get; }
    }
}
