using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

internal sealed record LoanRowVm(LoanWithSchedule Item, string NameDisplay, string InstallmentDisplay, string RemainingDisplay, string ProgressDisplay);
internal sealed record AmortizationRowVm(string NumberDisplay, string DateDisplay, string InstallmentDisplay, string PrincipalDisplay, string InterestDisplay, string RemainingDisplay, string StatusDisplay);
internal sealed record DebtRowVm(PersonalDebtRecord Item, string DirectionDisplay, string CounterpartyDisplay, string RemainingDisplay, string DueDateDisplay);
internal sealed record DebtPaymentRowVm(string DateDisplay, string AmountDisplay, string Notes);

public partial class LoansAndDebtsView : UserControl
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;
    private readonly LoansAndDebtsViewModel _viewModel;
    private bool _syncing;

    public event Action? RecordsChanged;

    public LoansAndDebtsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal LoansAndDebtsView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _viewModel = _services.GetRequiredService<LoansAndDebtsViewModel>();
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        DataContext = _viewModel;
        InitializeComponent();

        LoanTypeBox.ItemsSource = LoanTypes.All;
        LoanTypeBox.SelectedIndex = 0;
        LoanFirstPayDatePicker.SelectedDate = DateTime.Today.AddMonths(1);
        DebtDueDatePicker.SelectedDate = DateTime.Today.AddDays(30);
        PreviewKeyDown += LoansAndDebtsView_PreviewKeyDown;
        Refresh();
    }

    private void LoansAndDebtsView_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && TryCloseOpenDrawer())
            e.Handled = true;
    }

    internal bool TryCloseOpenDrawer()
    {
        if (CreateEntryDrawerOverlay?.Visibility == Visibility.Visible)
        {
            CreateEntryDrawerOverlay.Visibility = Visibility.Collapsed;
            return true;
        }
        return false;
    }

    private void OnViewModelRecordsChanged() => RecordsChanged?.Invoke();

    internal void DetachEvents()
    {
        _viewModel.RecordsChanged -= OnViewModelRecordsChanged;
        PreviewKeyDown -= LoansAndDebtsView_PreviewKeyDown;
    }

    public void Refresh()
    {
        _syncing = true;
        try
        {
            _viewModel.Refresh();
            SyncFromViewModel();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncFromViewModel()
    {
        var privacy = _viewModel.IsPrivacyModeEnabled;
        var baseCur = _viewModel.BaseCurrency;
        TotalLoanRemainingText.Text = MaskMoney(_viewModel.TotalLoanRemainingBase, baseCur, privacy);
        TotalReceivablesText.Text = MaskMoney(_viewModel.TotalReceivablesBase, baseCur, privacy);
        TotalPayablesText.Text = MaskMoney(_viewModel.TotalPayablesBase, baseCur, privacy);
        ActiveCountsText.Text = $"{_viewModel.ActiveLoanCount} kredi · {_viewModel.OpenReceivableCount + _viewModel.OpenPayableCount} cari";

        // Account selectors (None + active non-card accounts)
        var accountDisplay = _viewModel.ActiveAccounts
            .Select(a => a)
            .Prepend(new FinancialAccount(0, 1, "Hesap bağlama (Sadece takip)", FinancialAccountType.Cash, null, "TRY", 0, 0, 0, DateTime.MinValue, DateTime.MinValue, false))
            .ToList();
        LoanAccountBox.ItemsSource = accountDisplay;
        DebtAccountBox.ItemsSource = accountDisplay;
        SettleAccountBox.ItemsSource = accountDisplay;
        if (LoanAccountBox.SelectedIndex < 0) LoanAccountBox.SelectedIndex = 0;
        if (DebtAccountBox.SelectedIndex < 0) DebtAccountBox.SelectedIndex = 0;
        if (SettleAccountBox.SelectedIndex < 0) SettleAccountBox.SelectedIndex = 0;

        var loanRows = _viewModel.Loans.Select(x => new LoanRowVm(
            x,
            $"{x.Loan.Name} ({x.Loan.LenderName})",
            MaskMoney(x.Summary.MonthlyInstallment, x.Loan.CurrencyCode, privacy),
            MaskMoney(x.Summary.RemainingPrincipal, x.Loan.CurrencyCode, privacy),
            $"{x.Summary.PaidInstallments}/{x.Loan.TermMonths}")).ToList();
        LoansGrid.ItemsSource = loanRows;
        var hasLoans = loanRows.Count > 0;
        LoansGrid.Visibility = hasLoans ? Visibility.Visible : Visibility.Collapsed;
        LoansEmptyState.Visibility = hasLoans ? Visibility.Collapsed : Visibility.Visible;
        if (_viewModel.SelectedLoan is not null)
        {
            var match = loanRows.FirstOrDefault(r => r.Item.Loan.Id == _viewModel.SelectedLoan.Loan.Id);
            if (match is not null) LoansGrid.SelectedItem = match;
        }
        SyncSelectedLoanDetails();

        var debtRows = _viewModel.Debts.Select(d => new DebtRowVm(
            d,
            d.DirectionLabel,
            $"{d.Counterparty} · {d.Description}",
            MaskMoney(d.RemainingAmount, d.CurrencyCode, privacy),
            d.DueDate.HasValue ? d.DueDate.Value.ToString("dd.MM.yyyy", Tr) : "—")).ToList();
        DebtsGrid.ItemsSource = debtRows;
        var hasDebts = debtRows.Count > 0;
        DebtsGrid.Visibility = hasDebts ? Visibility.Visible : Visibility.Collapsed;
        DebtsEmptyState.Visibility = hasDebts ? Visibility.Collapsed : Visibility.Visible;
        if (_viewModel.SelectedDebt is not null)
        {
            var match = debtRows.FirstOrDefault(r => r.Item.Id == _viewModel.SelectedDebt.Id);
            if (match is not null) DebtsGrid.SelectedItem = match;
        }
        SyncSelectedDebtDetails();

        StatusText.Text = _viewModel.StatusMessage;
    }

    private void SyncSelectedLoanDetails()
    {
        var privacy = _viewModel.IsPrivacyModeEnabled;
        var selected = _viewModel.SelectedLoan;
        if (selected is null)
        {
            SelectedLoanTitleText.Text = "Kredi Seçilmedi";
            SelectedLoanSubtitleText.Text = "Amortisman tablosunu görmek için soldan bir kredi seçin.";
            EarlyPayoffSimulatorCard.Visibility = Visibility.Collapsed;
            AmortizationGrid.ItemsSource = null;
            AmortizationGrid.Visibility = Visibility.Collapsed;
            AmortizationEmptyText.Visibility = Visibility.Visible;
            PayNextInstallmentButton.IsEnabled = false;
            DeleteLoanButton.IsEnabled = false;
            SimulatePayoffButton.IsEnabled = false;
            ApplyPayoffButton.IsEnabled = false;
            return;
        }

        EarlyPayoffSimulatorCard.Visibility = Visibility.Visible;
        AmortizationGrid.Visibility = Visibility.Visible;
        AmortizationEmptyText.Visibility = Visibility.Collapsed;

        var loan = selected.Loan;
        var sum = selected.Summary;
        SelectedLoanTitleText.Text = $"{loan.Name} ({loan.LoanType})";
        SelectedLoanSubtitleText.Text =
            $"{loan.LenderName} · %{loan.InterestRatePercent:0.##} ({(loan.RatePeriod == InterestRatePeriod.Monthly ? "Aylık" : "Yıllık")}) · " +
            $"Toplam Faiz: {MaskMoney(sum.TotalInterest, loan.CurrencyCode, privacy)}";
        PayNextInstallmentButton.IsEnabled = !loan.IsClosed && sum.RemainingInstallments > 0;
        DeleteLoanButton.IsEnabled = true;
        SimulatePayoffButton.IsEnabled = !loan.IsClosed && sum.RemainingPrincipal > 0m;
        ApplyPayoffButton.IsEnabled = !loan.IsClosed && sum.RemainingPrincipal > 0m;

        AmortizationGrid.ItemsSource = sum.Rows.Select(r => new AmortizationRowVm(
            r.InstallmentNumber.ToString(Tr),
            r.DueDate.ToString("dd.MM.yyyy", Tr),
            MaskMoney(r.InstallmentAmount, loan.CurrencyCode, privacy),
            MaskMoney(r.PrincipalComponent, loan.CurrencyCode, privacy),
            MaskMoney(r.InterestComponent, loan.CurrencyCode, privacy),
            MaskMoney(r.RemainingPrincipal, loan.CurrencyCode, privacy),
            r.IsPaid ? "Ödendi" : "Bekliyor")).ToList();

        if (_viewModel.SimulationResult is { } sim)
        {
            EarlyPayoffResultText.Text = sim.IsFullPayoff
                ? $"Tam kapama: {MaskMoney(sim.PayoffAmount, loan.CurrencyCode, privacy)} ile {sim.MonthsSaved} taksit ve {MaskMoney(sim.InterestSaved, loan.CurrencyCode, privacy)} faiz tasarrufu."
                : $"Kısmi kapama sonrası yeni kalan: {MaskMoney(sim.NewRemainingPrincipal, loan.CurrencyCode, privacy)} · Tasarruf: {MaskMoney(sim.InterestSaved, loan.CurrencyCode, privacy)} · {sim.MonthsSaved} ay kısalma.";
        }
        else
        {
            EarlyPayoffResultText.Text = "Tutar girip 'Simüle Et' ile faiz ve ay tasarrufunu hesaplayın.";
        }
    }

    private void SyncSelectedDebtDetails()
    {
        var privacy = _viewModel.IsPrivacyModeEnabled;
        var debt = _viewModel.SelectedDebt;
        if (debt is null)
        {
            SelectedDebtTitleText.Text = "Kayıt Seçilmedi";
            SelectedDebtSubtitleText.Text = "Tahsilat veya ödeme işlemek için soldan bir kayıt seçin.";
            DebtPaymentsGrid.ItemsSource = null;
            DebtPaymentsGrid.Visibility = Visibility.Collapsed;
            DebtPaymentsEmptyText.Visibility = Visibility.Visible;
            SettleDebtButton.IsEnabled = false;
            DeleteDebtButton.IsEnabled = false;
            return;
        }

        SelectedDebtTitleText.Text = $"{debt.Counterparty} ({debt.DirectionLabel})";
        SelectedDebtSubtitleText.Text =
            $"{debt.Description} · Kalan: {MaskMoney(debt.RemainingAmount, debt.CurrencyCode, privacy)} / Toplam: {MaskMoney(debt.TotalAmount, debt.CurrencyCode, privacy)}";
        SettleDebtButton.IsEnabled = !debt.IsSettled && debt.RemainingAmount > 0m;
        DeleteDebtButton.IsEnabled = true;
        if (string.IsNullOrWhiteSpace(SettleAmountBox.Text))
            SettleAmountBox.Text = debt.RemainingAmount.ToString("N2", Tr);

        var paymentRows = _viewModel.SelectedDebtPayments.Select(p => new DebtPaymentRowVm(
            p.PaymentDate.ToString("dd.MM.yyyy", Tr),
            MaskMoney(p.Amount, debt.CurrencyCode, privacy),
            p.CreatedTransactionId.HasValue ? $"Hesap işlemi #{p.CreatedTransactionId} {p.Notes}".Trim() : p.Notes)).ToList();
        DebtPaymentsGrid.ItemsSource = paymentRows;
        DebtPaymentsGrid.Visibility = paymentRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DebtPaymentsEmptyText.Visibility = paymentRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoansTab_Click(object sender, RoutedEventArgs e)
    {
        LoansSection.Visibility = Visibility.Visible;
        DebtsSection.Visibility = Visibility.Collapsed;
        LoansTabButton.Tag = "Active";
        DebtsTabButton.Tag = null;
        UpdateLayout();
        MotionHelper.PlayTabEntrance(LoansSection, _services.AppSecurityService.IsPrivacyModeEnabled, "loans-sub-loans");
    }

    private void DebtsTab_Click(object sender, RoutedEventArgs e)
    {
        LoansSection.Visibility = Visibility.Collapsed;
        DebtsSection.Visibility = Visibility.Visible;
        LoansTabButton.Tag = null;
        DebtsTabButton.Tag = "Active";
        UpdateLayout();
        MotionHelper.PlayTabEntrance(DebtsSection, _services.AppSecurityService.IsPrivacyModeEnabled, "loans-sub-debts");
    }

    private void OpenCreateDrawer_Click(object sender, RoutedEventArgs e)
    {
        SetDrawerMode(LoansSection.Visibility == Visibility.Visible);
        CreateEntryDrawerOverlay.Visibility = Visibility.Visible;
    }

    private void OpenCreateDebtDrawer_Click(object sender, RoutedEventArgs e)
    {
        SetDrawerMode(false);
        CreateEntryDrawerOverlay.Visibility = Visibility.Visible;
    }

    private void CloseCreateDrawer_Click(object sender, RoutedEventArgs e)
        => CreateEntryDrawerOverlay.Visibility = Visibility.Collapsed;

    private void CloseCreateDrawer_BackdropClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => CreateEntryDrawerOverlay.Visibility = Visibility.Collapsed;

    private void DrawerLoanMode_Click(object sender, RoutedEventArgs e) => SetDrawerMode(true);

    private void DrawerDebtMode_Click(object sender, RoutedEventArgs e) => SetDrawerMode(false);

    private void SetDrawerMode(bool isLoan)
    {
        DrawerLoanForm.Visibility = isLoan ? Visibility.Visible : Visibility.Collapsed;
        DrawerDebtForm.Visibility = isLoan ? Visibility.Collapsed : Visibility.Visible;
        DrawerLoanModeButton.Tag = isLoan ? "Active" : null;
        DrawerDebtModeButton.Tag = isLoan ? null : "Active";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void IncludeClosedLoans_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _viewModel.IncludeClosedLoans = IncludeClosedLoansCheck.IsChecked == true;
        SyncFromViewModel();
    }

    private void IncludeSettledDebts_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _viewModel.IncludeSettledDebts = IncludeSettledDebtsCheck.IsChecked == true;
        SyncFromViewModel();
    }

    private void LoansGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || LoansGrid.SelectedItem is not LoanRowVm row) return;
        _viewModel.SelectLoan(row.Item.Loan.Id);
        SyncSelectedLoanDetails();
    }

    private void DebtsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || DebtsGrid.SelectedItem is not DebtRowVm row) return;
        _viewModel.SelectDebt(row.Item.Id);
        SettleAmountBox.Text = row.Item.RemainingAmount.ToString("N2", Tr);
        SyncSelectedDebtDetails();
    }

    private void CreateLoan_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TurkishAmountParser.TryParse(LoanPrincipalBox.Text, out var principal) || principal <= 0m)
                throw new ArgumentException("Geçerli bir anapara girin.");
            if (!TurkishAmountParser.TryParse(LoanRateBox.Text, out var rate) || rate < 0m)
                throw new ArgumentException("Geçerli bir faiz oranı girin.");
            if (!int.TryParse(LoanTermBox.Text.Trim(), NumberStyles.Integer, Tr, out var term) || term <= 0)
                throw new ArgumentException("Vade ay cinsinden pozitif tam sayı olmalıdır.");

            var firstDate = LoanFirstPayDatePicker.SelectedDate ?? DateTime.Today.AddMonths(1);
            var loanType = LoanTypeBox.SelectedItem as string ?? LoanTypes.Need;
            var currency = (LoanCurrencyBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "TRY";
            var period = LoanRatePeriodBox.SelectedIndex == 1 ? InterestRatePeriod.Annual : InterestRatePeriod.Monthly;
            var accountId = LoanAccountBox.SelectedItem is FinancialAccount acc && acc.Id > 0 ? acc.Id : (int?)null;

            _viewModel.CreateLoan(new LoanInput(
                LoanNameBox.Text.Trim(),
                LoanLenderBox.Text.Trim(),
                loanType,
                currency,
                principal,
                rate,
                period,
                term,
                DateTime.Today,
                firstDate,
                0,
                accountId));
            LoanNameBox.Clear();
            CreateEntryDrawerOverlay.Visibility = Visibility.Collapsed;
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Kredi Ekle", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PayNextInstallment_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedLoan is not { } selected) return;
        try
        {
            _viewModel.PayNextInstallment(selected.Loan.Id, selected.Loan.LinkedAccountId, DateTime.Today);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Taksit Ödeme", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SimulatePayoff_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedLoan is not { } selected) return;
        try
        {
            if (!TurkishAmountParser.TryParse(EarlyPayoffAmountBox.Text, out var amount) || amount <= 0m)
                throw new ArgumentException("Simülasyon için sıfırdan büyük tutar girin.");

            var strategy = EarlyPayoffStrategyBox.SelectedIndex == 1
                ? EarlyPayoffStrategy.ReduceInstallment
                : EarlyPayoffStrategy.ShortenTerm;
            _viewModel.SimulateEarlyPayoff(selected.Loan.Id, amount, strategy);
            SyncSelectedLoanDetails();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Erken Kapama Simülasyonu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ApplyPayoff_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedLoan is not { } selected) return;
        try
        {
            if (!TurkishAmountParser.TryParse(EarlyPayoffAmountBox.Text, out var amount) || amount <= 0m)
                throw new ArgumentException("Ödeme için sıfırdan büyük tutar girin.");

            _viewModel.ApplyEarlyPayoff(selected.Loan.Id, amount, selected.Loan.LinkedAccountId, DateTime.Today);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Erken Anapara Ödemesi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteLoan_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedLoan is not { } selected) return;
        if (ThemedMessageDialog.Show(Window.GetWindow(this), $"‘{selected.Loan.Name}’ kredi kaydı silinsin mi?", "Kredi Sil", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            _viewModel.DeleteLoan(selected.Loan.Id);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Kredi Sil", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CreateDebt_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TurkishAmountParser.TryParse(DebtAmountBox.Text, out var amount) || amount <= 0m)
                throw new ArgumentException("Geçerli bir tutar girin.");

            var dir = DebtDirectionBox.SelectedIndex == 1 ? PersonalDebtDirection.Payable : PersonalDebtDirection.Receivable;
            var currency = (DebtCurrencyBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "TRY";
            var accountId = DebtAccountBox.SelectedItem is FinancialAccount acc && acc.Id > 0 ? acc.Id : (int?)null;

            _viewModel.CreateDebt(new PersonalDebtInput(
                dir,
                DebtCounterpartyBox.Text.Trim(),
                DebtDescBox.Text.Trim(),
                currency,
                amount,
                DateTime.Today,
                DebtDueDatePicker.SelectedDate?.Date,
                accountId));
            DebtCounterpartyBox.Clear();
            DebtDescBox.Clear();
            CreateEntryDrawerOverlay.Visibility = Visibility.Collapsed;
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Borç / Alacak Ekle", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SettleDebt_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedDebt is not { } selected) return;
        try
        {
            if (!TurkishAmountParser.TryParse(SettleAmountBox.Text, out var amount) || amount <= 0m)
                throw new ArgumentException("Geçerli bir tahsilat/ödeme tutarı girin.");

            var accountId = SettleAccountBox.SelectedItem is FinancialAccount acc && acc.Id > 0
                ? acc.Id
                : selected.LinkedAccountId;
            _viewModel.SettleDebt(selected.Id, amount, DateTime.Today, accountId);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Tahsilat / Ödeme", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteDebt_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedDebt is not { } selected) return;
        if (ThemedMessageDialog.Show(Window.GetWindow(this), $"‘{selected.Counterparty}’ kaydı silinsin mi?", "Kayıt Sil", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            _viewModel.DeleteDebt(selected.Id);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), ex.Message, "Kayıt Sil", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string MaskMoney(decimal amount, string currency, bool privacy)
    {
        if (privacy)
            return currency.Equals("TRY", StringComparison.OrdinalIgnoreCase) ? "₺ ••••" : $"•••• {currency}";
        return currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? amount.ToString("C2", Tr)
            : $"{amount.ToString("N2", Tr)} {currency}";
    }
}
