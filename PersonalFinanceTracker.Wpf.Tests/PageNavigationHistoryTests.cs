using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class PageNavigationHistoryTests
{
    [Fact]
    public void BackAndForwardMoveBetweenPagesWithoutDuplicateEntries()
    {
        var history = new PageNavigationHistory<string>("overview");
        Assert.False(history.Navigate("overview"));
        Assert.True(history.Navigate("transactions"));
        Assert.True(history.Navigate("accounts"));
        Assert.True(history.TryGoBack(out var back));
        Assert.Equal("transactions", back);
        Assert.True(history.TryGoForward(out var forward));
        Assert.Equal("accounts", forward);
        Assert.True(history.TryGoBack(out back));
        Assert.Equal("transactions", back);
    }

    [Fact]
    public void NewNavigationClearsForwardHistoryAndWorkspaceResetClearsAllHistory()
    {
        var history = new PageNavigationHistory<string>("overview");
        history.Navigate("transactions");
        Assert.True(history.TryGoBack(out _));
        history.Navigate("budgets");
        Assert.False(history.CanGoForward);

        history.Navigate("reports");
        history.Reset(history.Current);
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Equal("reports", history.Current);
    }
}
