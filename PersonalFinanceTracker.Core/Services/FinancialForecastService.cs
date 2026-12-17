namespace PersonalFinanceTracker.Core;

internal sealed record ForecastParameters(
    int HorizonMonths = 6,
    decimal ExpectedAnnualReturnPercent = 18m,
    decimal AnnualInflationPercent = 25m,
    decimal ExtraMonthlySavings = 0m,
    decimal OneTimeCashflowDelta = 0m,
    int OneTimeDeltaMonthIndex = 1,
    decimal? TargetNetWorth = null);

internal sealed record ForecastMonthPoint(
    int MonthIndex,
    DateTime Month,
    decimal ProjectedIncome,
    decimal ProjectedBaseExpense,
    decimal ScheduledInstallments,
    decimal TotalProjectedExpense,
    decimal ProjectedNetCashflow,
    decimal NominalNetWorth,
    decimal RealNetWorth,
    decimal NominalInvestments,
    decimal NominalLiquidCash);

internal sealed record WhatIfSimulationResult(
    ForecastParameters Parameters,
    IReadOnlyList<ForecastMonthPoint> Points,
    string BaseCurrency,
    decimal StartingNetWorth,
    decimal EndingNominalNetWorth,
    decimal EndingRealNetWorth,
    decimal TotalInstallmentsInHorizon,
    int? MonthsToTargetNetWorth,
    DateTime? EstimatedTargetDate);

