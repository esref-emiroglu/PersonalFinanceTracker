using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class InvestmentTransactionEntryWindow : Window
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly InvestmentHolding _holding;
    private bool _ready;

    internal InvestmentTransactionInput? Result { get; private set; }

    internal InvestmentTransactionEntryWindow(InvestmentHolding holding, IReadOnlyList<FinancialAccount> eligibleAccounts)
    {
        _holding = holding ?? throw new ArgumentNullException(nameof(holding));
        ArgumentNullException.ThrowIfNull(eligibleAccounts);
        InitializeComponent();

        DialogSubtitle.Text = $"{holding.Symbol} ({holding.Name}) · Mevcut: {holding.Quantity:0.######} adet · Ort. {FormatMoney(holding.AverageCost, holding.CurrencyCode)}";

        foreach (var type in InvestmentTransactionTypes.All)
        {
            TransactionTypeBox.Items.Add(new TransactionTypeOption(type, InvestmentTransactionTypes.ToLabel(type)));
        }
        TransactionTypeBox.SelectedIndex = 0;

        TransactionDateBox.SelectedDate = DateTime.Today;
        UnitPriceBox.Text = holding.CurrentPrice.ToString("0.####", Tr);

        AccountBox.Items.Add(new AccountOption(null, "Hesap bağlama (yalnızca portföy)"));
        foreach (var account in eligibleAccounts)
        {
            AccountBox.Items.Add(new AccountOption(account.Id, $"{account.Name} ({account.PrimaryValue})"));
        }
        AccountBox.SelectedIndex = 0;

        _ready = true;
        UpdateModeUi();
        UpdateLivePreview();

        var workArea = SystemParameters.WorkArea;
        MinHeight = Math.Min(520, Math.Max(420, workArea.Height - 40));
        MinWidth = Math.Min(480, Math.Max(380, workArea.Width - 40));
        MaxHeight = Math.Max(MinHeight, workArea.Height - 40);
        MaxWidth = Math.Max(MinWidth, Math.Min(620, workArea.Width - 40));
        Width = Math.Min(Width, MaxWidth);

        Loaded += (_, _) =>
        {
            QuantityBox.Focus();
            QuantityBox.SelectAll();
        };
    }

    private InvestmentTransactionType SelectedType =>
        (TransactionTypeBox.SelectedItem as TransactionTypeOption)?.Type ?? InvestmentTransactionType.Buy;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void TransactionType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        UpdateModeUi();
        UpdateLivePreview();
    }

    private void NumericInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (_ready)
            UpdateLivePreview();
    }

    private void UpdateModeUi()
    {
        var type = SelectedType;
        var isDividend = type == InvestmentTransactionType.Dividend;

        TradeFieldsGrid.Visibility = isDividend ? Visibility.Collapsed : Visibility.Visible;
        DividendFieldsPanel.Visibility = isDividend ? Visibility.Visible : Visibility.Collapsed;

        FeeLabelText.Text = isDividend ? "STOPAJ / KESİNTİ" : "KOMİSYON / MASRAF";
        AccountLabelText.Text = type == InvestmentTransactionType.Buy
            ? "HESAPTAN DÜŞ (İSTEĞE BAĞLI)"
            : "HESABA AKTAR (İSTEĞE BAĞLI)";
        SaveButton.Content = type switch
        {
            InvestmentTransactionType.Buy => "Alım Kaydet",
            InvestmentTransactionType.Sell => "Satış Kaydet",
            _ => "Temettü Kaydet"
        };
    }

    private void UpdateLivePreview()
    {
        if (!IsInitialized) return;

        var type = SelectedType;
        PreviewCashFlowLabel.Text = type == InvestmentTransactionType.Buy ? "HESAP ÇIKIŞI" : "NET NAKİT GİRİŞİ";
        PreviewRealizedLabel.Text = type switch
        {
            InvestmentTransactionType.Buy => "YENİ ORT. MALİYET",
            InvestmentTransactionType.Sell => "GERÇEKLEŞEN K/Z",
            _ => "NET TEMETTÜ"
        };

        if (!TryBuildInput(out var input, out var previewError))
        {
            PreviewCashFlowText.Text = "—";
            PreviewPositionText.Text = $"{_holding.Quantity.ToString("0.######", Tr)} adet";
            PreviewRealizedText.Text = previewError ?? "—";
            PreviewRealizedText.Foreground = previewError is not null
                ? (Brush)FindResource("Theme.Expense")
                : (Brush)FindResource("Theme.TextSecondary");
            return;
        }

        try
        {
            var sim = InvestmentTransactionCalculator.Simulate(_holding, input!);
            PreviewCashFlowText.Text = FormatMoney(sim.TotalAmount, _holding.CurrencyCode);
            PreviewPositionText.Text = $"{sim.NewQuantity.ToString("0.######", Tr)} adet";

            switch (type)
            {
                case InvestmentTransactionType.Buy:
                    PreviewRealizedText.Text = FormatMoney(sim.NewAverageCost, _holding.CurrencyCode);
                    PreviewRealizedText.Foreground = (Brush)FindResource("Theme.TextPrimary");
                    break;
                case InvestmentTransactionType.Sell:
                {
                    var sign = sim.RealizedProfitLoss > 0m ? "+" : string.Empty;
                    PreviewRealizedText.Text = $"{sign}{FormatMoney(sim.RealizedProfitLoss, _holding.CurrencyCode)}";
                    PreviewRealizedText.Foreground = sim.RealizedProfitLoss >= 0m
                        ? (Brush)FindResource("Theme.Income")
                        : (Brush)FindResource("Theme.Expense");
                    break;
                }
                case InvestmentTransactionType.Dividend:
                    PreviewRealizedText.Text = $"+{FormatMoney(sim.TotalAmount, _holding.CurrencyCode)}";
                    PreviewRealizedText.Foreground = (Brush)FindResource("Theme.Income");
                    break;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            PreviewCashFlowText.Text = "—";
            PreviewPositionText.Text = $"{_holding.Quantity.ToString("0.######", Tr)} adet";
            PreviewRealizedText.Text = ex.Message;
            PreviewRealizedText.Foreground = (Brush)FindResource("Theme.Expense");
        }
    }

    private bool TryBuildInput(out InvestmentTransactionInput? input, out string? error)
    {
        input = null;
        error = null;

        var type = SelectedType;
        if (!TurkishAmountParser.TryParse(FeeBox.Text, out var fee) || fee < 0m)
        {
            return false;
        }

        var date = TransactionDateBox.SelectedDate?.Date ?? DateTime.Today;
        var accountId = (AccountBox.SelectedItem as AccountOption)?.AccountId;
        var notes = (NotesBox.Text ?? string.Empty).Trim();

        if (type == InvestmentTransactionType.Dividend)
        {
            if (!TurkishAmountParser.TryParse(GrossDividendBox.Text, out var gross) || gross <= 0m)
                return false;

            input = new InvestmentTransactionInput(_holding.Id, type, 0m, 0m, fee, accountId, date, notes, gross);
            return true;
        }

        if (!TurkishAmountParser.TryParse(QuantityBox.Text, out var quantity) || quantity <= 0m
            || !TurkishAmountParser.TryParse(UnitPriceBox.Text, out var unitPrice) || unitPrice <= 0m)
        {
            return false;
        }

        if (type == InvestmentTransactionType.Sell && quantity > _holding.Quantity)
        {
            error = "Mevcut adedi aşıyor";
            return false;
        }

        input = new InvestmentTransactionInput(_holding.Id, type, quantity, unitPrice, fee, accountId, date, notes);
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        if (!TurkishAmountParser.TryParse(FeeBox.Text, out var fee) || fee < 0m)
        {
            ShowError("Komisyon / kesinti tutarı 0 veya pozitif geçerli bir sayı olmalıdır.");
            FeeBox.Focus();
            return;
        }

        var type = SelectedType;
        var date = TransactionDateBox.SelectedDate?.Date ?? DateTime.Today;
        var accountId = (AccountBox.SelectedItem as AccountOption)?.AccountId;
        var notes = (NotesBox.Text ?? string.Empty).Trim();

        InvestmentTransactionInput candidate;
        if (type == InvestmentTransactionType.Dividend)
        {
            if (!TurkishAmountParser.TryParse(GrossDividendBox.Text, out var gross) || gross <= 0m)
            {
                ShowError("Sıfırdan büyük geçerli bir brüt temettü tutarı girin.");
                GrossDividendBox.Focus();
                return;
            }
            candidate = new InvestmentTransactionInput(_holding.Id, type, 0m, 0m, fee, accountId, date, notes, gross);
        }
        else
        {
            if (!TurkishAmountParser.TryParse(QuantityBox.Text, out var quantity) || quantity <= 0m)
            {
                ShowError("Sıfırdan büyük geçerli bir adet / miktar girin.");
                QuantityBox.Focus();
                return;
            }
            if (!TurkishAmountParser.TryParse(UnitPriceBox.Text, out var unitPrice) || unitPrice <= 0m)
            {
                ShowError("Sıfırdan büyük geçerli bir birim fiyat girin.");
                UnitPriceBox.Focus();
                return;
            }
            candidate = new InvestmentTransactionInput(_holding.Id, type, quantity, unitPrice, fee, accountId, date, notes);
        }

        try
        {
            InvestmentTransactionCalculator.Simulate(_holding, candidate);
            Result = candidate;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ShowError(ex.Message);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static string FormatMoney(decimal amount, string currency) =>
        currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? amount.ToString("C2", Tr)
            : $"{amount.ToString("N2", Tr)} {currency}";

    private sealed record TransactionTypeOption(InvestmentTransactionType Type, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record AccountOption(int? AccountId, string Label)
    {
        public override string ToString() => Label;
    }
}
