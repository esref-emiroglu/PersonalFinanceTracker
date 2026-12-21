using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

public partial class AccountMovementsWindow : Window
{
    private readonly FinanceDatabase _database;
    private readonly WorkspaceContext _workspace;
    private AccountMovementStore _store;

    internal AccountMovementsWindow(FinanceDatabase database, WorkspaceContext workspace)
    {
        _database = database;
        _workspace = workspace;
        _store = new AccountMovementStore(database, workspace.WorkspaceId);
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        _store = new AccountMovementStore(_database, _workspace.WorkspaceId);
        try
        {
            var rows = _store.Load().Select(movement => new AccountMovementRow(movement)).ToList();
            MovementGrid.ItemsSource = rows;
            CountText.Text = $"{rows.Count.ToString("N0", CultureInfo.GetCultureInfo("tr-TR"))} hareket";
            StatusText.Text = rows.Count == 0 ? "Henüz transfer veya kart ödemesi yok." : "İptal edilen hareketler listede kalır ve aktif bakiyeyi etkilemez.";
        }
        catch (Exception ex)
        {
            MovementGrid.ItemsSource = null;
            CountText.Text = "0 hareket";
            StatusText.Text = $"Hareket geçmişi yüklenemedi: {ex.Message}";
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountMovement movement } || movement.IsCancelled) return;
        try
        {
            var accounts = new FinancialAccountStore(_database, _workspace.WorkspaceId).Load(includeArchived: true);
            var dialog = new AccountMovementEntryWindow(accounts, movement.Type, movement) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;
            _store.Update(movement.Id, dialog.Result);
            Refresh();
            StatusText.Text = "Hareket güncellendi; eski ve yeni bakiye etkileri tek veritabanı transaction'ında uygulandı.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Hareket düzenlenemedi.\n\n{ex.Message}", "Hareket düzenleme", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountMovement movement } || movement.IsCancelled) return;
        var confirmation = new AccountMovementConfirmWindow(movement) { Owner = this };
        if (confirmation.ShowDialog() != true) return;
        try
        {
            _store.Cancel(movement.Id);
            Refresh();
            StatusText.Text = "Hareket iptal edildi. Kayıt geçmişte tutuluyor; bakiyeler yeniden hesaplandı.";
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Hareket iptal edilemedi.\n\n{ex.Message}", "Hareket iptali", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private sealed class AccountMovementRow
    {
        internal AccountMovement Movement { get; }
        internal string DateDisplay => Movement.Date.ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("tr-TR"));
        internal string TypeLabel => Movement.Type == AccountMovementType.Transfer ? "Para transferi" : "Kart borcu ödemesi";
        internal string AmountDisplay => Movement.CurrencyCode == "TRY"
            ? Movement.Amount.ToString("C2", CultureInfo.GetCultureInfo("tr-TR"))
            : $"{Movement.Amount.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))} {Movement.CurrencyCode}";
        internal string SourceName => Movement.SourceName;
        internal string TargetName => Movement.TargetName;
        internal string Description => Movement.Description;
        internal string StatusLabel => Movement.IsCancelled ? "İptal edildi" : "Aktif";
        internal bool CanEdit => !Movement.IsCancelled;
        internal bool CanCancel => !Movement.IsCancelled;
        internal AccountMovementRow(AccountMovement movement) => Movement = movement;
    }
}
