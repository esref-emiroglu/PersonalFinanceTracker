using System.Globalization;
using System.IO;

namespace PersonalFinanceTracker.Core;

internal sealed record AnnualMonthlySummaryRow(
    int Month,
    string MonthName,
    decimal Income,
    decimal Expense,
    decimal NetSavings,
    decimal SavingsRatePercent);

internal sealed record AssetClassRealizedPnLRow(
    InvestmentAssetType AssetType,
    string AssetTypeLabel,
    decimal RealizedProfitLossBase,
    decimal DividendIncomeBase,
    int SellCount,
    int DividendCount);

internal sealed record TaggedAnnualExpenseRow(
    string Tag,
    decimal ExpenseAmount,
    int TransactionCount);

internal sealed record AnnualTaxSummaryReport(
    int Year,
    string BaseCurrency,
    decimal TotalIncome,
    decimal TotalExpense,
    decimal NetSavings,
    decimal AverageSavingsRatePercent,
    decimal TotalRealizedProfitLossBase,
    decimal TotalDividendIncomeBase,
    decimal TotalLoanInterestPaidBase,
    IReadOnlyList<AnnualMonthlySummaryRow> Months,
    IReadOnlyList<AssetClassRealizedPnLRow> RealizedByAssetClass,
    IReadOnlyList<TaggedAnnualExpenseRow> TaggedExpenses,
    IReadOnlyList<TaggedAnnualExpenseRow> HighlightedTaxTagExpenses);

