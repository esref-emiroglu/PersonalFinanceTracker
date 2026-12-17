namespace PersonalFinanceTracker.Core;

internal sealed class MarketDataSyncService
{
    private readonly MarketDataService _marketDataService;

    internal MarketDataSyncService(FinanceDatabase database, int workspaceId, IMarketDataProvider? provider = null)
    {
        _marketDataService = new MarketDataService(database, workspaceId, provider);
    }

    internal Task<MarketRefreshResult> RefreshPortfolioAndRatesAsync(CancellationToken cancellationToken = default) =>
        _marketDataService.RefreshPortfolioAndRatesAsync(cancellationToken);
}
