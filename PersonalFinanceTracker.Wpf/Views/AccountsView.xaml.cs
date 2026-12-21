using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class AccountsView : UserControl
{
    private readonly IFinanceServices _services;
    private readonly AccountsViewModel _viewModel;
    private readonly WorkspaceContext _workspace;
    private readonly FinanceDatabase _database;

    public event Action? RecordsChanged;

    public AccountsView() : this(FinanceServiceContainer.CreateDefault()) { }

    internal AccountsView(WorkspaceContext workspace, FinanceDatabase? database = null)
        : this(FinanceServiceContainer.CreateForDatabase(database ?? FinanceDatabase.ForApplication(), workspace)) { }

    internal AccountsView(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _workspace = _services.WorkspaceContext;
        _database = _services.Database;
        _viewModel = _services.GetRequiredService<AccountsViewModel>();
        _viewModel.RecordsChanged += OnViewModelRecordsChanged;
        DataContext = _viewModel;
        InitializeComponent();
        Refresh();
    }

    private void OnViewModelRecordsChanged() => RecordsChanged?.Invoke();

    internal void DetachEvents() => _viewModel.RecordsChanged -= OnViewModelRecordsChanged;

    internal void Refresh()
    {
        _viewModel.Refresh();
        SyncFromViewModel();
    }

    private void SyncFromViewModel()
    {
        if (!_viewModel.SupportsAccountsSchema || _viewModel.HasLoadError)
        {
            SchemaNotice.Visibility = Visibility.Visible;
            NewAccountButton.IsEnabled = false;
            SetMovementButtonsEnabled(false);
        }
        else
        {
            SchemaNotice.Visibility = Visibility.Collapsed;
            NewAccountButton.IsEnabled = true;
            SetMovementButtonsEnabled(_viewModel.SupportsAccountMovementsSchema);
        }

        StatusText.Text = _viewModel.StatusMessage;
        RenderFromViewModel();
    }

    private void RenderFromViewModel()
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        AssetsTotal.Text = FormatCurrency(_viewModel.TotalTryAssets, "TRY");
        DebtTotal.Text = FormatCurrency(_viewModel.TotalTryCardDebt, "TRY");
        AccountCount.Text = _viewModel.ActiveAccountCount.ToString("N0", tr);
        CurrencyInfo.Text = string.IsNullOrWhiteSpace(_viewModel.ActiveCurrencies) ? "—" : _viewModel.ActiveCurrencies;

        var filtered = _viewModel.FilteredAccounts;
        AccountsList.ItemsSource = filtered;
        VisibleAccountCount.Text = $"{filtered.Count.ToString("N0", tr)} hesap";
        EmptyPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = _viewModel.IncludeArchived ? "Bu filtrede hesap yok" : "Henüz hesap yok";
        EmptyDescription.Text = _viewModel.IncludeArchived ? "Seçili türde gösterilecek hesap bulunamadı." : "Bir nakit, banka veya kredi kartı hesabı ekleyerek başlayın.";
        if (EmptyAddAccountButton is not null)
            EmptyAddAccountButton.Visibility = !_viewModel.IncludeArchived && _viewModel.SupportsAccountsSchema ? Visibility.Visible : Visibility.Collapsed;

        UpdateSelectedAccountDetails();
        UpdateSelectedCardVisuals();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        var typeLabel = (TypeFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        _viewModel.SelectedTypeFilter = typeLabel switch
        {
            "Nakit" => FinancialAccountType.Cash,
            "Banka Hesabı" => FinancialAccountType.Bank,
            "Kredi Kartı" => FinancialAccountType.CreditCard,
            _ => null
        };
        _viewModel.IncludeArchived = ArchivedToggle.IsChecked == true;
        RenderFromViewModel();
    }

    private void AccountsList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var panel = FindVisualChild<UniformGrid>(AccountsList);
        if (panel is null || e.NewSize.Width <= 0) return;

        // Keep cards compact on wide windows while falling back to one column on narrow layouts.
        panel.Columns = Math.Max(1, (int)Math.Floor(e.NewSize.Width / 390d));
    }

    private void AccountsMainGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        var compact = e.NewSize.Width < 980;
        AccountsMainGrid.ColumnDefinitions[0].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(1.2, GridUnitType.Star);
        AccountsMainGrid.ColumnDefinitions[1].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(DetailsPanel, compact ? 0 : 1);
        Grid.SetRow(DetailsPanel, compact ? 1 : 0);
        Grid.SetColumn(DetailEmptyPanel, compact ? 0 : 1);
        Grid.SetRow(DetailEmptyPanel, compact ? 1 : 0);
        if (compact) AccountsMainGrid.RowDefinitions[1].Height = GridLength.Auto;
        else AccountsMainGrid.RowDefinitions[1].Height = new GridLength(0);
    }

    private void AccountCard_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateCardVisual(sender as Border);
    }

    private void SelectAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: FinancialAccount account }) return;
        _viewModel.SelectAccountCommand.Execute(account.Id);
        UpdateSelectedAccountDetails();
        UpdateSelectedCardVisuals();
    }

    private void UpdateSelectedCardVisuals()
    {
        AccountsList.UpdateLayout();
        for (var index = 0; index < AccountsList.Items.Count; index++)
        {
            var container = AccountsList.ItemContainerGenerator.ContainerFromIndex(index);
            if (container is not null) UpdateCardVisual(FindVisualChild<Border>(container));
        }
    }

    private void UpdateCardVisual(Border? border)
    {
        if (border?.DataContext is not FinancialAccount account) return;
        var selected = account.Id == _viewModel.SelectedAccountId;
        border.BorderBrush = (Brush)FindResource(selected ? "Theme.AccentPrimary" : "Theme.Border");
        border.BorderThickness = new Thickness(selected ? 1.5 : 1);
        var (start, middle, end) = account.Type switch
        {
            FinancialAccountType.CreditCard => (Color.FromRgb(38, 35, 50), Color.FromRgb(25, 24, 34), Color.FromRgb(18, 19, 24)),
            FinancialAccountType.Bank => (Color.FromRgb(28, 37, 52), Color.FromRgb(20, 25, 34), Color.FromRgb(16, 18, 23)),
            _ => (Color.FromRgb(20, 40, 31), Color.FromRgb(17, 29, 24), Color.FromRgb(15, 21, 19))
        };
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        brush.GradientStops.Add(new GradientStop(start, 0));
        brush.GradientStops.Add(new GradientStop(middle, 0.52));
        brush.GradientStops.Add(new GradientStop(end, 1));
        brush.Freeze();
        border.Background = brush;
    }

    private void UpdateSelectedAccountDetails()
    {
        var account = _viewModel.SelectedAccount;
        var hasAccount = account is not null;
        DetailsPanel.Visibility = hasAccount ? Visibility.Visible : Visibility.Collapsed;
        DetailEmptyPanel.Visibility = hasAccount ? Visibility.Collapsed : Visibility.Visible;
        if (account is null)
        {
            SelectedMovementsList.ItemsSource = null;
            DetailMovementCount.Text = "0 hareket";
            return;
        }

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        DetailAccountName.Text = account.Name;
        DetailAccountType.Text = account.TypeLabel + (string.IsNullOrWhiteSpace(account.BankName) ? "" : " · " + account.BankName)
            + $" · {account.CurrencyCode}" + (account.IsArchived ? " · Arşivli" : " · Aktif");
        var isCard = account.Type == FinancialAccountType.CreditCard;
        AssetDetailPanel.Visibility = isCard ? Visibility.Collapsed : Visibility.Visible;
        CreditDetailPanel.Visibility = isCard ? Visibility.Visible : Visibility.Collapsed;
        DetailEditButton.IsEnabled = true;
        DetailArchiveButton.Content = account.ArchiveAction;
        DetailArchiveButton.IsEnabled = true;
        DetailDeleteButton.IsEnabled = true;
        if (isCard)
        {
            DetailDebt.Text = _services.AppSecurityService.Mask(account.PrimaryValue, account.CurrencyCode);
            DetailCreditLimit.Text = FormatCurrency(account.CreditLimit, account.CurrencyCode);
            DetailAvailableCredit.Text = FormatCurrency(account.AvailableCredit, account.CurrencyCode);
            var utilization = account.CreditLimit > 0 ? Math.Max(0m, account.Debt / account.CreditLimit * 100m) : 0m;
            DetailCreditProgress.Value = (double)Math.Clamp(utilization, 0m, 100m);
            DetailCreditUsage.Text = utilization.ToString("0.#", tr) + "%";

            var statement = _viewModel.SelectedCardStatement;
            if (statement is not null)
            {
                DetailStatementCycle.Text = $"Kesim {statement.StatementDay}. gün · Son ödeme {statement.Cycle.ClosedDueDate:dd.MM.yyyy}";
                DetailClosedStatementDebt.Text = FormatCurrency(statement.ClosedStatementDebt, account.CurrencyCode);
                DetailCurrentPeriodDebt.Text = FormatCurrency(statement.CurrentPeriodDebt, account.CurrencyCode);
                DetailFutureInstallmentDebt.Text = FormatCurrency(statement.FutureInstallmentDebt, account.CurrencyCode);
            }
            else
            {
                DetailStatementCycle.Text = $"Kesim {account.StatementDay}. gün · Son ödeme {account.DueDay}. gün";
                DetailClosedStatementDebt.Text = FormatCurrency(account.Debt, account.CurrencyCode);
                DetailCurrentPeriodDebt.Text = FormatCurrency(0m, account.CurrencyCode);
                DetailFutureInstallmentDebt.Text = FormatCurrency(0m, account.CurrencyCode);
            }
            PayStatementButton.IsEnabled = _viewModel.SupportsAccountMovementsSchema && account.Debt > 0m;
        }
        else
        {
            DetailBalance.Text = _services.AppSecurityService.Mask(account.PrimaryValue, account.CurrencyCode);
            DetailOpeningBalance.Text = FormatCurrency(account.OpeningBalance, account.CurrencyCode);
        }

        var latest = _viewModel.SelectedAccountTimeline.Select(item => new AccountMovementPresentation(
            item.Title,
            item.Subtitle,
            (item.IsIncoming ? "+ " : "− ") + FormatCurrency(item.Amount, item.CurrencyCode),
            (Brush)FindResource(item.IsIncoming ? "Theme.Success" : "Theme.Expense"),
            (Brush)FindResource(item.IsIncoming ? "Theme.IncomeSurface" : "Theme.ExpenseSurface"),
            item.IsIncoming ? "↗" : "↘",
            item.Date)).ToList();

        SelectedMovementsList.ItemsSource = latest;
        NoMovementsText.Visibility = latest.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailMovementCount.Text = $"{latest.Count.ToString("N0", tr)} son hareket";
    }

    private string FormatCurrency(decimal value, string currencyCode)
        => _services.AppSecurityService.IsPrivacyModeEnabled
            ? _services.AppSecurityService.FormatMoney(value, currencyCode)
            : currencyCode == "TRY"
                ? value.ToString("C2", CultureInfo.GetCultureInfo("tr-TR"))
                : $"{value.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))} {currencyCode}";

    private sealed record AccountMovementPresentation(string Title, string Subtitle, string Amount, Brush Accent, Brush IconSurface, string Icon, DateTime Date);

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void NewAccount_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AccountEntryWindow() { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        Save(() => _viewModel.CreateAccount(dialog.Result));
    }

    private void SetMovementButtonsEnabled(bool enabled)
    {
        TransferButton.IsEnabled = enabled;
        CardPaymentButton.IsEnabled = enabled;
        MovementHistoryButton.IsEnabled = enabled;
    }

    private void Transfer_Click(object sender, RoutedEventArgs e) => OpenMovementDialog(AccountMovementType.Transfer);

    private void CardPayment_Click(object sender, RoutedEventArgs e) => OpenMovementDialog(AccountMovementType.CreditCardPayment);

    private void AddInstallment_Click(object sender, RoutedEventArgs e)
    {
        var cards = _viewModel.AllAccounts.Where(a => !a.IsArchived && a.Type == FinancialAccountType.CreditCard).ToList();
        if (cards.Count == 0)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), "Önce aktif bir kredi kartı ekleyin.", "Kart gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new InstallmentEntryWindow(cards, _viewModel.SelectedAccountId) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        try
        {
            _viewModel.CreateInstallmentPurchase(dialog.Result);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Taksit planı kaydedilemedi.\n\n{ex.Message}", "Taksitli Harcama", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PayStatement_Click(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.SelectedAccount;
        if (card is null || card.Type != FinancialAccountType.CreditCard) return;

        var allAccounts = _viewModel.AllAccounts;
        if (!allAccounts.Any(a => !a.IsArchived && a.Type != FinancialAccountType.CreditCard))
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), "Ekstre ödemesi için önce aktif bir nakit veya banka hesabı oluşturun.", "Hesap gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var statement = _viewModel.SelectedCardStatement;
        var suggested = statement is { ClosedStatementDebt: > 0m } ? statement.ClosedStatementDebt : card.Debt;
        var dialog = new AccountMovementEntryWindow(allAccounts, AccountMovementType.CreditCardPayment, preselectedTargetId: card.Id, prefilledAmount: suggested)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            _viewModel.PayStatement(dialog.Result.TargetAccountId, dialog.Result.SourceAccountId, dialog.Result.Amount, dialog.Result.Date, dialog.Result.Description);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Ekstre ödemesi kaydedilemedi.\n\n{ex.Message}", "Ekstre Ödeme", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenMovementDialog(AccountMovementType type, AccountMovement? existing = null)
    {
        try
        {
            var allAccounts = _viewModel.AllAccounts;
            if (!allAccounts.Any(a => !a.IsArchived && a.Type != FinancialAccountType.CreditCard))
            {
                ThemedMessageDialog.Show(Window.GetWindow(this), "Önce aktif bir nakit veya banka hesabı oluşturun.", "Hesap gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (type == AccountMovementType.Transfer && !allAccounts.Any(a => !a.IsArchived && a.Type != FinancialAccountType.CreditCard))
            {
                ThemedMessageDialog.Show(Window.GetWindow(this), "Transfer için kullanılabilir hesap bulunamadı.", "Hesap gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (type == AccountMovementType.CreditCardPayment && !allAccounts.Any(a => !a.IsArchived && a.Type == FinancialAccountType.CreditCard))
            {
                ThemedMessageDialog.Show(Window.GetWindow(this), "Ödeme için önce aktif bir kredi kartı ekleyin.", "Kart gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var rates = _services.CreateExchangeRateStore().LoadAll();
            var dialog = new AccountMovementEntryWindow(allAccounts, type, existing, exchangeRates: rates) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;
            if (dialog.FxResult is not null)
            {
                _viewModel.CreateFxTransfer(dialog.FxResult);
                SyncFromViewModel();
                return;
            }
            if (dialog.Result is null) return;
            if (existing is null)
            {
                _viewModel.CreateMovement(dialog.Result);
                SyncFromViewModel();
            }
            else
            {
                _viewModel.UpdateMovement(existing.Id, dialog.Result);
                SyncFromViewModel();
            }
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Hareket kaydedilemedi.\n\n{ex.Message}", "Hesap hareketi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MovementHistory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AccountMovementsWindow(_database, _workspace) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
        Refresh();
    }

    internal void EditMovement(AccountMovement movement) => OpenMovementDialog(movement.Type, movement);

    private void EditSelectedAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedAccount is null) return;
        EditAccount(_viewModel.SelectedAccount);
    }

    private void EditAccount(FinancialAccount account)
    {
        var dialog = new AccountEntryWindow(account) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        Save(() => _viewModel.UpdateAccount(account.Id, dialog.Result));
    }

    private void ArchiveSelectedAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedAccount is null) return;
        ArchiveAccount(_viewModel.SelectedAccount);
    }

    private void ArchiveAccount(FinancialAccount account)
    {
        var action = account.IsArchived ? "yeniden etkinleştirilsin" : "arşivlensin";
        if (ThemedMessageDialog.Show(Window.GetWindow(this), $"‘{account.Name}’ hesabı {action} mi?\nHareket geçmişi korunacaktır.", "Hesap durumu", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Save(() => _viewModel.SetAccountArchived(account.Id, !account.IsArchived));
    }

    private void DeleteSelectedAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedAccount is null) return;
        DeleteAccount(_viewModel.SelectedAccount);
    }

    private void DeleteAccount(FinancialAccount account)
    {
        var dialog = new AccountDeleteConfirmationWindow(account.Name) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        try
        {
            _viewModel.DeleteAccount(account.Id);
            SyncFromViewModel();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(Window.GetWindow(this), $"Hesap silinemedi. İşlem geçmişi bulunan hesapları arşivleyebilirsiniz.\n\n{ex.Message}", "Hesap silinemedi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save(Action write)
    {
        try { write(); SyncFromViewModel(); }
        catch (Exception ex) { ThemedMessageDialog.Show(Window.GetWindow(this), $"Hesap kaydedilemedi.\n\n{ex.Message}", "Hesap", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
