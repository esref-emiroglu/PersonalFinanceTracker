using System.Globalization;
using System.Text.RegularExpressions;

namespace PersonalFinanceTracker.Core;

internal sealed record MonthlyCategoryDeltaRow(
    string Category,
    decimal CurrentAmount,
    decimal PreviousAmount,
    decimal SharePercent,
    decimal? ChangePercent);

internal sealed record MonthlyTopExpenseRow(
    DateTime Date,
    string Description,
    string Category,
    decimal Amount,
    string InstallmentTag);

internal sealed record MonthlyDailyPacePoint(
    int Day,
    DateTime Date,
    decimal ExpenseAmount,
    decimal IncomeAmount);

internal sealed record MonthlyWeeklyPacePoint(
    int WeekIndex,
    string Label,
    decimal ExpenseAmount,
    decimal IncomeAmount);

internal sealed record MonthlyStatementSummary(
    int Year,
    int Month,
    decimal TotalIncome,
    decimal TotalExpense,
    decimal NetAmount,
    decimal SavingsRatePercent,
    decimal InstallmentExpenseTotal,
    int InstallmentExpenseCount,
    decimal RefundTotal,
    int RefundCount,
    decimal PreviousMonthExpense,
    IReadOnlyList<MonthlyCategoryDeltaRow> Categories,
    IReadOnlyList<MonthlyTopExpenseRow> TopExpenses,
    IReadOnlyList<MonthlyDailyPacePoint> DailyPace,
    IReadOnlyList<MonthlyWeeklyPacePoint> WeeklyPace);

