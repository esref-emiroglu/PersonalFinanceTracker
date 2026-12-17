using System.Windows;
using System.Windows.Input;

namespace PersonalFinanceTracker.Wpf;

public partial class SavingsGoalEntryWindow : Window
{
    private readonly int _id;

    internal SavingsGoalWriteRecord? Result { get; private set; }

    internal SavingsGoalEntryWindow(SavingsGoalWriteRecord? existing = null)
    {
        InitializeComponent();
        _id = existing?.Id ?? 0;
        NameBox.Text = existing?.Name ?? string.Empty;
        TargetBox.Text = existing?.TargetAmount.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")) ?? string.Empty;
        SavedBox.Text = existing is null
            ? "0"
            : existing.SavedAmount.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));

        if (existing is not null)
        {
            Title = "Birikim hedefini düzenle";
            DialogTitle.Text = "Hedefi düzenle";
            DialogSubtitle.Text = "Hedef tutarını ve mevcut birikimi güncelleyin";
            SaveButton.Content = "Değişiklikleri Kaydet";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ShowError("Hedef adı boş bırakılamaz.");
            NameBox.Focus();
            return;
        }
        if (!TurkishAmountParser.TryParse(TargetBox.Text, out var target) || target <= 0)
        {
            ShowError("Hedef tutarı sıfırdan büyük geçerli bir sayı olmalı. Örnek: 25.000,00");
            TargetBox.Focus();
            return;
        }
        if (!TurkishAmountParser.TryParse(SavedBox.Text, out var saved) || saved < 0)
        {
            ShowError("Mevcut birikim sıfır veya daha büyük geçerli bir sayı olmalı.");
            SavedBox.Focus();
            return;
        }

        Result = new SavingsGoalWriteRecord(_id, name, target, saved);
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
