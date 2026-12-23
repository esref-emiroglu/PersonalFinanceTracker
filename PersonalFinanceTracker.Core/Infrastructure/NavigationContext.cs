using System;

namespace PersonalFinanceTracker.Core.Infrastructure;

public sealed record TransactionFilterRequest(
    string? Category = null,
    string? Tag = null,
    string? TransactionType = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    string? SearchQuery = null);

public sealed record MonthlySummaryRequest(int Year, int Month);

public sealed class NavigationContext
{
    public TransactionFilterRequest? PendingTransactionFilter { get; private set; }
    public MonthlySummaryRequest? PendingMonthlySummary { get; private set; }

    public event EventHandler<TransactionFilterRequest>? TransactionsDrillDownRequested;
    public event EventHandler<MonthlySummaryRequest>? MonthlySummaryRequested;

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

    public void RequestMonthlySummary(int year, int month)
    {
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), "Ay 1 ile 12 arasında olmalıdır.");

        var request = new MonthlySummaryRequest(year, month);
        PendingMonthlySummary = request;
        MonthlySummaryRequested?.Invoke(this, request);
    }

    public MonthlySummaryRequest? ConsumePendingMonthlySummary()
    {
        var pending = PendingMonthlySummary;
        PendingMonthlySummary = null;
        return pending;
    }
}
