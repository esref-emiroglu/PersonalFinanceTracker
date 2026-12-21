using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class ThemedMessageDialog : Window
{
    private readonly MessageBoxButton _buttonMode;
    private MessageBoxResult _primaryResult = MessageBoxResult.OK;
    private MessageBoxResult _secondaryResult = MessageBoxResult.Cancel;
    private MessageBoxResult _tertiaryResult = MessageBoxResult.Cancel;
    private MessageBoxResult _escapeResult = MessageBoxResult.OK;

    internal MessageBoxResult Outcome { get; private set; } = MessageBoxResult.None;

    internal ThemedMessageDialog(
        string message,
        string title,
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None)
    {
        InitializeComponent();
        _buttonMode = button;
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? "Personal Finance Tracker" : title;
        Title = resolvedTitle;
        TitleText.Text = resolvedTitle;
        MessageText.Text = message ?? string.Empty;

        ConfigureIcon(icon);
        ConfigureButtons(button);
    }

    internal static MessageBoxResult Show(
        string messageBoxText,
        string caption,
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None)
        => Show(null, messageBoxText, caption, button, icon);

    internal static MessageBoxResult Show(
        Window? owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None)
    {
        if (Application.Current is null)
            return MessageBox.Show(messageBoxText, caption, button, icon);

        try
        {
            var dialog = new ThemedMessageDialog(messageBoxText, caption, button, icon);
            var usableOwner = owner ?? ResolveActiveOwner();
            if (usableOwner is not null && usableOwner.IsLoaded && usableOwner.IsVisible)
            {
                dialog.Owner = usableOwner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();
            return dialog.Outcome == MessageBoxResult.None ? dialog._escapeResult : dialog.Outcome;
        }
        catch
        {
            // Catastrophic fallback if startup resources are not yet loaded
            return owner is not null
                ? MessageBox.Show(owner, messageBoxText, caption, button, icon)
                : MessageBox.Show(messageBoxText, caption, button, icon);
        }
    }

    private static Window? ResolveActiveOwner()
    {
        var app = Application.Current;
        if (app is null)
            return null;

        foreach (Window win in app.Windows)
        {
            if (win.IsActive && win.IsLoaded && win.IsVisible)
                return win;
        }

        var main = app.MainWindow;
        return main is not null && main.IsLoaded && main.IsVisible ? main : null;
    }

    private void ConfigureIcon(MessageBoxImage icon)
    {
        switch (icon)
        {
            case MessageBoxImage.Error:
                IconBadge.Visibility = Visibility.Visible;
                IconBadge.Background = TryBrush("Theme.ExpenseSurface");
                IconBadge.BorderBrush = TryBrush("Theme.Expense");
                IconGlyph.Foreground = TryBrush("Theme.Expense");
                IconGlyph.Text = "!";
                break;
            case MessageBoxImage.Warning:
                IconBadge.Visibility = Visibility.Visible;
                IconBadge.Background = TryBrush("Theme.WarningSurface");
                IconBadge.BorderBrush = TryBrush("Theme.Warning");
                IconGlyph.Foreground = TryBrush("Theme.WarningFg");
                IconGlyph.Text = "!";
                break;
            case MessageBoxImage.Question:
                IconBadge.Visibility = Visibility.Visible;
                IconBadge.Background = TryBrush("Theme.AccentSurface");
                IconBadge.BorderBrush = TryBrush("Theme.AccentPrimary");
                IconGlyph.Foreground = TryBrush("Theme.AccentPrimary");
                IconGlyph.Text = "?";
                break;
            case MessageBoxImage.Information:
                IconBadge.Visibility = Visibility.Visible;
                IconBadge.Background = TryBrush("Theme.IncomeSurface");
                IconBadge.BorderBrush = TryBrush("Theme.Income");
                IconGlyph.Foreground = TryBrush("Theme.Income");
                IconGlyph.Text = "i";
                break;
            default:
                IconBadge.Visibility = Visibility.Visible;
                IconBadge.Background = TryBrush("Theme.AccentSurface");
                IconBadge.BorderBrush = TryBrush("Theme.Border");
                IconGlyph.Foreground = TryBrush("Theme.AccentPrimary");
                IconGlyph.Text = "i";
                break;
        }
    }

    private Brush? TryBrush(string resourceKey)
        => TryFindResource(resourceKey) as Brush;

    private void ConfigureButtons(MessageBoxButton button)
    {
        var okText = LocalizationManager.GetString("Str.Dialog.Ok", "Tamam");
        var cancelText = LocalizationManager.GetString("Str.Dialog.Cancel", "İptal");
        var yesText = LocalizationManager.GetString("Str.Dialog.Yes", "Evet");
        var noText = LocalizationManager.GetString("Str.Dialog.No", "Hayır");

        switch (button)
        {
            case MessageBoxButton.OKCancel:
                PrimaryButton.Content = okText;
                _primaryResult = MessageBoxResult.OK;
                SecondaryButton.Content = cancelText;
                SecondaryButton.Visibility = Visibility.Visible;
                _secondaryResult = MessageBoxResult.Cancel;
                TertiaryButton.Visibility = Visibility.Collapsed;
                _escapeResult = MessageBoxResult.Cancel;
                break;

            case MessageBoxButton.YesNo:
                PrimaryButton.Content = yesText;
                _primaryResult = MessageBoxResult.Yes;
                SecondaryButton.Content = noText;
                SecondaryButton.Visibility = Visibility.Visible;
                _secondaryResult = MessageBoxResult.No;
                TertiaryButton.Visibility = Visibility.Collapsed;
                _escapeResult = MessageBoxResult.No;
                break;

            case MessageBoxButton.YesNoCancel:
                PrimaryButton.Content = yesText;
                _primaryResult = MessageBoxResult.Yes;
                SecondaryButton.Content = noText;
                SecondaryButton.Visibility = Visibility.Visible;
                _secondaryResult = MessageBoxResult.No;
                TertiaryButton.Content = cancelText;
                TertiaryButton.Visibility = Visibility.Visible;
                _tertiaryResult = MessageBoxResult.Cancel;
                _escapeResult = MessageBoxResult.Cancel;
                break;

            default:
                PrimaryButton.Content = okText;
                _primaryResult = MessageBoxResult.OK;
                SecondaryButton.Visibility = Visibility.Collapsed;
                TertiaryButton.Visibility = Visibility.Collapsed;
                _escapeResult = MessageBoxResult.OK;
                break;
        }
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
        => Complete(_primaryResult, dialogResult: _primaryResult is MessageBoxResult.OK or MessageBoxResult.Yes);

    private void Secondary_Click(object sender, RoutedEventArgs e)
        => Complete(_secondaryResult, dialogResult: false);

    private void Tertiary_Click(object sender, RoutedEventArgs e)
        => Complete(_tertiaryResult, dialogResult: false);

    private void Close_Click(object sender, RoutedEventArgs e)
        => Complete(_escapeResult, dialogResult: false);

    private void Complete(MessageBoxResult result, bool dialogResult)
    {
        Outcome = result;
        DialogResult = dialogResult;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Complete(_escapeResult, dialogResult: false);
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (_buttonMode is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel && SecondaryButton.IsFocused)
                Complete(_secondaryResult, dialogResult: false);
            else if (_buttonMode == MessageBoxButton.YesNoCancel && TertiaryButton.IsFocused)
                Complete(_tertiaryResult, dialogResult: false);
            else if (_buttonMode == MessageBoxButton.OKCancel && SecondaryButton.IsFocused)
                Complete(_secondaryResult, dialogResult: false);
            else
                Complete(_primaryResult, dialogResult: true);
        }
    }
}
