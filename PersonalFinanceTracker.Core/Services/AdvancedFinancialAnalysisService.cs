using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal sealed record AdvancedCategoryComparison(string Category, decimal CurrentExpense, decimal PreviousExpense, decimal Change, int CurrentCount);
internal sealed record AdvancedFinancialAnalysis(
    DateTime PreviousStart, DateTime PreviousEnd, decimal PreviousIncome, decimal PreviousExpense, decimal PreviousNet,
    IReadOnlyDictionary<string, decimal> CashAndBankAssets, IReadOnlyDictionary<string, decimal> CreditCardDebt,
    IReadOnlyDictionary<string, decimal> NetPosition,
    decimal PlannedMonthlyIncome, decimal PlannedMonthlyExpense,
    decimal PlannedForPeriod, decimal ActualForPeriod, decimal UpcomingObligations,
    IReadOnlyList<AdvancedCategoryComparison> Categories,
    IReadOnlyDictionary<string, decimal> InvestmentAssets,
    IReadOnlyDictionary<string, decimal> TotalNetWorth,
    ConsolidatedNetWorthSummary? ConsolidatedNetWorth = null);

/// <summary>Creates comparison insights from real transactions, account balances, plans, pending occurrences, and investments.</summary>
internal sealed class AdvancedFinancialAnalysisService
{
    internal AdvancedFinancialAnalysis Create(DateTime start, DateTime end,
        IReadOnlyList<FinanceTransaction> transactions, IReadOnlyList<FinancialAccount> accounts,
        IReadOnlyList<RecurringPlan> plans, IReadOnlyList<RecurringOccurrence> occurrences,
        IReadOnlyList<InvestmentHolding>? investments = null,
        IReadOnlyList<ExchangeRateQuote>? exchangeRates = null,
        IReadOnlyDictionary<int, IReadOnlyList<TransactionSplitItem>>? splitsByTransaction = null)
    {
        if (end.Date < start.Date) throw new ArgumentException("Rapor bitiş tarihi başlangıçtan önce olamaz.");
        start = start.Date; end = end.Date;
        var days = (end - start).Days + 1;
        var previousEnd = start.AddDays(-1);
        var previousStart = previousEnd.AddDays(-days + 1);
        var current = transactions.Where(x => x.Date.Date >= start && x.Date.Date <= end).ToList();
        var previous = transactions.Where(x => x.Date.Date >= previousStart && x.Date.Date <= previousEnd).ToList();
        decimal Sum(IEnumerable<FinanceTransaction> rows, string type) => rows.Where(x => x.Type == type).Sum(x => x.Amount);
        var currencies = accounts.GroupBy(x => x.CurrencyCode, StringComparer.OrdinalIgnoreCase).ToList();
        var assets = currencies.ToDictionary(group => group.Key, group => group.Where(x => x.Type != FinancialAccountType.CreditCard).Sum(x => x.Balance), StringComparer.OrdinalIgnoreCase);
        var debt = currencies.ToDictionary(group => group.Key, group => group.Where(x => x.Type == FinancialAccountType.CreditCard).Sum(x => x.Debt), StringComparer.OrdinalIgnoreCase);
        var net = assets.Keys.Union(debt.Keys, StringComparer.OrdinalIgnoreCase).ToDictionary(currency => currency,
            currency => assets.GetValueOrDefault(currency) - debt.GetValueOrDefault(currency), StringComparer.OrdinalIgnoreCase);
        var investmentAssets = (investments ?? [])
            .GroupBy(x => x.CurrencyCode.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.MarketValue), StringComparer.OrdinalIgnoreCase);
        var totalNetWorth = net.Keys.Union(investmentAssets.Keys, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(currency => currency,
                currency => net.GetValueOrDefault(currency) + investmentAssets.GetValueOrDefault(currency),
                StringComparer.OrdinalIgnoreCase);
        var consolidatedNetWorth = totalNetWorth.Count > 0
            ? CurrencyConversionService.Consolidate(totalNetWorth, exchangeRates ?? [], "TRY")
            : null;
        var activePlans = plans.Where(x => x.IsActive && !x.IsCancelled).ToList();
        decimal Monthly(RecurringPlan plan) => plan.Frequency switch
        {
            RecurrenceFrequency.Daily => plan.Amount * 365m / 12m,
            RecurrenceFrequency.Weekly => plan.Amount * 52m / 12m,
            RecurrenceFrequency.Monthly => plan.Amount,
            RecurrenceFrequency.Yearly => plan.Amount / 12m,
            _ => 0m
        };
        var currentSlices = TransactionSplitStore.ExpandForCategoryAnalytics(current.Where(x => x.Type == "Gider"), splitsByTransaction).ToList();
        var previousSlices = TransactionSplitStore.ExpandForCategoryAnalytics(previous.Where(x => x.Type == "Gider"), splitsByTransaction).ToList();
        var categoryNames = currentSlices.Select(x => x.Category).Concat(previousSlices.Select(x => x.Category))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var categories = categoryNames.Select(name =>
            {
                var currentRows = currentSlices.Where(x => string.Equals(x.Category, name, StringComparison.OrdinalIgnoreCase)).ToList();
                var previousTotal = previousSlices.Where(x => string.Equals(x.Category, name, StringComparison.OrdinalIgnoreCase)).Sum(x => x.Amount);
                var currentTotal = currentRows.Sum(x => x.Amount);
                return new AdvancedCategoryComparison(name, currentTotal, previousTotal, currentTotal - previousTotal, currentRows.Count);
            })
            .OrderByDescending(x => x.CurrentExpense).ThenByDescending(x => x.PreviousExpense).Take(10).ToList();
        return new AdvancedFinancialAnalysis(previousStart, previousEnd, Sum(previous, "Gelir"), Sum(previous, "Gider"), Sum(previous, "Gelir") - Sum(previous, "Gider"),
            assets, debt, net,
            activePlans.Where(x => x.Type == "Gelir").Sum(Monthly), activePlans.Where(x => x.Type == "Gider").Sum(Monthly),
            activePlans.Where(x => x.Type == "Gider").Sum(plan => RecurrenceSchedule.Between(plan, start, end).Count * plan.Amount),
            Sum(current, "Gider"), occurrences.Where(x => x.Status == RecurrenceOccurrenceStatus.Pending
                && x.EffectiveDate.Date >= DateTime.Today && x.EffectiveDate.Date <= DateTime.Today.AddDays(7)).Sum(x => x.Amount), categories,
            investmentAssets, totalNetWorth, consolidatedNetWorth);
    }
}
