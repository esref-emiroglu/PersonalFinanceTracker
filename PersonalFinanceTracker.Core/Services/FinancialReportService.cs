namespace PersonalFinanceTracker.Core;

/// <summary>Builds cash-flow management reports from transaction rows only.</summary>
internal sealed class FinancialReportService
{
    public FinancialReportResult Create(
        IEnumerable<FinanceTransaction> transactions,
        DateTime startDate,
        DateTime endDate,
        IReadOnlyDictionary<int, IReadOnlyList<TransactionSplitItem>>? splitsByTransaction = null)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var start = startDate.Date;
        var end = endDate.Date;
        if (end < start)
            throw new ArgumentException("Bitiş tarihi başlangıç tarihinden önce olamaz.", nameof(endDate));

        var selected = transactions.Where(x => x.Date.Date >= start && x.Date.Date <= end &&
            (x.Type == "Gelir" || x.Type == "Gider")).ToList();
        var income = selected.Where(x => x.Type == "Gelir").Sum(x => x.Amount);
        var expense = selected.Where(x => x.Type == "Gider").Sum(x => x.Amount);
        var monthStart = new DateTime(start.Year, start.Month, 1);
        var monthEnd = new DateTime(end.Year, end.Month, 1);
        var monthly = new List<MonthlyFinancialReport>();
        for (var month = monthStart; month <= monthEnd; month = month.AddMonths(1))
        {
            var rows = selected.Where(x => x.Date.Year == month.Year && x.Date.Month == month.Month).ToList();
            monthly.Add(new MonthlyFinancialReport(month,
                rows.Where(x => x.Type == "Gelir").Sum(x => x.Amount),
                rows.Where(x => x.Type == "Gider").Sum(x => x.Amount)));
        }

        var categories = TransactionSplitStore
            .ExpandForCategoryAnalytics(selected.Where(x => x.Type == "Gider"), splitsByTransaction)
            .GroupBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CategoryFinancialReport(g.First().Category,
                g.Sum(x => x.Amount), expense == 0 ? 0m : g.Sum(x => x.Amount) / expense * 100m, g.Count()))
            .OrderByDescending(x => x.Expense).ThenBy(x => x.Category, StringComparer.CurrentCultureIgnoreCase).ToList();

        var count = selected.Count;
        var average = count == 0 ? 0m : selected.Sum(x => x.Amount) / count;
        return new FinancialReportResult(start, end, income, expense, income - expense, count, average, monthly, categories);
    }
}
