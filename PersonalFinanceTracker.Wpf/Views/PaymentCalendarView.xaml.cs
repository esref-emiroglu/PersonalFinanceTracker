using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

internal sealed record CalendarFilter(string Key, string Label);
internal sealed record OccurrenceRow(RecurringOccurrence Occurrence, string DateDisplay, string PlanName,
    string Type, string Category, string AccountName, string AmountDisplay, string StatusLabel);
internal sealed record CalendarPlanRow(string Name, string Type, string Category, string AmountDisplay, string Frequency, string Status);

public partial class PaymentCalendarView : UserControl
{
    private readonly IFinanceServices _services;
    private readonly PaymentCalendarViewModel _viewModel;
    private bool _hasVisibleRows;
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    public event Action? RecordsChanged;

    public PaymentCalendarView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal PaymentCalendarView(WorkspaceContext workspace, FinanceDatabase? database = null)
        : this(FinanceServiceContainer.CreateForDatabase(database ?? FinanceDatabase.ForApplication(), workspace)) { }

    internal PaymentCalendarView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _viewModel = _services.GetRequiredService<PaymentCalendarViewModel>();
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        _services.AppSecurityService.PrivacyModeChanged += OnPrivacyModeChanged;
        DataContext = _viewModel;
        InitializeComponent();
        FilterBox.ItemsSource = new[]
        {
            new CalendarFilter("upcoming", "Yaklaşan · 7 gün"),
            new CalendarFilter("overdue", "Gecikmiş"),
            new CalendarFilter("month", "Bu ay"),
            new CalendarFilter("plans", "Tüm planlar")
        };
        // The XAML ItemTemplate renders the selected item in the application's dark ComboBox template.
        // DisplayMemberPath and ItemTemplate cannot be set together in WPF.
        FilterBox.SelectedValuePath = nameof(CalendarFilter.Key);
        FilterBox.SelectedValue = "upcoming";
        DeferDateBox.SelectedDate = _viewModel.DeferTargetDate;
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
        if (FilterBox.SelectedValue is string key &&
            !string.Equals(key, _viewModel.SelectedFilterKey, StringComparison.OrdinalIgnoreCase))
        {
            _viewModel.SelectedFilterKey = key;
        }
        else
        {
            _viewModel.Refresh();
        }

