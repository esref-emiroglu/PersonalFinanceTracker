using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

public partial class AccountMovementEntryWindow : Window
{
    private readonly IReadOnlyList<FinancialAccount> _accounts;
    private readonly IReadOnlyList<ExchangeRateQuote> _exchangeRates;
    private readonly AccountMovementType _type;
    private readonly AccountMovement? _existing;
    private bool _ready;
    private bool _syncingFx;
    internal AccountMovementInput? Result { get; private set; }
    internal FxAccountTransferInput? FxResult { get; private set; }

    internal AccountMovementEntryWindow(
        IReadOnlyList<FinancialAccount> accounts,
        AccountMovementType type,
        AccountMovement? existing = null,
        int? preselectedTargetId = null,
        decimal? prefilledAmount = null,
        IReadOnlyList<ExchangeRateQuote>? exchangeRates = null)
    {
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _exchangeRates = exchangeRates ?? [];
        _type = type;
        _existing = existing;
        InitializeComponent();

        var isPayment = type == AccountMovementType.CreditCardPayment;
        Heading.Text = existing is null ? (isPayment ? "Kart borcu öde" : "Para transferi") : "Hareketi düzenle";
        Subheading.Text = isPayment
            ? "Ödeme banka/nakit bakiyesini azaltır ve kart borcunu düşürür. Gelir veya gider oluşturmaz."
            : "Transfer yalnızca hesap bakiyelerini değiştirir; gelir veya gider olarak sayılmaz.";
        TypeLabel.Text = isPayment ? "KREDİ KARTI ÖDEMESİ" : "HESAPLAR ARASI TRANSFER";
        PaymentPreview.Visibility = isPayment ? Visibility.Visible : Visibility.Collapsed;
        Title = Heading.Text;

        var sourceChoices = _accounts.Where(a =>
            (a.Type != FinancialAccountType.CreditCard && !a.IsArchived)
            || a.Id == existing?.SourceAccountId).ToList();
        SourceBox.ItemsSource = sourceChoices;
        SourceBox.SelectedValue = existing?.SourceAccountId ?? sourceChoices.FirstOrDefault()?.Id;
        RefreshTargetChoices(existing?.TargetAccountId ?? preselectedTargetId);

        AmountBox.Text = existing?.Amount.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))
            ?? (prefilledAmount is > 0m ? prefilledAmount.Value.ToString("N2", CultureInfo.GetCultureInfo("tr-TR")) : "0,00");
        DateBox.SelectedDate = existing?.Date.Date ?? DateTime.Today;
        DescriptionBox.Text = existing?.Description ?? string.Empty;
        SaveButton.Content = existing is null ? "Hareketi Kaydet" : "Değişiklikleri Kaydet";
        _ready = true;
        UpdatePaymentPreview();
        UpdateFxTransferPanel(prefillRate: true);
    }

    private void Account_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (ReferenceEquals(sender, SourceBox)) RefreshTargetChoices(_existing?.TargetAccountId);
        UpdatePaymentPreview();
        UpdateFxTransferPanel(prefillRate: true);
    }

    private void RefreshTargetChoices(int? preferredId)
    {
        var source = SourceBox.SelectedItem as FinancialAccount;
        var allowCrossCurrency = _type == AccountMovementType.Transfer && _existing is null;
        var candidates = _accounts.Where(account =>
            account.Id != source?.Id
            && (allowCrossCurrency || string.Equals(account.CurrencyCode, source?.CurrencyCode, StringComparison.OrdinalIgnoreCase))
            && ((_type == AccountMovementType.Transfer && account.Type != FinancialAccountType.CreditCard)
                || (_type == AccountMovementType.CreditCardPayment && account.Type == FinancialAccountType.CreditCard))
            && (!account.IsArchived || account.Id == preferredId)).ToList();
        TargetBox.ItemsSource = candidates;
        TargetBox.SelectedValue = preferredId is not null && candidates.Any(a => a.Id == preferredId)
            ? preferredId : candidates.FirstOrDefault()?.Id;
    }

    private void AmountBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePaymentPreview();
        UpdateFxTransferPanel(prefillRate: false);
    }

    private void FxInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _syncingFx || FxTransferPanel.Visibility != Visibility.Visible)
            return;

        if (ReferenceEquals(sender, ExchangeRateBox)
            && TurkishAmountParser.TryParse(AmountBox.Text, out var srcAmt) && srcAmt > 0m
            && TurkishAmountParser.TryParse(ExchangeRateBox.Text, out var rate) && rate > 0m)
        {
            _syncingFx = true;
            try
            {
                var targetAmt = Math.Round(srcAmt * rate, 2, MidpointRounding.AwayFromZero);
                TargetAmountBox.Text = targetAmt.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"));
            }
            finally
            {
                _syncingFx = false;
            }
        }
        else if (ReferenceEquals(sender, TargetAmountBox)
            && TurkishAmountParser.TryParse(AmountBox.Text, out var sAmt) && sAmt > 0m
            && TurkishAmountParser.TryParse(TargetAmountBox.Text, out var tAmt) && tAmt > 0m)
        {
            _syncingFx = true;
            try
            {
                var impliedRate = Math.Round(tAmt / sAmt, 6, MidpointRounding.AwayFromZero);
                ExchangeRateBox.Text = impliedRate.ToString("0.######", CultureInfo.GetCultureInfo("tr-TR"));
            }
            finally
            {
                _syncingFx = false;
            }
        }

        UpdateFxSummaryText();
    }

    private void UpdateFxTransferPanel(bool prefillRate)
    {
        if (!_ready) return;
        var source = SourceBox.SelectedItem as FinancialAccount;
        var target = TargetBox.SelectedItem as FinancialAccount;
        var isCrossCurrency = _type == AccountMovementType.Transfer
            && _existing is null
            && source is not null
            && target is not null
            && !string.Equals(source.CurrencyCode, target.CurrencyCode, StringComparison.OrdinalIgnoreCase);

        FxTransferPanel.Visibility = isCrossCurrency ? Visibility.Visible : Visibility.Collapsed;
        if (!isCrossCurrency || source is null || target is null)
            return;

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        ExchangeRateLabel.Text = $"KUR (1 {source.CurrencyCode} → {target.CurrencyCode})";
        TargetAmountLabel.Text = $"HEDEF TUTAR ({target.CurrencyCode})";

        _syncingFx = true;
        try
        {
            if (prefillRate)
            {
                var initialRate = 1m;
                if (CurrencyConversionService.TryConvert(1m, source.CurrencyCode, target.CurrencyCode, _exchangeRates, out var quoted, out _) && quoted > 0m)
                    initialRate = Math.Round(quoted, 6, MidpointRounding.AwayFromZero);
                ExchangeRateBox.Text = initialRate.ToString("0.######", tr);
            }

            if (TurkishAmountParser.TryParse(AmountBox.Text, out var srcAmount) && srcAmount > 0m
                && TurkishAmountParser.TryParse(ExchangeRateBox.Text, out var currentRate) && currentRate > 0m)
            {
                TargetAmountBox.Text = Math.Round(srcAmount * currentRate, 2, MidpointRounding.AwayFromZero).ToString("N2", tr);
            }
        }
        finally
        {
            _syncingFx = false;
        }

        UpdateFxSummaryText();
    }

    private void UpdateFxSummaryText()
    {
        var source = SourceBox.SelectedItem as FinancialAccount;
        var target = TargetBox.SelectedItem as FinancialAccount;
        if (source is null || target is null) return;
        var srcAmt = TurkishAmountParser.TryParse(AmountBox.Text, out var a) ? a : 0m;
        var dstAmt = TurkishAmountParser.TryParse(TargetAmountBox.Text, out var b) ? b : 0m;
        var rate = TurkishAmountParser.TryParse(ExchangeRateBox.Text, out var r) ? r : 0m;
        FxSummaryText.Text = $"{srcAmt:N2} {source.CurrencyCode} çıkacak → {dstAmt:N2} {target.CurrencyCode} girecek (1 {source.CurrencyCode} = {rate:N4} {target.CurrencyCode})";
    }

    private void UpdatePaymentPreview()
    {
        // TextChanged/SelectionChanged can fire while InitializeComponent is still
        // constructing the visual tree; defer preview work until controls exist.
        if (!_ready) return;
        if (PaymentPreview.Visibility != Visibility.Visible) return;
        var target = TargetBox.SelectedItem as FinancialAccount;
        if (target is null)
        {
            CurrentDebtText.Text = AfterDebtText.Text = AvailableLimitText.Text = "—";
            return;
        }
        var debtBefore = target.Debt;
        if (_existing is { Type: AccountMovementType.CreditCardPayment } old && old.TargetAccountId == target.Id)
            debtBefore += old.Amount;
        var amount = TurkishAmountParser.TryParse(AmountBox.Text, out var parsed) ? parsed : 0m;
        var after = Math.Max(0m, debtBefore - amount);
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        CurrentDebtText.Text = FormatMoney(debtBefore, target.CurrencyCode, tr);
        AfterDebtText.Text = FormatMoney(after, target.CurrencyCode, tr);
        AvailableLimitText.Text = FormatMoney(target.CreditLimit - after, target.CurrencyCode, tr);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        if (SourceBox.SelectedItem is not FinancialAccount source || TargetBox.SelectedItem is not FinancialAccount target)
        {
            ShowError("Bu para biriminde uygun kaynak ve hedef hesap seçin.");
            return;
        }
        if (!TurkishAmountParser.TryParse(AmountBox.Text, out var amount) || amount <= 0)
        {
            ShowError("Tutarı sıfırdan büyük, geçerli bir sayı olarak girin. Örnek: 1.250,50");
            return;
        }
        if (DateBox.SelectedDate is not DateTime date)
        {
            ShowError("Geçerli bir tarih seçin.");
            return;
        }
        if (string.IsNullOrWhiteSpace(DescriptionBox.Text))
        {
            ShowError("Açıklama alanını doldurun.");
            return;
        }
        if (source.Id == target.Id)
        {
            ShowError("Kaynak ve hedef hesap aynı olamaz.");
            return;
        }
        if (!string.Equals(source.CurrencyCode, target.CurrencyCode, StringComparison.OrdinalIgnoreCase))
        {
            if (_type != AccountMovementType.Transfer || _existing is not null)
            {
                ShowError("Bu işlem türünde farklı para birimleri arasında kur dönüşümü desteklenmiyor.");
                return;
            }

            if (!TurkishAmountParser.TryParse(ExchangeRateBox.Text, out var fxRate) || fxRate <= 0m)
            {
                ShowError("Geçerli bir döviz kuru girin.");
                return;
            }
            if (!TurkishAmountParser.TryParse(TargetAmountBox.Text, out var targetAmount) || targetAmount <= 0m)
            {
                ShowError("Hedef tutar sıfırdan büyük olmalıdır.");
                return;
            }

            Result = null;
            FxResult = new FxAccountTransferInput(
                source.Id,
                target.Id,
                amount,
                Math.Round(targetAmount, 2, MidpointRounding.AwayFromZero),
                Math.Round(fxRate, 6, MidpointRounding.AwayFromZero),
                date.Date,
                DescriptionBox.Text.Trim());
            SaveButton.IsEnabled = false;
            DialogResult = true;
            return;
        }

        FxResult = null;
        Result = new AccountMovementInput(_type, source.Id, target.Id, amount, source.CurrencyCode,
            date.Date, DescriptionBox.Text.Trim(), _existing?.IdempotencyKey ?? Guid.NewGuid().ToString("N"));
        SaveButton.IsEnabled = false;
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private static string FormatMoney(decimal value, string currency, CultureInfo culture) =>
        currency == "TRY" ? value.ToString("C2", culture) : $"{value.ToString("N2", culture)} {currency}";
}
