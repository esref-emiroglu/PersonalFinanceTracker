using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

internal sealed record RecurringPlanRow(RecurringPlan Plan, string Name, string Type, string Category,
    string AmountDisplay, string FrequencyLabel, string NextDateDisplay, string StatusLabel)
{
    public string PauseLabel => Plan.IsActive ? "Ⅱ" : "▶";
    public string PauseToolTip => Plan.IsActive ? "Planı duraklat" : "Planı yeniden etkinleştir";
    public bool CanEdit => !Plan.IsCancelled;
    public bool CanPauseResume => !Plan.IsCancelled;
    public bool CanCancel => !Plan.IsCancelled;
}

public partial class RecurringPlansView : UserControl
{
    private readonly IFinanceServices _services;
    private readonly RecurringPlansViewModel _viewModel;
    public event Action? RecordsChanged;

    public RecurringPlansView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal RecurringPlansView(WorkspaceContext workspace, FinanceDatabase? database = null)
        : this(FinanceServiceContainer.CreateForDatabase(database ?? FinanceDatabase.ForApplication(), workspace)) { }

    internal RecurringPlansView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _viewModel = _services.GetRequiredService<RecurringPlansViewModel>();
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        _services.AppSecurityService.PrivacyModeChanged += OnPrivacyModeChanged;
        DataContext = _viewModel;
        InitializeComponent();
        Refresh();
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
        _viewModel.Refresh();
        SyncFromViewModel();
    }

    private void SyncFromViewModel()
    {
        if (!_viewModel.SupportsRecurringSchema)
        {
            PlansGrid.ItemsSource = null;
            EmptyText.Text = "Düzenli işlemler için şema 4 gerekir. Gerçek veritabanına otomatik geçiş yapılmadı; bu ekran yalnızca açıkça yükseltilmiş test kopyasında kullanılabilir.";
            EmptyState.Visibility = Visibility.Visible;
            if (EmptyNewPlanButton is not null) EmptyNewPlanButton.Visibility = Visibility.Collapsed;
            NewPlanButton.IsEnabled = false;
            PostDuePlansButton.IsEnabled = false;
            StatusText.Text = _viewModel.StatusMessage;
            return;
        }

        var rows = _viewModel.Plans.Select(s => new RecurringPlanRow(
            s.Plan,
            s.Plan.Name,
            s.Plan.Type,
            s.Plan.Category,
            Money(s.Plan.Amount),
            Frequency(s.Plan.Frequency),
            s.NextScheduledDate is { } d ? d.ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("tr-TR")) : "—",
            s.StatusLabel)).ToList();

        PlansGrid.ItemsSource = rows;
        PlansGrid.Height = Math.Clamp(rows.Count * 50d + 42d, 120d, 470d);
        ActiveCountText.Text = _viewModel.ActivePlanCount.ToString(CultureInfo.GetCultureInfo("tr-TR"));
        MonthlyIncomeText.Text = Money(_viewModel.MonthlyPlannedIncome);
        MonthlyExpenseText.Text = Money(_viewModel.MonthlyPlannedExpense);
        EmptyState.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (EmptyNewPlanButton is not null)
            EmptyNewPlanButton.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NewPlanButton.IsEnabled = true;
        PostDuePlansButton.IsEnabled = _viewModel.DuePendingCount > 0;
        PostDuePlansButton.Content = _viewModel.DuePendingCount > 0
            ? $"Vadesi Gelenleri İşle ({_viewModel.DuePendingCount})"
            : "Vadesi Gelenleri İşle";
        StatusText.Text = _viewModel.StatusMessage;
    }

    private void NewPlan_Click(object sender, RoutedEventArgs e) => OpenEditor(null);

    private void PostDuePlans_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.PostDuePlans();
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Vadesi gelen planlar işlenemedi: {ex.Message}";
        }
    }

    private void EditRow_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPlan(sender, out var row)) OpenEditor(row.Plan);
        else StatusText.Text = "Düzenlemek için bir plan seçin.";
    }
    private void PauseRow_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPlan(sender, out _)) PauseResume_Click(sender, e);
        else StatusText.Text = "Durumunu değiştirmek için bir plan seçin.";
    }
    private void CancelRow_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPlan(sender, out _)) Cancel_Click(sender, e);
        else StatusText.Text = "İptal etmek için bir plan seçin.";
    }

    private bool SelectPlan(object sender, out RecurringPlanRow row)
    {
        if (sender is Button { Tag: RecurringPlanRow selected })
        {
            row = selected;
            PlansGrid.SelectedItem = selected;
            return true;
        }
        row = null!;
        return false;
    }

    private void OpenEditor(RecurringPlan? plan)
    {
        if (!_viewModel.SupportsRecurringSchema) { StatusText.Text = "Bu veritabanı sürümünde düzenli işlem desteği yok."; return; }
        if (plan?.IsCancelled == true) { StatusText.Text = "İptal edilen plan düzenlenemez."; return; }
        var dialog = new RecurringPlanEntryWindow(
            _viewModel.EligibleAccounts,
            plan,
            _viewModel.LoadCustomCategories(),
            _services.LocalizationService.CurrentLanguageCode)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        try
        {
            if (plan is null) _viewModel.CreatePlan(dialog.Result);
            else _viewModel.UpdatePlan(plan.Id, dialog.Result);
            SyncFromViewModel();
        }
        catch (Exception ex) { StatusText.Text = $"Plan kaydedilemedi: {ex.Message}"; }
    }

    private void PauseResume_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.SupportsRecurringSchema || PlansGrid.SelectedItem is not RecurringPlanRow row) { StatusText.Text = "Önce bir plan seçin."; return; }
        try
        {
            _viewModel.ToggleActive(row.Plan.Id);
            SyncFromViewModel();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.SupportsRecurringSchema || PlansGrid.SelectedItem is not RecurringPlanRow row) { StatusText.Text = "Önce bir plan seçin."; return; }
        if (row.Plan.IsCancelled) { StatusText.Text = "Bu plan zaten iptal edilmiş."; return; }
        if (ThemedMessageDialog.Show(Window.GetWindow(this), $"‘{row.Name}’ planını iptal etmek istiyor musunuz? Geçmiş ödeme kayıtları korunur.", "Planı iptal et", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            _viewModel.CancelPlan(row.Plan.Id);
            SyncFromViewModel();
        }
        catch (Exception ex) { StatusText.Text = $"Plan iptal edilemedi: {ex.Message}"; }
    }

    internal static string Frequency(RecurrenceFrequency frequency) => RecurringPlansViewModel.FrequencyLabel(frequency);
    private string Money(decimal amount) => _services.AppSecurityService.IsPrivacyModeEnabled
        ? "₺ ••••"
        : amount.ToString("C2", CultureInfo.GetCultureInfo("tr-TR"));
}
