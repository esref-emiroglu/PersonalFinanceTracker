using System.Windows;
using System.Windows.Input;

namespace PersonalFinanceTracker.Wpf;

internal enum PasswordDialogMode
{
    Export,
    Import,
    AppLockSet,
    AppLockVerify,
    PdfStatementUnlock
}

public partial class PasswordDialogWindow : Window
{
    private readonly PasswordDialogMode _mode;
    private readonly int _minLength;

    public PasswordDialogWindow() : this(PasswordDialogMode.Export) { }

    internal PasswordDialogWindow(PasswordDialogMode mode, int? minLength = null)
    {
        _mode = mode;
        _minLength = minLength ?? (mode == PasswordDialogMode.AppLockSet ? AppSecurityService.MinSecretLength : mode == PasswordDialogMode.PdfStatementUnlock ? 1 : EncryptedBackupService.MinPasswordLength);
        InitializeComponent();
        ConfigureMode();
        Loaded += (_, _) =>
        {
            PasswordInput.Focus();
            Keyboard.Focus(PasswordInput);
        };
    }

    internal string EnteredPassword { get; private set; } = string.Empty;

    private void ConfigureMode()
    {
        if (_mode == PasswordDialogMode.Export)
        {
            Title = "Şifreli Yedek Dışa Aktar (.pftbak)";
            DialogTitleText.Text = "Şifreli Yedek Oluştur";
            DialogSubtitleText.Text = "PBKDF2-HMAC-SHA256 (600.000) · AES-256-GCM";
            ExportInfoCard.Visibility = Visibility.Visible;
            ExportInfoText.Text = "Parolanızı unutmanız halinde yedeğin kilidi açılamaz. En az 8 karakterli güçlü bir parola belirleyin.";
            ImportWarningCard.Visibility = Visibility.Collapsed;
            ConfirmPanel.Visibility = Visibility.Visible;
            ConfirmButton.Content = "Şifrele ve Dışa Aktar";
        }
        else if (_mode == PasswordDialogMode.AppLockSet)
        {
            Title = "Uygulama Kilidi PIN / Parolası";
            DialogTitleText.Text = "Uygulama Kilidi Belirle";
            DialogSubtitleText.Text = "PBKDF2-HMAC-SHA256 · Rastgele Salt · Yerel Doğrulama";
            ExportInfoCard.Visibility = Visibility.Visible;
            ExportInfoText.Text = $"Açılışta ve hareketsizlik sonrasında uygulanacak en az {_minLength} karakterli PIN veya parola girin.";
            ImportWarningCard.Visibility = Visibility.Collapsed;
            ConfirmPanel.Visibility = Visibility.Visible;
            ConfirmButton.Content = "Kilidi Etkinleştir";
        }
        else if (_mode == PasswordDialogMode.AppLockVerify)
        {
            Title = "Mevcut Kilit Doğrulama";
            DialogTitleText.Text = "Mevcut PIN / Parolayı Doğrula";
            DialogSubtitleText.Text = "Uygulama Kilidi Güvenlik Kontrolü";
            ExportInfoCard.Visibility = Visibility.Collapsed;
            ImportWarningCard.Visibility = Visibility.Collapsed;
            ConfirmPanel.Visibility = Visibility.Collapsed;
            ConfirmButton.Content = "Doğrula ve Devam Et";
        }
        else if (_mode == PasswordDialogMode.PdfStatementUnlock)
        {
            Title = "PDF Hesap Özeti Parolası";
            DialogTitleText.Text = "Şifreli PDF Ekstre Kilidini Aç";
            DialogSubtitleText.Text = "Yalnızca yerelde bellekte çözülür · Parola saklanmaz";
            ExportInfoCard.Visibility = Visibility.Visible;
            ExportInfoText.Text = "Banka tarafından şifrelenmiş PDF hesap özetini yalnızca bellek içinde açmak için parolanızı girin.";
            ImportWarningCard.Visibility = Visibility.Collapsed;
            ConfirmPanel.Visibility = Visibility.Collapsed;
            ConfirmButton.Content = "Kilidi Aç ve Ayrıştır";
        }
        else
        {
            Title = "Şifreli Yedekten Geri Yükle (.pftbak)";
            DialogTitleText.Text = "Şifreli Yedek Kilidini Aç";
            DialogSubtitleText.Text = "PBKDF2-HMAC-SHA256 (600.000) · AES-256-GCM";
            ExportInfoCard.Visibility = Visibility.Collapsed;
            ImportWarningCard.Visibility = Visibility.Visible;
            ConfirmPanel.Visibility = Visibility.Collapsed;
            ConfirmButton.Content = "Çöz ve Geri Yükle";
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Input_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ErrorText.Visibility == Visibility.Visible)
            ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel_Click(this, e);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Confirm_Click(this, e);
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var password = PasswordInput.Password;
        if (_mode is PasswordDialogMode.Export or PasswordDialogMode.AppLockSet)
        {
            if (string.IsNullOrWhiteSpace(password) || password.Length < _minLength)
            {
                ShowError($"Parola en az {_minLength} karakter olmalıdır.");
                PasswordInput.Focus();
                return;
            }

            if (!string.Equals(password, ConfirmPasswordInput.Password, StringComparison.Ordinal))
            {
                ShowError("Girilen parolalar birbiriyle eşleşmiyor.");
                ConfirmPasswordInput.Focus();
                return;
            }
        }
        else
        {
            if (string.IsNullOrEmpty(password))
            {
                ShowError("Devam etmek için PIN veya parolanızı girin.");
                PasswordInput.Focus();
                return;
            }
        }

        EnteredPassword = password;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        EnteredPassword = string.Empty;
        DialogResult = false;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
