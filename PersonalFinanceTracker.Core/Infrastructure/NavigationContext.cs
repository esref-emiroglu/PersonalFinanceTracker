using System;

namespace PersonalFinanceTracker.Core.Infrastructure;

public sealed record TransactionFilterRequest(
    string? Category = null,
    string? Tag = null,
    string? TransactionType = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    string? SearchQuery = null);

public sealed class NavigationContext
{
    public TransactionFilterRequest? PendingTransactionFilter { get; private set; }

    public event EventHandler<TransactionFilterRequest>? TransactionsDrillDownRequested;

    public void RequestTransactionsDrillDown(TransactionFilterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        PendingTransactionFilter = request;
        TransactionsDrillDownRequested?.Invoke(this, request);
    }

    public TransactionFilterRequest? ConsumePendingTransactionFilter()
    {
        var pending = PendingTransactionFilter;
        PendingTransactionFilter = null;
        return pending;
    }
}