internal sealed class FinancialForecastService
{
    internal WhatIfSimulationResult Simulate(
        DateTime referenceDate,
        IReadOnlyList<FinanceTransaction> recentTransactions,
        IReadOnlyList<FinancialAccount> accounts,
        IReadOnlyList<RecurringPlan> plans,
        IReadOnlyList<InvestmentHolding> investments,
        IReadOnlyList<ExchangeRateQuote> rates,
        IReadOnlyList<InstallmentScheduleItem> unpaidInstallments,
        ForecastParameters? parameters = null,
        string? baseCurrency = null)
    {
        ArgumentNullException.ThrowIfNull(recentTransactions);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(investments);
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(unpaidInstallments);

        var p = parameters ?? new ForecastParameters();
        var horizon = Math.Clamp(p.HorizonMonths, 1, 120);
        var targetCurrency = NormalizeCurrency(baseCurrency);
        var today = referenceDate.Date;

        var liquidByCurrency = accounts
            .Where(a => !a.IsArchived && a.Type != FinancialAccountType.CreditCard)
            .GroupBy(a => NormalizeCurrency(a.CurrencyCode), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Balance), StringComparer.OrdinalIgnoreCase);
        var debtByCurrency = accounts
            .Where(a => !a.IsArchived && a.Type == FinancialAccountType.CreditCard && a.Debt > 0m)
            .GroupBy(a => NormalizeCurrency(a.CurrencyCode), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Debt), StringComparer.OrdinalIgnoreCase);
        var invByCurrency = investments
            .Where(h => h.Quantity > 0m)
            .GroupBy(h => NormalizeCurrency(h.CurrencyCode), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(h => h.MarketValue), StringComparer.OrdinalIgnoreCase);

        var runningCash = liquidByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(liquidByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var runningInvestments = invByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(invByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var startingDebt = debtByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(debtByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var startingNetWorth = runningCash + runningInvestments - startingDebt;

        var activeMonthStart = new DateTime(today.Year, today.Month, 1);
        var windowStart = activeMonthStart.AddMonths(-2);
        var windowTx = recentTransactions
            .Where(t => t.Date.Date >= windowStart && t.Date.Date <= today)
            .ToList();
        var distinctMonths = Math.Max(1, windowTx
            .Select(t => new DateTime(t.Date.Year, t.Date.Month, 1))
            .Distinct()
            .Count());

        var avgIncomeRaw = windowTx.Where(t => t.Type == "Gelir").Sum(t => t.Amount) / distinctMonths;
        var avgExpenseRaw = windowTx.Where(t => t.Type == "Gider").Sum(t => t.Amount) / distinctMonths;
        var avgIncome = ConvertTry(avgIncomeRaw, targetCurrency, rates);
        var avgExpense = ConvertTry(avgExpenseRaw, targetCurrency, rates);

        var activePlans = plans.Where(pl => pl.IsActive && !pl.IsCancelled).ToList();
        var activeInstallments = unpaidInstallments
            .Where(i => i.Status is InstallmentStatus.Scheduled or InstallmentStatus.Billed)
            .ToList();

        var monthlyReturnRate = ComputeMonthlyRate(p.ExpectedAnnualReturnPercent);
        var monthlyInflationRate = ComputeMonthlyRate(p.AnnualInflationPercent);

        var points = new List<ForecastMonthPoint>(horizon);
        decimal totalInstallmentsInHorizon = 0m;
        int? monthsToTarget = p.TargetNetWorth.HasValue && startingNetWorth >= p.TargetNetWorth.Value ? 0 : null;
        DateTime? estimatedTargetDate = monthsToTarget == 0 ? today : null;

        for (var m = 1; m <= horizon; m++)
        {
            var monthStart = activeMonthStart.AddMonths(m);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);

            var plannedIncomeRaw = activePlans
                .Where(pl => pl.Type == "Gelir")
                .Sum(pl => RecurrenceSchedule.Between(pl, monthStart, monthEnd).Count * pl.Amount);
            var plannedExpenseRaw = activePlans
                .Where(pl => pl.Type == "Gider")
                .Sum(pl => RecurrenceSchedule.Between(pl, monthStart, monthEnd).Count * pl.Amount);

            var projectedIncome = plannedIncomeRaw > 0m ? ConvertTry(plannedIncomeRaw, targetCurrency, rates) : avgIncome;
            var baseExpense = Math.Max(ConvertTry(plannedExpenseRaw, targetCurrency, rates), avgExpense);

            var monthInstallments = activeInstallments
                .Where(i => i.DueDate.Date >= monthStart && i.DueDate.Date <= monthEnd)
                .Sum(i => CurrencyConversionService.TryConvert(i.Amount, i.CurrencyCode, targetCurrency, rates, out var c, out _) ? c : i.Amount);

            totalInstallmentsInHorizon += monthInstallments;
            var totalExpense = baseExpense + monthInstallments;
            var oneTimeDelta = m == p.OneTimeDeltaMonthIndex ? p.OneTimeCashflowDelta : 0m;
            var projectedNetCashflow = projectedIncome - totalExpense + p.ExtraMonthlySavings + oneTimeDelta;

            runningInvestments = Math.Max(0m, runningInvestments * (1m + monthlyReturnRate) + Math.Max(0m, p.ExtraMonthlySavings));
            runningCash += projectedIncome - totalExpense + oneTimeDelta + Math.Min(0m, p.ExtraMonthlySavings);

            var nominalNetWorth = runningCash + runningInvestments - startingDebt;
            var inflationFactor = (decimal)Math.Pow(1.0 + (double)monthlyInflationRate, m);
            var realNetWorth = inflationFactor > 0m ? nominalNetWorth / inflationFactor : nominalNetWorth;

            if (p.TargetNetWorth.HasValue && monthsToTarget is null && nominalNetWorth >= p.TargetNetWorth.Value)
            {
                monthsToTarget = m;
                estimatedTargetDate = monthStart;
            }

            points.Add(new ForecastMonthPoint(
                m,
                monthStart,
                decimal.Round(projectedIncome, 2),
                decimal.Round(baseExpense, 2),
                decimal.Round(monthInstallments, 2),
                decimal.Round(totalExpense, 2),
                decimal.Round(projectedNetCashflow, 2),
                decimal.Round(nominalNetWorth, 2),
                decimal.Round(realNetWorth, 2),
                decimal.Round(runningInvestments, 2),
                decimal.Round(runningCash, 2)));
        }

        var endingNominal = points.Count > 0 ? points[^1].NominalNetWorth : startingNetWorth;
        var endingReal = points.Count > 0 ? points[^1].RealNetWorth : startingNetWorth;

        return new WhatIfSimulationResult(
            p with { HorizonMonths = horizon },
            points,
            targetCurrency,
            decimal.Round(startingNetWorth, 2),
            endingNominal,
            endingReal,
            decimal.Round(totalInstallmentsInHorizon, 2),
            monthsToTarget,
            estimatedTargetDate);
    }

    private static decimal ComputeMonthlyRate(decimal annualPercent)
    {
        var annualFraction = Math.Max(-0.99, (double)(annualPercent / 100m));
        return (decimal)(Math.Pow(1.0 + annualFraction, 1.0 / 12.0) - 1.0);
    }

    private static decimal ConvertTry(decimal amountTry, string targetCurrency, IReadOnlyList<ExchangeRateQuote> rates) =>
        CurrencyConversionService.TryConvert(amountTry, "TRY", targetCurrency, rates, out var converted, out _)
            ? converted
            : amountTry;

    private static string NormalizeCurrency(string? code)
    {
        var s = (code ?? string.Empty).Trim().ToUpperInvariant();
        return s.Length == 3 && s.All(char.IsAsciiLetter) ? s : "TRY";
    }
}
