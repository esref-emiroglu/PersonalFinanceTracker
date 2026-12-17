using System.Windows;
using System.Windows.Controls;

namespace PersonalFinanceTracker.Wpf;

public partial class WorkspaceEntryWindow : Window
{
    private readonly WorkspaceRecord? _editing;

    public WorkspaceEntryWindow()
    {
        InitializeComponent();
        TypePicker.SelectedIndex = 0;
    }

    internal WorkspaceEntryWindow(WorkspaceRecord workspace) : this()
    {
        _editing = workspace;
        Title = "Çalışma alanını düzenle";
        TitleText.Text = "Çalışma alanını düzenle";
        SubtitleText.Text = "Seçili çalışma alanının adını güncelleyin.";
        NameBox.Text = workspace.Name;
        TypePicker.SelectedIndex = workspace.Type == WorkspaceType.Business ? 1 : 0;
        TypePicker.IsEnabled = false;
        SaveButton.Content = "Değişiklikleri Kaydet";
    }

    internal string WorkspaceName => NameBox.Text.Trim();
    internal WorkspaceType WorkspaceType => _editing?.Type ??
        ((TypePicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Business" ?
            PersonalFinanceTracker.Core.WorkspaceType.Business : PersonalFinanceTracker.Core.WorkspaceType.Personal);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(WorkspaceName))
        {
            ErrorText.Text = "Çalışma alanı adı boş olamaz.";
            NameBox.Focus();
            return;
        }
        if (WorkspaceName.Length > 100)
        {
            ErrorText.Text = "Çalışma alanı adı en fazla 100 karakter olabilir.";
            NameBox.Focus();
            return;
        }
        if (TypePicker.SelectedItem is not ComboBoxItem)
        {
            ErrorText.Text = "Kişisel veya İşletme türünü seçin.";
            TypePicker.Focus();
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
