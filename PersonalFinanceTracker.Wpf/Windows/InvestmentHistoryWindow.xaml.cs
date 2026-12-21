using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class InvestmentHistoryWindow : Window
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly InvestmentTransactionStore _transactionStore;
    private List<InvestmentTransaction> _all = [];
    private Dictionary<int, string> _accountNames = [];
    private bool _filtersReady;

    public event Action? RecordsChanged;

    internal InvestmentHistoryWindow(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _transactionStore = new InvestmentTransactionStore(database, workspaceId);

        InitializeComponent();

        TypeFilter.Items.Add(new TypeFilterOption(null, "Tüm işlemler"));
        foreach (var type in InvestmentTransactionTypes.All)
        {
            TypeFilter.Items.Add(new TypeFilterOption(type, InvestmentTransactionTypes.ToLabel(type)));
        }
        TypeFilter.SelectedIndex = 0;
        _filtersReady = true;

        Refresh();
    }

    public void Refresh()
    {
        try
        {
            _all = _transactionStore.Load().ToList();
            _accountNames = _database.SupportsAccountsSchema()
                ? new FinancialAccountStore(_database, _workspaceId).Load(includeArchived: true).ToDictionary(a => a.Id, a => a.Name)
                : [];

            RenderSummary();
            ApplyFilters();
            StatusText.Text = _all.Count == 0
                ? "Henüz alım, satım veya temettü işlemi kaydedilmedi."
                : "Yalnızca pozisyonun son aktif alım/satım işlemi veya herhangi bir aktif temettü işlemi iptal edilebilir.";
        }
        catch (Exception ex)
        {
            _all = [];
            HistoryGrid.ItemsSource = null;
            EmptyStateText.Visibility = Visibility.Visible;
            RealizedSummaryText.Text = "İşlem geçmişi okunamadı.";
            StatusText.Text = ex is FileNotFoundException ? ex.Message : $"İşlem geçmişi yüklenemedi: {ex.Message}";
        }
    }

    private void RenderSummary()
    {
        var summaries = InvestmentTransactionAnalytics.SummarizeByCurrency(_all);
        if (summaries.Count == 0)
        {
            RealizedSummaryText.Text = "Henüz aktif gerçekleşmiş kâr/zarar veya temettü kaydı yok.";
            return;
        }

        RealizedSummaryText.Text = string.Join("   |   ", summaries.Select(s =>
        {
            var sign = s.RealizedTradeProfitLoss > 0m ? "+" : string.Empty;
            return $"{s.CurrencyCode}: Gerçekleşen K/Z {sign}{FormatMoney(s.RealizedTradeProfitLoss, s.CurrencyCode)} · Temettü {FormatMoney(s.TotalDividends, s.CurrencyCode)}";
        }));
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_filtersReady)
            ApplyFilters();
    }

    private void ApplyFilters()
    {
        if (HistoryGrid is null) return;

        var query = (SearchBox.Text ?? string.Empty).Trim();
        var selectedType = (TypeFilter.SelectedItem as TypeFilterOption)?.Type;

        var filtered = _all.Where(t =>
            (selectedType is null || t.TransactionType == selectedType.Value)
            && (query.Length == 0
                || t.Symbol.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || t.HoldingName.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();

        HistoryGrid.ItemsSource = filtered.Select(ToRow).ToList();
        CountText.Text = $"{filtered.Count:N0} işlem";
        EmptyStateText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private HistoryRowVm ToRow(InvestmentTransaction tx)
    {
        var canCancel = InvestmentTransactionAnalytics.CanCancel(tx, _all);
        var accountName = tx.AccountId.HasValue
            ? (_accountNames.TryGetValue(tx.AccountId.Value, out var name) ? name : $"Hesap #{tx.AccountId.Value}")
            : "Hesapsız";

        var (pillBg, pillFg) = tx.TransactionType switch
        {
            InvestmentTransactionType.Buy => (new SolidColorBrush(Color.FromRgb(29, 51, 102)), new SolidColorBrush(Color.FromRgb(147, 197, 253))),
            InvestmentTransactionType.Sell => (new SolidColorBrush(Color.FromRgb(64, 46, 16)), new SolidColorBrush(Color.FromRgb(250, 204, 21))),
            _ => (new SolidColorBrush(Color.FromRgb(18, 52, 44)), new SolidColorBrush(Color.FromRgb(34, 217, 155)))
        };

        string realizedDisplay;
        Brush realizedBrush;
        if (tx.TransactionType == InvestmentTransactionType.Sell)
        {
            var sign = tx.RealizedProfitLoss > 0m ? "+" : string.Empty;
            realizedDisplay = $"{sign}{FormatMoney(tx.RealizedProfitLoss, tx.CurrencyCode)}";
            realizedBrush = tx.RealizedProfitLoss >= 0m
                ? (Brush)FindResource("Theme.Income")
                : (Brush)FindResource("Theme.Expense");
        }
        else if (tx.TransactionType == InvestmentTransactionType.Dividend)
        {
            realizedDisplay = $"+{FormatMoney(tx.TotalAmount, tx.CurrencyCode)}";
            realizedBrush = (Brush)FindResource("Theme.Income");
        }
        else
        {
            realizedDisplay = "—";
            realizedBrush = (Brush)FindResource("Theme.TextMuted");
        }

        var cancelTooltip = tx.IsCancelled
            ? "Bu işlem zaten iptal edildi."
            : canCancel
                ? "İşlemi iptal et ve varsa pozisyon ile hesap etkisini geri al"
                : "Bu varlıkta daha yeni aktif alım/satım işlemi var; önce en son işlemi iptal edin.";

        return new HistoryRowVm(
            tx,
            tx.TransactionDate.ToString("dd.MM.yyyy", Tr),
            tx.Symbol,
            tx.HoldingName,
            tx.TypeLabel,
            tx.TransactionType == InvestmentTransactionType.Dividend ? "—" : tx.Quantity.ToString("0.######", Tr),
            tx.TransactionType == InvestmentTransactionType.Dividend ? "—" : FormatMoney(tx.UnitPrice, tx.CurrencyCode),
            FormatMoney(tx.Fee, tx.CurrencyCode),
            FormatMoney(tx.TotalAmount, tx.CurrencyCode),
            realizedDisplay,
            accountName,
            tx.IsCancelled ? "İptal" : "Aktif",
            canCancel,
            cancelTooltip,
            pillBg,
            pillFg,
            realizedBrush);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void CancelTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HistoryRowVm row }) return;

        var confirm = ThemedMessageDialog.Show(
            this,
            $"{row.Symbol} için {row.DateDisplay} tarihli {row.TypeLabel} işlemini ({row.TotalAmountDisplay}) iptal etmek istediğinize emin misiniz?\n\nPozisyon adedi/maliyeti ve bağlı hesap bakiyesi önceki durumuna geri alınacaktır.",
            "İşlemi İptal Et",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            _transactionStore.Cancel(row.Transaction.Id);
            Refresh();
            RecordsChanged?.Invoke();
            StatusText.Text = $"{row.Symbol} {row.TypeLabel.ToLower(Tr)} işlemi iptal edildi.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"İşlem iptal edilemedi.\n\n{ex.Message}",
                "İşlemi İptal Et", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private static string FormatMoney(decimal amount, string currency) =>
        currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? amount.ToString("C2", Tr)
            : $"{amount.ToString("N2", Tr)} {currency}";

    private sealed record TypeFilterOption(InvestmentTransactionType? Type, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record HistoryRowVm(
        InvestmentTransaction Transaction,
        string DateDisplay,
        string Symbol,
        string HoldingName,
        string TypeLabel,
        string QuantityDisplay,
        string UnitPriceDisplay,
        string FeeDisplay,
        string TotalAmountDisplay,
        string RealizedDisplay,
        string AccountDisplay,
        string StatusLabel,
        bool CanCancel,
        string CancelTooltip,
        Brush TypePillBackground,
        Brush TypePillForeground,
        Brush RealizedBrush);
}
