using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal enum FinancialInsightSeverity
{
    Positive,
    Info,
    Warning,
    Critical
}

internal sealed record FinancialInsight(
    string Title,
    string Detail,
    FinancialInsightSeverity Severity);

internal sealed record CashflowProjectionMonth(
    DateTime Month,
    decimal ProjectedIncome,
    decimal ProjectedExpense,
    decimal ProjectedNet,
    decimal CumulativeBalance);

internal sealed record FinancialForecastReport(
    IReadOnlyList<CashflowProjectionMonth> Months,
    IReadOnlyList<FinancialInsight> Insights,
    decimal AverageMonthlyExpense,
    decimal EmergencyRunwayMonths,
    decimal? SavingsRatePercent);

internal sealed class FinancialProjectionService
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    internal FinancialForecastReport Build(
        DateTime referenceDate,
        IReadOnlyList<FinanceTransaction> recentTransactions,
        IReadOnlyList<FinancialAccount> accounts,
        IReadOnlyList<RecurringPlan> plans,
        IReadOnlyList<MonthlyBudget> currentMonthBudgets,
        IReadOnlyList<InvestmentHolding> investments,
        IReadOnlyList<ExchangeRateQuote> rates,
        int projectionMonths = 6)
    {
        ArgumentNullException.ThrowIfNull(recentTransactions);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(currentMonthBudgets);
        ArgumentNullException.ThrowIfNull(investments);
        ArgumentNullException.ThrowIfNull(rates);
        if (projectionMonths <= 0) throw new ArgumentOutOfRangeException(nameof(projectionMonths));

        var today = referenceDate.Date;
        var liquidByCurrency = accounts
            .Where(a => !a.IsArchived && a.Type != FinancialAccountType.CreditCard)
            .GroupBy(a => a.CurrencyCode.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Balance), StringComparer.OrdinalIgnoreCase);

        var liquidCashTry = liquidByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(liquidByCurrency, rates, "TRY").ConsolidatedAmount
            : 0m;

        var activeMonthStart = new DateTime(today.Year, today.Month, 1);
        var windowStart = activeMonthStart.AddMonths(-2);
        var windowTransactions = recentTransactions
            .Where(t => t.Date.Date >= windowStart && t.Date.Date <= today)
            .ToList();

        var distinctMonths = Math.Max(1, windowTransactions
            .Select(t => new DateTime(t.Date.Year, t.Date.Month, 1))
            .Distinct()
            .Count());

        var avgMonthlyIncome = windowTransactions.Where(t => t.Type == "Gelir").Sum(t => t.Amount) / distinctMonths;
        var avgMonthlyExpense = windowTransactions.Where(t => t.Type == "Gider").Sum(t => t.Amount) / distinctMonths;

        var activePlans = plans.Where(p => p.IsActive && !p.IsCancelled).ToList();
        var months = new List<CashflowProjectionMonth>(projectionMonths);
        var runningBalance = liquidCashTry;

        for (var i = 1; i <= projectionMonths; i++)
        {
            var monthStart = activeMonthStart.AddMonths(i);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);

            var plannedIncome = activePlans
                .Where(p => p.Type == "Gelir")
                .Sum(p => RecurrenceSchedule.Between(p, monthStart, monthEnd).Count * p.Amount);
            var plannedExpense = activePlans
                .Where(p => p.Type == "Gider")
                .Sum(p => RecurrenceSchedule.Between(p, monthStart, monthEnd).Count * p.Amount);

            var projectedIncome = plannedIncome > 0m ? plannedIncome : avgMonthlyIncome;
            var projectedExpense = Math.Max(plannedExpense, avgMonthlyExpense);
            var projectedNet = projectedIncome - projectedExpense;
            runningBalance += projectedNet;

            months.Add(new CashflowProjectionMonth(monthStart, projectedIncome, projectedExpense, projectedNet, runningBalance));
        }

        // Insights
        var insights = new List<FinancialInsight>();

        // 1. Current month savings rate
        var currentMonthRows = recentTransactions
            .Where(t => t.Date.Year == today.Year && t.Date.Month == today.Month)
            .ToList();
        var monthIncome = currentMonthRows.Where(t => t.Type == "Gelir").Sum(t => t.Amount);
        var monthExpense = currentMonthRows.Where(t => t.Type == "Gider").Sum(t => t.Amount);
        decimal? savingsRate = null;

        if (monthIncome > 0m)
        {
            savingsRate = ((monthIncome - monthExpense) / monthIncome) * 100m;
            if (savingsRate >= 20m)
            {
                insights.Add(new FinancialInsight(
                    $"Güçlü Tasarruf Oranı (%{savingsRate.Value:0.#})",
                    $"Bu ay gelirinizin %{savingsRate.Value:0.#} kadarı ({Money(monthIncome - monthExpense)}) birikime kalıyor.",
                    FinancialInsightSeverity.Positive));
            }
            else if (savingsRate >= 0m)
            {
                insights.Add(new FinancialInsight(
                    $"Dengeli Nakit Akışı (%{savingsRate.Value:0.#})",
                    $"Bu ay gelirinizin %{savingsRate.Value:0.#} kısmı tasarrufta; %20 hedefi için harcamaları izleyebilirsiniz.",
                    FinancialInsightSeverity.Info));
            }
            else
            {
                insights.Add(new FinancialInsight(
                    "Bu Ay Giderler Geliri Aştı",
                    $"Giderleriniz gelirinizin {Money(monthExpense - monthIncome)} üzerinde (%{savingsRate.Value:0.#}).",
                    FinancialInsightSeverity.Critical));
            }
        }
        else if (monthExpense > 0m)
        {
            insights.Add(new FinancialInsight(
                "Bu Ay Henüz Gelir Kaydı Yok",
                $"Bu ay {Money(monthExpense)} gider kaydedildi; henüz gelir girişi görünmüyor.",
                FinancialInsightSeverity.Warning));
        }

        // 2. Emergency runway
        var runway = avgMonthlyExpense > 0m ? liquidCashTry / avgMonthlyExpense : 0m;
        if (avgMonthlyExpense > 0m)
        {
            if (runway >= 6m)
            {
                insights.Add(new FinancialInsight(
                    $"Sağlam Acil Durum Fonu ({runway:0.#} ay)",
                    $"Likit nakit/banka varlığınız ({Money(liquidCashTry)}), aylık ortalama giderinizi ({Money(avgMonthlyExpense)}) {runway:0.#} ay karşılayabilir.",
                    FinancialInsightSeverity.Positive));
            }
            else if (runway >= 3m)
            {
                insights.Add(new FinancialInsight(
                    $"Acil Durum Tamponu ({runway:0.#} ay)",
                    $"Mevcut likit nakit ({Money(liquidCashTry)}) yaklaşık {runway:0.#} aylık gideri karşılıyor; hedef 6+ ay.",
                    FinancialInsightSeverity.Info));
            }
            else
            {
                insights.Add(new FinancialInsight(
                    $"Düşük Likit Tampon ({runway:0.#} ay)",
                    $"Likit nakdiniz ({Money(liquidCashTry)}) ortalama aylık giderinizin ({Money(avgMonthlyExpense)}) 3 ay altında.",
                    FinancialInsightSeverity.Warning));
            }
        }

        // 3. Budget burn pace
        var daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
        var elapsedFraction = (decimal)today.Day / daysInMonth;
        foreach (var budget in currentMonthBudgets.Where(b => b.LimitAmount > 0m))
        {
            var ratio = budget.SpentAmount / budget.LimitAmount;
            if (ratio > 1m)
            {
                insights.Add(new FinancialInsight(
                    $"Bütçe Aşımı: {budget.Category}",
                    $"{budget.Category} bütçesi %{ratio * 100m:0} seviyesinde ({Money(budget.SpentAmount)} / {Money(budget.LimitAmount)}).",
                    FinancialInsightSeverity.Critical));
            }
            else if (ratio > elapsedFraction + 0.15m && ratio >= 0.65m)
            {
                insights.Add(new FinancialInsight(
                    $"Hızlı Bütçe Tüketimi: {budget.Category}",
                    $"Ayın %{elapsedFraction * 100m:0}’i geçti ancak {budget.Category} bütçesinin %{ratio * 100m:0}’i harcandı.",
                    FinancialInsightSeverity.Warning));
            }
        }

        // 4. Credit card utilization
        var cards = accounts.Where(a => !a.IsArchived && a.Type == FinancialAccountType.CreditCard && a.CreditLimit > 0m).ToList();
        if (cards.Count > 0)
        {
            var totalLimit = cards.Sum(c => c.CreditLimit);
            var totalDebt = cards.Sum(c => c.Debt);
            var utilization = totalLimit > 0m ? totalDebt / totalLimit : 0m;
            if (utilization > 0.80m)
            {
                insights.Add(new FinancialInsight(
                    $"Yüksek Kart Limit Kullanımı (%{utilization * 100m:0})",
                    $"Kredi kartı borcunuz toplam limitin %80’ini aşıyor ({Money(totalDebt)} / {Money(totalLimit)}).",
                    FinancialInsightSeverity.Critical));
            }
            else if (utilization > 0.50m)
            {
                insights.Add(new FinancialInsight(
                    $"Orta-Yüksek Kart Kullanımı (%{utilization * 100m:0})",
                    $"Toplam kart limitinizin %{utilization * 100m:0} kadarı kullanımda; %30 altı ideal görülür.",
                    FinancialInsightSeverity.Warning));
            }
        }

        // 5. Portfolio concentration
        var openHoldings = investments.Where(h => h.Quantity > 0m && h.MarketValue > 0m).ToList();
        if (openHoldings.Count >= 2)
        {
            foreach (var group in openHoldings.GroupBy(h => h.CurrencyCode, StringComparer.OrdinalIgnoreCase))
            {
                var groupTotal = group.Sum(h => h.MarketValue);
                if (groupTotal <= 0m) continue;
                var top = group.OrderByDescending(h => h.MarketValue).First();
                var share = top.MarketValue / groupTotal;
                if (share > 0.55m)
                {
                    insights.Add(new FinancialInsight(
                        $"Portföy Yoğunlaşma Riski ({top.Symbol})",
                        $"{group.Key} portföyünüzün %{share * 100m:0}’i tek bir varlıkta ({top.Symbol}) toplanmış durumda.",
                        FinancialInsightSeverity.Warning));
                    break;
                }
            }
        }

        return new FinancialForecastReport(months, insights, avgMonthlyExpense, runway, savingsRate);
    }

    private static string Money(decimal amount) => amount.ToString("C2", Tr);
}