        SyncFromViewModel();
    }

    private void FilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized && FilterBox.SelectedValue is string key)
        {
            _viewModel.SelectFilter(key);
            SyncFromViewModel();
        }
    }

    private void OccurrenceGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _viewModel.SelectedOccurrence = (OccurrenceGrid.SelectedItem as OccurrenceRow)?.Occurrence;
        UpdateActionStates();
    }

    private void SyncFromViewModel()
    {
        if (!_viewModel.SupportsRecurringSchema)
        {
            OccurrenceGrid.ItemsSource = null;
            PlansGrid.ItemsSource = null;
            EmptyText.Text = "Ödeme takvimi için şema 4 gerekir. Gerçek veritabanı değiştirilmedi.";
            EmptyText.Visibility = Visibility.Visible;
            SetActions(false);
            return;
        }

        if (_viewModel.SelectedFilterKey == "plans")
        {
            OccurrenceGrid.Visibility = Visibility.Collapsed;
            PlansGrid.Visibility = Visibility.Visible;
            var planRows = _viewModel.AllPlans.Select(plan => new CalendarPlanRow(
                plan.Name,
                plan.Type,
                plan.Category,
                Money(plan.Amount),
                RecurringPlansView.Frequency(plan.Frequency),
                plan.IsCancelled ? "İptal" : plan.IsActive ? "Aktif" : "Duraklatıldı")).ToList();
            PlansGrid.ItemsSource = planRows;
            PlansGrid.Height = Math.Clamp(planRows.Count * 44d + 38d, 120d, 420d);
            EmptyText.Text = planRows.Count == 0 ? "Henüz düzenli işlem planı yok." : string.Empty;
            EmptyText.Visibility = planRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SummaryText.Text = _services.AppSecurityService.IsPrivacyModeEnabled
            ? $"{_viewModel.PendingCount + _viewModel.OverdueCount} bekleyen · ₺ ••••"
            : _viewModel.SummaryText;
            VisibleCountText.Text = _viewModel.VisibleCount.ToString(Tr);
            PendingCountText.Text = "—";
            OverdueCountText.Text = "—";
            CompletedCountText.Text = "—";
            ClearSelectedDetails();
            SetActions(false);
            return;
        }

        var today = DateTime.Today;
        PlansGrid.Visibility = Visibility.Collapsed;
        OccurrenceGrid.Visibility = Visibility.Visible;
        var rows = _viewModel.VisibleOccurrences
            .Select(item => new OccurrenceRow(
                item,
                item.EffectiveDate.ToString("dd.MM.yyyy", Tr),
                item.PlanName,
                item.Type,
                item.Category,
                item.AccountName,
                Money(item.Amount),
                Status(item, today)))
            .ToList();

        OccurrenceGrid.ItemsSource = rows;
        OccurrenceGrid.Height = Math.Clamp(rows.Count * 58d + 38d, 120d, 420d);
        EmptyText.Text = "Bu görünümde ödeme yok.";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VisibleCountText.Text = rows.Count.ToString(Tr);
        PendingCountText.Text = rows.Count(x => x.StatusLabel == "Bekliyor").ToString(Tr);
        OverdueCountText.Text = rows.Count(x => x.StatusLabel == "Gecikti").ToString(Tr);
        CompletedCountText.Text = rows.Count(x => x.StatusLabel == "Ödendi").ToString(Tr);
        SummaryText.Text = _services.AppSecurityService.IsPrivacyModeEnabled
            ? $"{_viewModel.PendingCount + _viewModel.OverdueCount} bekleyen · ₺ ••••"
            : _viewModel.SummaryText;
        StatusText.Text = _viewModel.StatusMessage;
        SetActions(rows.Count > 0);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    internal void OpenOccurrence(int planId, DateTime scheduledDate)
    {
        var key = scheduledDate.Date < DateTime.Today ? "overdue" : "month";
        FilterBox.SelectedValue = key;
        _viewModel.SelectFilter(key);
        SyncFromViewModel();
        var row = (OccurrenceGrid.ItemsSource as IEnumerable<OccurrenceRow>)?
            .FirstOrDefault(x => x.Occurrence.PlanId == planId && x.Occurrence.ScheduledDate.Date == scheduledDate.Date);
        if (row is not null) { OccurrenceGrid.SelectedItem = row; OccurrenceGrid.ScrollIntoView(row); }
    }

    private void Paid_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.SupportsRecurringSchema || OccurrenceGrid.SelectedItem is not OccurrenceRow row) { StatusText.Text = "Önce bekleyen bir ödeme seçin."; return; }
        if (row.Occurrence.PlanId < 0)
        {
            StatusText.Text = row.Occurrence.PlanId <= -1_000_000
                ? "Kredi taksiti veya borç/alacak tahsilatını işlemek için 'Krediler & Borç' ekranını kullanın."
                : "Kredi kartı taksitini ödemek için Hesaplarım ekranından 'Ekstre Öde' düğmesini kullanın.";
            return;
        }
        if (row.Occurrence.Status != RecurrenceOccurrenceStatus.Pending) { StatusText.Text = "Bu ödeme zaten işlendi."; return; }
        if (ThemedMessageDialog.Show(Window.GetWindow(this), $"‘{row.PlanName}’ için {Money(row.Occurrence.Amount)} tutarında {row.Type.ToLowerInvariant()} işlemi oluşturulsun mu?", "Ödeme onayı", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            _viewModel.MarkPaid(row.Occurrence.PlanId, row.Occurrence.ScheduledDate);
            SyncFromViewModel();
        }
        catch (Exception ex) { StatusText.Text = $"Ödeme kaydedilemedi; durum değiştirilmedi: {ex.Message}"; }
    }

    private void Defer_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.SupportsRecurringSchema || OccurrenceGrid.SelectedItem is not OccurrenceRow row || row.Occurrence.Status != RecurrenceOccurrenceStatus.Pending) { StatusText.Text = "Ertelemek için bekleyen bir ödeme seçin."; return; }
        if (row.Occurrence.PlanId < 0) { StatusText.Text = "Kredi kartı taksiti buradan ertelenemez."; return; }
        if (DeferDateBox.SelectedDate is not DateTime date) { StatusText.Text = "Geçerli bir erteleme tarihi seçin."; return; }
        try
        {
            _viewModel.Defer(row.Occurrence.PlanId, row.Occurrence.ScheduledDate, date);
            SyncFromViewModel();
        }
        catch (Exception ex) { StatusText.Text = $"Ödeme ertelenemedi: {ex.Message}"; }
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.SupportsRecurringSchema || OccurrenceGrid.SelectedItem is not OccurrenceRow row || row.Occurrence.Status != RecurrenceOccurrenceStatus.Pending) { StatusText.Text = "Atlamak için bekleyen bir ödeme seçin."; return; }
        if (row.Occurrence.PlanId < 0) { StatusText.Text = "Kredi kartı taksiti buradan atlanamaz."; return; }
        if (ThemedMessageDialog.Show(Window.GetWindow(this), $"‘{row.PlanName}’ ödemesini bu dönem için atlamak istiyor musunuz?", "Ödeme dönemini atla", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            _viewModel.Skip(row.Occurrence.PlanId, row.Occurrence.ScheduledDate);
            SyncFromViewModel();
        }
        catch (Exception ex) { StatusText.Text = $"Dönem atlanamadı: {ex.Message}"; }
    }

    private void SetActions(bool enabled)
    {
        _hasVisibleRows = enabled && FilterBox.SelectedValue?.ToString() != "plans";
        UpdateActionStates();
    }

    private void UpdateActionStates()
    {
        var row = OccurrenceGrid.SelectedItem as OccurrenceRow;
        var hasSelected = row is not null;
        var isRecurringPlan = row is not null && row.Occurrence.PlanId > 0;
        var pendingSelected = row is not null && row.Occurrence.Status == RecurrenceOccurrenceStatus.Pending;
        if (hasSelected)
        {
            SelectedPlanName.Text = row!.PlanName;
            SelectedDateText.Text = row.DateDisplay;
            SelectedAmountText.Text = row.AmountDisplay;
            SelectedCategoryText.Text = string.IsNullOrWhiteSpace(row.Category) ? "—" : row.Category;
            SelectedAccountText.Text = string.IsNullOrWhiteSpace(row.AccountName) ? "—" : row.AccountName;
            SelectedStatusText.Text = row.StatusLabel;
            DetailEmptyText.Visibility = Visibility.Collapsed;
        }
        else ClearSelectedDetails();
        PaidButton.IsEnabled = DeferButton.IsEnabled = SkipButton.IsEnabled = _hasVisibleRows && pendingSelected && isRecurringPlan;
    }

    private void ClearSelectedDetails()
    {
        SelectedPlanName.Text = "Ödeme seçilmedi";
        SelectedDateText.Text = SelectedAmountText.Text = SelectedCategoryText.Text = SelectedAccountText.Text = SelectedStatusText.Text = "—";
        DetailEmptyText.Visibility = Visibility.Visible;
    }
    private static string Status(RecurringOccurrence item, DateTime today) => item.Status switch { RecurrenceOccurrenceStatus.Paid => "Ödendi", RecurrenceOccurrenceStatus.Skipped => "Atlandı", _ => item.EffectiveDate.Date < today.Date ? "Gecikti" : "Bekliyor" };
    private string Money(decimal value) => _services.AppSecurityService.IsPrivacyModeEnabled ? "₺ ••••" : value.ToString("C2", Tr);
}
