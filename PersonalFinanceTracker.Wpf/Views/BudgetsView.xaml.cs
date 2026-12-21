using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class BudgetsView : UserControl
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private bool _periodReady;
    private readonly IFinanceServices _services;
    private readonly BudgetsViewModel _viewModel;

    public event Action? RecordsChanged;

    public BudgetsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal BudgetsView(WorkspaceContext workspaceContext, FinanceDatabase? database = null)
        : this(FinanceServiceContainer.CreateForDatabase(database ?? FinanceDatabase.ForApplication(), workspaceContext)) { }

    internal BudgetsView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _viewModel = _services.GetRequiredService<BudgetsViewModel>();
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        DataContext = _viewModel;
        InitializeComponent();
        MonthPicker.ItemsSource = Enumerable.Range(1, 12)
            .Select(month => Tr.DateTimeFormat.GetMonthName(month))
            .ToList();
        var thisYear = DateTime.Today.Year;
        YearPicker.ItemsSource = Enumerable.Range(thisYear - 5, 8).ToList();
        MonthPicker.SelectedIndex = _viewModel.SelectedMonth - 1;
        YearPicker.SelectedItem = _viewModel.SelectedYear;
        _periodReady = true;
        Refresh();
    }

    private void OnViewModelRecordsChanged() => RecordsChanged?.Invoke();

    internal void DetachEvents() => _viewModel.RecordsChanged -= OnViewModelRecordsChanged;

    public void Refresh()
    {
        if (!_periodReady || YearPicker.SelectedItem is not int year || MonthPicker.SelectedIndex < 0)
            return;

        var month = MonthPicker.SelectedIndex + 1;
        SelectedPeriodLabel.Text = new DateTime(year, month, 1).ToString("MMMM yyyy", Tr);
        ErrorText.Visibility = Visibility.Collapsed;

        _viewModel.SetPeriod(year, month);
        if (_viewModel.LoadErrorMessage is not null)
        {
            BudgetList.ItemsSource = null;
            EmptyState.Visibility = Visibility.Collapsed;
            TotalBudgetText.Text = SpentBudgetText.Text = RemainingBudgetText.Text = "—";
            BudgetCountText.Text = _viewModel.StatusMessage;
            ErrorText.Text = _viewModel.LoadErrorMessage;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var rows = _viewModel.Budgets.Select(summary => new BudgetCardRow(summary, Money)).ToList();
        BudgetList.ItemsSource = rows;
        TotalBudgetText.Text = Money(_viewModel.TotalBudget);
        SpentBudgetText.Text = Money(_viewModel.TotalSpent);
        RemainingBudgetText.Text = Money(_viewModel.TotalRemaining);
        RemainingBudgetText.Foreground = _viewModel.TotalBudget > 0
            ? BrushFor(_viewModel.TotalSpent, _viewModel.TotalBudget)
            : (Brush)FindResource("Theme.Muted");
        BudgetCountText.Text = _viewModel.StatusMessage;
        BudgetList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PeriodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_periodReady) Refresh();
    }

    private void NewBudget_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetPeriod(out var year, out var month)) return;
        try
        {
            var categories = _viewModel.LoadCategories();
            var dialog = new BudgetEntryWindow(categories, year, month) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            _viewModel.AddBudget(dialog.Result);
            Refresh();
            ThemedMessageDialog.Show(Window.GetWindow(this), "Bütçe başarıyla oluşturuldu.", "Kayıt tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowWriteError("Bütçe oluşturulamadı", ex);
        }
    }

    private void EditBudget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BudgetCardRow row }) return;
        try
        {
            var categories = _viewModel.LoadCategories();
            var dialog = new BudgetEntryWindow(categories, row.Record.Year, row.Record.Month, row.Record)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            _viewModel.UpdateBudget(dialog.Result);
            Refresh();
            ThemedMessageDialog.Show(Window.GetWindow(this), "Bütçe başarıyla güncellendi.", "Düzenleme tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowWriteError("Bütçe güncellenemedi", ex);
        }
    }

    private void DeleteBudget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BudgetCardRow row }) return;
        var owner = Window.GetWindow(this);
        var confirmation = new BudgetConfirmWindow(row.Record) { Owner = owner };
        if (confirmation.ShowDialog() != true) return;

        try
        {
            _viewModel.DeleteBudget(row.Record.Id);
            Refresh();
            ThemedMessageDialog.Show(owner, "Bütçe başarıyla silindi.", "Silme tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowWriteError("Bütçe silinemedi", ex);
        }
    }

    private bool TryGetPeriod(out int year, out int month)
    {
        month = MonthPicker.SelectedIndex + 1;
        if (YearPicker.SelectedItem is int selectedYear && month is >= 1 and <= 12)
        {
            year = selectedYear;
            return true;
        }
        year = 0;
        ThemedMessageDialog.Show(Window.GetWindow(this), "Önce geçerli bir ay ve yıl seçin.", "Dönem seçimi", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void ShowWriteError(string title, Exception ex)
    {
        var message = ex switch
        {
            FileNotFoundException => "Veritabanı bulunamadı. Hiçbir kayıt değiştirilmedi.",
            IOException => $"Güvenli veritabanı yedeği oluşturulamadı. Hiçbir kayıt değiştirilmedi.\n\n{ex.Message}",
            InvalidOperationException => ex.Message,
            ArgumentException or ArgumentOutOfRangeException => ex.Message,
            _ => $"İşlem tamamlanamadı. Veritabanı değiştirilmemiş olabilir.\n\n{ex.Message}"
        };
        ThemedMessageDialog.Show(Window.GetWindow(this), message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private string Money(decimal amount) => _services.AppSecurityService.IsPrivacyModeEnabled
        ? _services.AppSecurityService.FormatMoney(amount, "TRY")
        : amount.ToString("C2", Tr);

    private static Brush BrushForStatus(BudgetHealthStatus status) => status switch
    {
        BudgetHealthStatus.Exceeded => new SolidColorBrush(Color.FromRgb(248, 113, 113)),
        BudgetHealthStatus.Warning => new SolidColorBrush(Color.FromRgb(217, 155, 38)),
        _ => new SolidColorBrush(Color.FromRgb(52, 211, 153))
    };

    private static Brush BrushFor(decimal spent, decimal limit)
    {
        if (limit <= 0 || spent >= limit) return new SolidColorBrush(Color.FromRgb(248, 113, 113));
        var usage = spent / limit * 100m;
        if (usage >= 80m) return new SolidColorBrush(Color.FromRgb(217, 155, 38));
        return new SolidColorBrush(Color.FromRgb(52, 211, 153));
    }

    private sealed class BudgetCardRow
    {
        public BudgetCardRow(BudgetItemSummary summary, Func<decimal, string> moneyFormatter)
        {
            var budget = summary.Budget;
            Record = new BudgetWriteRecord(budget.Id, budget.Category, summary.Year, summary.Month, budget.LimitAmount);
            Category = budget.Category;
            LimitText = moneyFormatter(budget.LimitAmount);
            SpentText = moneyFormatter(budget.SpentAmount);
            RemainingText = moneyFormatter(summary.RemainingAmount);
            Progress = (double)Math.Clamp(summary.UsagePercent, 0m, 100m);
            UsageText = $"{summary.UsagePercent:0}%";
            ProgressBrush = BrushForStatus(summary.Status);
            StatusText = summary.Status switch
            {
                BudgetHealthStatus.Exceeded => "Bütçe aşıldı",
                BudgetHealthStatus.Warning => "Uyarı (%80+)",
                _ => "Bütçe durumu"
            };
        }

        public BudgetWriteRecord Record { get; }
        public string Category { get; }
        public string LimitText { get; }
        public string SpentText { get; }
        public string RemainingText { get; }
        public string UsageText { get; }
        public double Progress { get; }
        public Brush ProgressBrush { get; }
        public string StatusText { get; }
    }
}
