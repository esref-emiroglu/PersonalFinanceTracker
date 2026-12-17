namespace PersonalFinanceTracker.Core;

/// <summary>Small in-memory page history. Workspace changes can reset the history without changing the current page.</summary>
internal sealed class PageNavigationHistory<T> where T : notnull
{
    private readonly Stack<T> _back = new();
    private readonly Stack<T> _forward = new();

    public PageNavigationHistory(T initialPage) => Current = initialPage;

    public T Current { get; private set; }
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    public bool Navigate(T page)
    {
        if (EqualityComparer<T>.Default.Equals(Current, page)) return false;
        _back.Push(Current);
        Current = page;
        _forward.Clear();
        return true;
    }

    public bool TryGoBack(out T page)
    {
        if (!CanGoBack) { page = Current; return false; }
        _forward.Push(Current);
        Current = _back.Pop();
        page = Current;
        return true;
    }

    public bool TryGoForward(out T page)
    {
        if (!CanGoForward) { page = Current; return false; }
        _back.Push(Current);
        Current = _forward.Pop();
        page = Current;
        return true;
    }

    public void Reset(T currentPage)
    {
        _back.Clear();
        _forward.Clear();
        Current = currentPage;
    }
}