/// <summary>
/// Generates fiscal-year financial &amp; tax summaries covering monthly cash flow, realized investment P&amp;L by asset class,
/// dividend/coupon income, paid loan interest, and categorized/deductible #tag expenses.
/// </summary>
internal sealed class AnnualTaxAndSummaryService
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    internal static readonly string[] DefaultHighlightTags =
    [
        "#is-gideri",
        "#egitim",
        "#saglik",
        "#bagis",
        "#vergi"
    ];

    internal AnnualTaxSummaryReport BuildAnnualSummary(
        FinanceDatabase database,
        int workspaceId,
        int year,
        string? baseCurrency = null,
        IEnumerable<string>? highlightTags = null,
        IReadOnlyList<ExchangeRateQuote>? preloadedRates = null,
        IReadOnlyList<InvestmentHolding>? preloadedHoldings = null,
        IReadOnlyList<InvestmentTransaction>? preloadedInvTxs = null,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? preloadedTagsByTx = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        if (year is < 1900 or > 2100) throw new ArgumentOutOfRangeException(nameof(year));

        var targetCurrency = string.IsNullOrWhiteSpace(baseCurrency)
            ? NormalizeCurrency(new AppPreferenceStore(database).Load().BaseCurrency)
            : NormalizeCurrency(baseCurrency);
        var yearStart = new DateTime(year, 1, 1);
        var yearEnd = new DateTime(year, 12, 31);

        var highlightSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in highlightTags ?? DefaultHighlightTags)
        {
            var normalized = TransactionTagStore.NormalizeTag(tag);
            if (!string.IsNullOrWhiteSpace(normalized))
                highlightSet.Add(normalized);
        }

        if (!File.Exists(database.PathName))
        {
            return new AnnualTaxSummaryReport(
                year,
                targetCurrency,
                0m, 0m, 0m, 0m, 0m, 0m, 0m,
                BuildEmptyMonths(year),
                [],
                [],
                []);
        }

        var rates = preloadedRates ?? new ExchangeRateStore(database).LoadAll();
        var transactions = new ReadOnlyFinanceStore(database, workspaceId)
            .LoadTransactionsBetween(yearStart, yearEnd);

        // 1. 12-Month Income / Expense / Savings Table (converted from TRY when baseCurrency differs)
        var months = new List<AnnualMonthlySummaryRow>(12);
        var groupedMonths = transactions.GroupBy(t => t.Date.Month)
            .ToDictionary(g => g.Key, g => g.ToList());

        for (var month = 1; month <= 12; month++)
        {
            var monthDate = new DateTime(year, month, 1);
            var monthName = Turkish.TextInfo.ToTitleCase(monthDate.ToString("MMMM", Turkish));
            groupedMonths.TryGetValue(month, out var list);

            var rawIncome = list?.Where(t => t.Type == "Gelir").Sum(t => t.Amount) ?? 0m;
            var rawExpense = list?.Where(t => t.Type == "Gider").Sum(t => t.Amount) ?? 0m;

            var income = ConvertAmount(rawIncome, "TRY", targetCurrency, rates);
            var expense = ConvertAmount(rawExpense, "TRY", targetCurrency, rates);
            var net = decimal.Round(income - expense, 2);
            var ratePct = income > 0m ? decimal.Round((net / income) * 100m, 1) : 0m;

            months.Add(new AnnualMonthlySummaryRow(
                month,
                monthName,
                decimal.Round(income, 2),
                decimal.Round(expense, 2),
                net,
                ratePct));
        }

        var totalIncome = decimal.Round(months.Sum(m => m.Income), 2);
        var totalExpense = decimal.Round(months.Sum(m => m.Expense), 2);
        var totalNet = decimal.Round(totalIncome - totalExpense, 2);
        var avgSavingsRate = totalIncome > 0m ? decimal.Round((totalNet / totalIncome) * 100m, 1) : 0m;

        // 2. Realized P&L & Dividends by Asset Class
        var holdingsById = (preloadedHoldings ?? new InvestmentStore(database, workspaceId).Load())
            .ToDictionary(h => h.Id, h => h);
        var invTxs = (preloadedInvTxs ?? new InvestmentTransactionStore(database, workspaceId).Load())
            .Where(t => !t.IsCancelled
                && t.TransactionDate.Year == year
                && (t.TransactionType == InvestmentTransactionType.Sell || t.TransactionType == InvestmentTransactionType.Dividend))
            .ToList();

        var pnlMap = new Dictionary<InvestmentAssetType, (decimal Realized, decimal Dividend, int Sells, int Divs)>();
        foreach (var tx in invTxs)
        {
            var assetType = holdingsById.TryGetValue(tx.HoldingId, out var holding)
                ? holding.AssetType
                : InvestmentAssetType.Stock;

            pnlMap.TryGetValue(assetType, out var acc);
            if (tx.TransactionType == InvestmentTransactionType.Sell)
            {
                var convertedRealized = ConvertAmount(tx.RealizedProfitLoss, tx.CurrencyCode, targetCurrency, rates);
                acc.Realized += convertedRealized;
                acc.Sells++;
            }
            else if (tx.TransactionType == InvestmentTransactionType.Dividend)
            {
                var convertedDiv = ConvertAmount(tx.TotalAmount, tx.CurrencyCode, targetCurrency, rates);
                acc.Dividend += convertedDiv;
                acc.Divs++;
            }
            pnlMap[assetType] = acc;
        }

        var realizedByAssetClass = pnlMap
            .Select(kvp => new AssetClassRealizedPnLRow(
                kvp.Key,
                InvestmentAssetTypes.ToLabel(kvp.Key),
                decimal.Round(kvp.Value.Realized, 2),
                decimal.Round(kvp.Value.Dividend, 2),
                kvp.Value.Sells,
                kvp.Value.Divs))
            .OrderByDescending(r => Math.Abs(r.RealizedProfitLossBase) + r.DividendIncomeBase)
            .ThenBy(r => r.AssetTypeLabel, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var totalRealized = decimal.Round(realizedByAssetClass.Sum(r => r.RealizedProfitLossBase), 2);
        var totalDividends = decimal.Round(realizedByAssetClass.Sum(r => r.DividendIncomeBase), 2);

        // 3. Paid Loan Interest within Selected Year
        decimal totalLoanInterest = 0m;
        var loans = new LoanAndDebtStore(database, workspaceId).LoadLoansWithSchedules(includeClosed: true);
        foreach (var loanItem in loans)
        {
            var rawInterest = loanItem.Summary.Rows
                .Where(r => r.IsPaid && r.DueDate.Year == year)
                .Sum(r => r.InterestComponent);
            if (rawInterest > 0m)
                totalLoanInterest += ConvertAmount(rawInterest, loanItem.Loan.CurrencyCode, targetCurrency, rates);
        }
        totalLoanInterest = decimal.Round(totalLoanInterest, 2);

        // 4. Tagged Expenses & Deductible/Tax-Relevant Tag Subset
        var tagsByTx = preloadedTagsByTx ?? new TransactionTagStore(database, workspaceId).LoadAllTagsByTransaction();
        var tagAccumulators = new Dictionary<string, (decimal Expense, int Count)>(StringComparer.OrdinalIgnoreCase);

        foreach (var tx in transactions.Where(t => t.Type == "Gider"))
        {
            if (!tagsByTx.TryGetValue(tx.Id, out var tags) || tags.Count == 0)
                continue;

            var convExpense = ConvertAmount(tx.Amount, "TRY", targetCurrency, rates);
            foreach (var tag in tags)
            {
                tagAccumulators.TryGetValue(tag, out var acc);
                tagAccumulators[tag] = (acc.Expense + convExpense, acc.Count + 1);
            }
        }

        var taggedExpenses = tagAccumulators
            .Select(kvp => new TaggedAnnualExpenseRow(kvp.Key, decimal.Round(kvp.Value.Expense, 2), kvp.Value.Count))
            .OrderByDescending(r => r.ExpenseAmount)
            .ThenBy(r => r.Tag, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var highlightedTaxTags = taggedExpenses
            .Where(r => highlightSet.Contains(r.Tag))
            .ToList();

        return new AnnualTaxSummaryReport(
            year,
            targetCurrency,
            totalIncome,
            totalExpense,
            totalNet,
            avgSavingsRate,
            totalRealized,
            totalDividends,
            totalLoanInterest,
            months,
            realizedByAssetClass,
            taggedExpenses,
            highlightedTaxTags);
    }

    private static IReadOnlyList<AnnualMonthlySummaryRow> BuildEmptyMonths(int year)
    {
        var list = new List<AnnualMonthlySummaryRow>(12);
        for (var month = 1; month <= 12; month++)
        {
            var name = Turkish.TextInfo.ToTitleCase(new DateTime(year, month, 1).ToString("MMMM", Turkish));
            list.Add(new AnnualMonthlySummaryRow(month, name, 0m, 0m, 0m, 0m));
        }
        return list;
    }

    private static decimal ConvertAmount(
        decimal amount,
        string fromCurrency,
        string targetCurrency,
        IReadOnlyList<ExchangeRateQuote> rates)
    {
        if (amount == 0m) return 0m;
        var normFrom = NormalizeCurrency(fromCurrency);
        if (string.Equals(normFrom, targetCurrency, StringComparison.OrdinalIgnoreCase))
            return amount;

        return CurrencyConversionService.TryConvert(amount, normFrom, targetCurrency, rates, out var converted, out _)
            ? converted
            : amount;
    }

    private static string NormalizeCurrency(string? code)
    {
        var s = (code ?? string.Empty).Trim().ToUpperInvariant();
        return s.Length == 3 && s.All(char.IsAsciiLetter) ? s : "TRY";
    }
}
