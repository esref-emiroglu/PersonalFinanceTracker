namespace PersonalFinanceTracker.Core;

internal sealed class CommandPaletteViewModel : ObservableObject
{
    private readonly GlobalSearchService _searchService;
    private string _query = string.Empty;
    private IReadOnlyList<CommandPaletteItem> _results = [];
    private int _selectedIndex = -1;

    internal CommandPaletteViewModel(GlobalSearchService searchService)
    {
        _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
        RefreshResults();
    }

    public string Query
    {
        get => _query;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _query, normalized))
                RefreshResults();
        }
    }

    public IReadOnlyList<CommandPaletteItem> Results
    {
        get => _results;
        private set => SetProperty(ref _results, value);
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (SetProperty(ref _selectedIndex, value))
                OnPropertyChanged(nameof(SelectedItem));
        }
    }

    public CommandPaletteItem? SelectedItem =>
        _selectedIndex >= 0 && _selectedIndex < _results.Count ? _results[_selectedIndex] : null;

    public void RefreshResults()
    {
        Results = _searchService.Search(_query);
        SelectedIndex = _results.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(SelectedItem));
    }

    public void MoveSelectionDown()
    {
        if (_results.Count == 0) return;
        SelectedIndex = (_selectedIndex + 1) % _results.Count;
    }

    public void MoveSelectionUp()
    {
        if (_results.Count == 0) return;
        SelectedIndex = _selectedIndex <= 0 ? _results.Count - 1 : _selectedIndex - 1;
    }
}
