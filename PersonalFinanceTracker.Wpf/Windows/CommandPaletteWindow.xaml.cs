using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class CommandPaletteWindow : Window
{
    private readonly CommandPaletteViewModel _viewModel;

    public CommandPaletteWindow() : this(new GlobalSearchService(FinanceServiceContainer.CreateDefault())) { }

    internal CommandPaletteWindow(GlobalSearchService searchService)
        : this(new CommandPaletteViewModel(searchService)) { }

    internal CommandPaletteWindow(CommandPaletteViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        RefreshList();
        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
        };
    }

    internal CommandPaletteItem? SelectedResult { get; private set; }

    internal void SetQuery(string query)
    {
        SearchBox.Text = query ?? string.Empty;
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _viewModel.Query = SearchBox.Text;
        RefreshList();
    }

    private void RefreshList()
    {
        var items = _viewModel.Results.Select(ToRowVm).ToList();
        ResultsList.ItemsSource = items;
        if (items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Clamp(_viewModel.SelectedIndex, 0, items.Count - 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
        }

        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountHintText.Text = $"{items.Count} sonuç";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
            return;
        }

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            _viewModel.MoveSelectionDown();
            if (_viewModel.SelectedIndex >= 0 && _viewModel.SelectedIndex < ResultsList.Items.Count)
            {
                ResultsList.SelectedIndex = _viewModel.SelectedIndex;
                ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            }
            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = true;
            _viewModel.MoveSelectionUp();
            if (_viewModel.SelectedIndex >= 0 && _viewModel.SelectedIndex < ResultsList.Items.Count)
            {
                ResultsList.SelectedIndex = _viewModel.SelectedIndex;
                ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            }
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmSelection();
        }
    }

    private void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ConfirmSelection();

    private void ConfirmSelection()
    {
        if (ResultsList.SelectedItem is PaletteRowVm row)
        {
            SelectedResult = row.Item;
            DialogResult = true;
        }
        else if (_viewModel.Results.Count > 0)
        {
            SelectedResult = _viewModel.Results[0];
            DialogResult = true;
        }
    }

    private static PaletteRowVm ToRowVm(CommandPaletteItem item)
    {
        var (bg, border, fg) = item.Kind switch
        {
            CommandPaletteItemKind.Action => ("#12342C", "#1F5C4C", "#34D399"),
            CommandPaletteItemKind.Investment => ("#1A1E3E", "#4338CA", "#A5B4FC"),
            CommandPaletteItemKind.Account => ("#102652", "#2563EB", "#93C5FD"),
            CommandPaletteItemKind.Transaction => ("#2B1826", "#7F1D3A", "#FDA4AF"),
            CommandPaletteItemKind.SavingsGoal => ("#332B14", "#8A6824", "#FDE047"),
            CommandPaletteItemKind.RecurringPlan => ("#0E312E", "#115E59", "#5EEAD4"),
            _ => ("#15284D", "#2B4C8C", "#60A5FA")
        };

        return new PaletteRowVm(
            item,
            item.Badge,
            item.Title,
            item.Subtitle,
            item.DetailValue ?? string.Empty,
            (Brush)new BrushConverter().ConvertFromString(bg)!,
            (Brush)new BrushConverter().ConvertFromString(border)!,
            (Brush)new BrushConverter().ConvertFromString(fg)!);
    }

    private sealed record PaletteRowVm(
        CommandPaletteItem Item,
        string Badge,
        string Title,
        string Subtitle,
        string DetailValue,
        Brush BadgeBackground,
        Brush BadgeBorder,
        Brush BadgeForeground);
}