internal sealed partial class MonthlyStatementSummaryService
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    [GeneratedRegex(@"\b\d{1,2}\s*/\s*\d{1,2}\s*taksid?[iı]?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InstallmentTextRegex();

    internal MonthlyStatementSummary Build(
        int year,
        int month,
        IReadOnlyList<FinanceTransaction> transactions,
        IReadOnlyDictionary<int, IReadOnlyList<TransactionSplitItem>>? splitsByTxId = null,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? tagsByTxId = null,
        IReadOnlyDictionary<int, StatementImportMetadataRecord>? importMetaByTxId = null)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        if (month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(month));

        var monthStart = new DateTime(year, month, 1);
        var daysInMonth = DateTime.DaysInMonth(year, month);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var prevStart = monthStart.AddMonths(-1);
        var prevEnd = monthStart.AddDays(-1);

        var curTransactions = transactions
            .Where(t => t.Date.Date >= monthStart && t.Date.Date <= monthEnd)
            .ToList();
        var prevTransactions = transactions
            .Where(t => t.Date.Date >= prevStart && t.Date.Date <= prevEnd)
            .ToList();

        decimal totalIncome = 0m;
        decimal totalExpense = 0m;
        decimal refundTotal = 0m;
        var refundCount = 0;
        decimal installmentTotal = 0m;
        var installmentCount = 0;

        var curCatTotals = new Dictionary<string, decimal>(Tr.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase));
        var prevCatTotals = new Dictionary<string, decimal>(Tr.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase));
        var dailyExpense = new decimal[daysInMonth + 1];
        var dailyIncome = new decimal[daysInMonth + 1];
        var topExpenseCandidates = new List<MonthlyTopExpenseRow>();

        bool IsRefund(FinanceTransaction tx)
        {
            if (tx.Type != "Gelir")
                return false;
            if (importMetaByTxId is not null && importMetaByTxId.TryGetValue(tx.Id, out var meta) && meta.IsRefund)
                return true;
            if (tagsByTxId is not null && tagsByTxId.TryGetValue(tx.Id, out var tags)
                && tags.Any(t => t.Equals("#iade", StringComparison.OrdinalIgnoreCase) || t.Equals("iade", StringComparison.OrdinalIgnoreCase)))
                return true;
            return tx.Category.Equals("İade", StringComparison.OrdinalIgnoreCase)
                || tx.Category.Equals("Refund", StringComparison.OrdinalIgnoreCase);
        }

        string ResolveInstallmentTag(FinanceTransaction tx)
        {
            if (importMetaByTxId is not null && importMetaByTxId.TryGetValue(tx.Id, out var meta) && !string.IsNullOrWhiteSpace(meta.InstallmentTag))
                return meta.InstallmentTag;
            var match = InstallmentTextRegex().Match(tx.Description ?? string.Empty);
            if (match.Success)
                return match.Value;
            if (tagsByTxId is not null && tagsByTxId.TryGetValue(tx.Id, out var tags)
                && tags.Any(t => t.Equals("#taksit", StringComparison.OrdinalIgnoreCase) || t.Equals("taksit", StringComparison.OrdinalIgnoreCase)))
                return "Taksit";
            return string.Empty;
        }

        foreach (var tx in curTransactions)
        {
            var day = Math.Clamp(tx.Date.Day, 1, daysInMonth);
            if (tx.Type == "Gelir")
            {
                if (IsRefund(tx))
                {
                    refundTotal += tx.Amount;
                    refundCount++;
                }
                totalIncome += tx.Amount;
                dailyIncome[day] += tx.Amount;
            }
            else if (tx.Type == "Gider")
            {
                totalExpense += tx.Amount;
                dailyExpense[day] += tx.Amount;

                var instTag = ResolveInstallmentTag(tx);
                if (instTag.Length > 0)
                {
                    installmentTotal += tx.Amount;
                    installmentCount++;
                }

                if (splitsByTxId is not null && splitsByTxId.TryGetValue(tx.Id, out var splits) && splits.Count > 0)
                {
                    foreach (var s in splits)
                        AddCategoryAmount(curCatTotals, s.Category, s.Amount);
                }
                else
                {
                    AddCategoryAmount(curCatTotals, tx.Category, tx.Amount);
                }

                topExpenseCandidates.Add(new MonthlyTopExpenseRow(
                    tx.Date.Date,
                    tx.Description,
                    tx.Category,
                    tx.Amount,
                    instTag));
            }
        }

        decimal prevExpenseTotal = 0m;
        foreach (var tx in prevTransactions.Where(t => t.Type == "Gider"))
        {
            prevExpenseTotal += tx.Amount;
            if (splitsByTxId is not null && splitsByTxId.TryGetValue(tx.Id, out var splits) && splits.Count > 0)
            {
                foreach (var s in splits)
                    AddCategoryAmount(prevCatTotals, s.Category, s.Amount);
            }
            else
            {
                AddCategoryAmount(prevCatTotals, tx.Category, tx.Amount);
            }
        }

        var netAmount = decimal.Round(totalIncome - totalExpense, 2);
        var savingsRate = totalIncome > 0m
            ? decimal.Round((netAmount / totalIncome) * 100m, 1)
            : 0m;

        var categories = curCatTotals
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, Tr.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase))
            .Select(kv =>
            {
                var prev = prevCatTotals.GetValueOrDefault(kv.Key);
                var share = totalExpense > 0m ? decimal.Round((kv.Value / totalExpense) * 100m, 1) : 0m;
                decimal? changePct = prev > 0m
                    ? decimal.Round(((kv.Value - prev) / prev) * 100m, 1)
                    : null;
                return new MonthlyCategoryDeltaRow(kv.Key, decimal.Round(kv.Value, 2), decimal.Round(prev, 2), share, changePct);
            })
            .ToList();

        var topExpenses = topExpenseCandidates
            .OrderByDescending(x => x.Amount)
            .ThenByDescending(x => x.Date)
            .Take(5)
            .ToList();

        var dailyPace = new List<MonthlyDailyPacePoint>(daysInMonth);
        for (var d = 1; d <= daysInMonth; d++)
        {
            dailyPace.Add(new MonthlyDailyPacePoint(
                d,
                new DateTime(year, month, d),
                decimal.Round(dailyExpense[d], 2),
                decimal.Round(dailyIncome[d], 2)));
        }

        var weeklyPace = new List<MonthlyWeeklyPacePoint>();
        var weekCount = (int)Math.Ceiling(daysInMonth / 7d);
        for (var w = 0; w < weekCount; w++)
        {
            var startDay = w * 7 + 1;
            var endDay = Math.Min(daysInMonth, (w + 1) * 7);
            decimal wExp = 0m;
            decimal wInc = 0m;
            for (var d = startDay; d <= endDay; d++)
            {
                wExp += dailyExpense[d];
                wInc += dailyIncome[d];
            }
            weeklyPace.Add(new MonthlyWeeklyPacePoint(w + 1, $"{startDay}-{endDay}", decimal.Round(wExp, 2), decimal.Round(wInc, 2)));
        }

        return new MonthlyStatementSummary(
            year,
            month,
            decimal.Round(totalIncome, 2),
            decimal.Round(totalExpense, 2),
            netAmount,
            savingsRate,
            decimal.Round(installmentTotal, 2),
            installmentCount,
            decimal.Round(refundTotal, 2),
            refundCount,
            decimal.Round(prevExpenseTotal, 2),
            categories,
            topExpenses,
            dailyPace,
            weeklyPace);
    }

    private static void AddCategoryAmount(Dictionary<string, decimal> map, string? category, decimal amount)
    {
        var key = string.IsNullOrWhiteSpace(category) ? "Diğer" : category.Trim();
        map[key] = map.GetValueOrDefault(key) + amount;
    }
}
