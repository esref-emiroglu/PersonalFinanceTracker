using System.Windows.Input;

namespace PersonalFinanceTracker.Core;

internal sealed class AlertCenterViewModel : ObservableObject
{
    private readonly IFinanceServices _services;
    private IReadOnlyList<ProactiveAlert> _alerts = [];
    private int _unreadCount;
    private int _criticalCount;
    private string _statusMessage = string.Empty;

    internal AlertCenterViewModel(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        RefreshCommand = new RelayCommand(() => Refresh());
        MarkAsReadCommand = new RelayCommand<string>(key =>
        {
            if (!string.IsNullOrWhiteSpace(key))
                MarkAsRead(key);
        });
        SnoozeAlertCommand = new RelayCommand<(string Key, int Days)>(pair =>
        {
            if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Days > 0)
                SnoozeAlert(pair.Key, TimeSpan.FromDays(pair.Days));
        });
        MarkAllAsReadCommand = new RelayCommand(MarkAllAsRead);
    }

    public event Action? AlertsChanged;

    public IReadOnlyList<ProactiveAlert> Alerts => _alerts;

    public int UnreadCount
    {
        get => _unreadCount;
        private set
        {
            if (SetProperty(ref _unreadCount, value))
                OnPropertyChanged(nameof(HasUnreadAlerts));
        }
    }

    public bool HasUnreadAlerts => _unreadCount > 0;

    public int CriticalCount
    {
        get => _criticalCount;
        private set => SetProperty(ref _criticalCount, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public RelayCommand<string> MarkAsReadCommand { get; }
    public RelayCommand<(string Key, int Days)> SnoozeAlertCommand { get; }
    public ICommand MarkAllAsReadCommand { get; }

    public void Refresh(DateTime? referenceLocal = null)
    {
        try
        {
            var list = _services.CreateAlertCenterService().EvaluateAlerts(referenceLocal);
            _alerts = list;
            UnreadCount = list.Count(a => !a.IsRead);
            CriticalCount = list.Count(a => a.Severity == AlertSeverity.Critical && !a.IsRead);
            StatusMessage = list.Count == 0
                ? "Şu anda dikkat gerektiren aktif bildirim bulunmuyor."
                : $"{list.Count} bildirim ({UnreadCount} okunmamış)";
            OnPropertyChanged(nameof(Alerts));
        }
        catch (Exception ex)
        {
            _alerts = [];
            UnreadCount = CriticalCount = 0;
            StatusMessage = $"Bildirimler taranamadı: {ex.Message}";
            OnPropertyChanged(nameof(Alerts));
        }
    }

    public void MarkAsRead(string alertKey)
    {
        _services.CreateAlertCenterService().MarkAsRead(alertKey);
        Refresh();
        AlertsChanged?.Invoke();
    }

    public void SnoozeAlert(string alertKey, TimeSpan duration, DateTime? referenceLocal = null)
    {
        _services.CreateAlertCenterService().SnoozeAlert(alertKey, duration, referenceLocal);
        Refresh(referenceLocal);
        AlertsChanged?.Invoke();
    }

    public void MarkAllAsRead()
    {
        if (_alerts.Count == 0) return;
        _services.CreateAlertCenterService().MarkAllAsRead(_alerts.Select(a => a.AlertKey));
        Refresh();
        AlertsChanged?.Invoke();
    }
}
