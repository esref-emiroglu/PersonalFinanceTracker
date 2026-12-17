using System.Globalization;
using System.Text.RegularExpressions;

namespace PersonalFinanceTracker.Core;

internal sealed record SpendingAnomaly(
    string Category,
    decimal CurrentMonthAmount,
    decimal HistoricalMean,
    decimal HistoricalStdDev,
    decimal ExcessPercent,
    string Reason,
    bool IsSingleLargeExpense,
    string? TransactionDescription = null);

internal sealed record DiscoveredSubscription(
    string NormalizedKey,
    string Description,
    string Category,
    decimal AverageAmount,
    int OccurrenceCount,
    int AverageIntervalDays,
    DateTime LastDate,
    DateTime NextEstimatedDate,
    int? PreferredAccountId = null);

internal sealed record SmartInsightCard(
    string Title,
    string Detail,
    FinancialInsightSeverity Severity,
    string CategoryTag);

internal sealed record SmartInsightsReport(
    IReadOnlyList<SpendingAnomaly> Anomalies,
    IReadOnlyList<DiscoveredSubscription> DiscoveredSubscriptions,
    IReadOnlyList<SmartInsightCard> Cards,
    string? FastestGrowingExpenseCategory,
    string? TopInvestmentAssetClass,
    decimal FreeCashflowTrendDelta);

/// <summary>
/// Local deterministic analytics engine detecting spending anomalies, recurring hidden subscriptions,
/// and data-backed cashflow/investment insights without external network calls.
/// </summary>
internal sealed partial class SmartInsightsEngine
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly LocalizationService? _localization;

    internal SmartInsightsEngine() : this(null) { }

    internal SmartInsightsEngine(LocalizationService? localization)
    {
        _localization = localization;
    }

    private bool IsEnglish => _localization?.IsEnglish == true;

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"(?:#\d{1,6}|[-/]\d{2,6}|\d{4,})$")]
    private static partial Regex TrailingRefRegex();

    internal SmartInsightsReport Analyze(
        DateTime referenceDate,
        IReadOnlyList<FinanceTransaction> allTransactions,
        IReadOnlyList<RecurringPlan> existingPlans,
        IReadOnlyList<InvestmentHolding> investments,
        IReadOnlyList<ExchangeRateQuote> rates,
        string? baseCurrency = null)
    {
        ArgumentNullException.ThrowIfNull(allTransactions);
        ArgumentNullException.ThrowIfNull(existingPlans);
        ArgumentNullException.ThrowIfNull(investments);
        ArgumentNullException.ThrowIfNull(rates);

        var today = referenceDate.Date;
        var targetCurrency = NormalizeCurrency(baseCurrency);
        var currentMonthStart = new DateTime(today.Year, today.Month, 1);
        var currentMonthEnd = currentMonthStart.AddMonths(1).AddDays(-1);
        var lookbackStart = currentMonthStart.AddMonths(-6);

        var anomalies = DetectSpendingAnomalies(today, currentMonthStart, currentMonthEnd, lookbackStart, allTransactions, IsEnglish);
        var subscriptions = DiscoverHiddenSubscriptions(today, allTransactions, existingPlans);

        var (fastestGrowingCat, fastestGrowthPct) = FindFastestGrowingCategory(currentMonthStart, currentMonthEnd, lookbackStart, allTransactions);
        var (topAssetClass, topAssetReturnPct) = FindTopInvestmentAssetClass(investments, rates, targetCurrency);
        var cashflowDelta = ComputeFreeCashflowTrendDelta(currentMonthStart, currentMonthEnd, allTransactions);

        var cards = BuildCards(
            anomalies,
            subscriptions,
            fastestGrowingCat,
            fastestGrowthPct,
            topAssetClass,
            topAssetReturnPct,
            cashflowDelta,
            targetCurrency,
            IsEnglish);

        return new SmartInsightsReport(
            anomalies,
            subscriptions,
            cards,
            fastestGrowingCat,
            topAssetClass,
            Math.Round(cashflowDelta, 2));
    }

    internal int ConvertSubscriptionToRecurringPlan(
        FinanceDatabase database,
        int workspaceId,
        DiscoveredSubscription subscription,
        int? accountId = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(subscription);

        var resolvedAccountId = accountId ?? subscription.PreferredAccountId;
        if ((resolvedAccountId is null or <= 0) && database.SupportsAccountsSchema())
        {
            var accounts = new FinancialAccountStore(database, workspaceId).Load(includeArchived: false);
            resolvedAccountId = accounts
                .OrderBy(a => a.Type == FinancialAccountType.CreditCard ? 2 : a.Type == FinancialAccountType.Bank ? 0 : 1)
                .Select(a => (int?)a.Id)
                .FirstOrDefault();
        }

        if (resolvedAccountId is null or <= 0)
            throw new InvalidOperationException("Düzenli plan oluşturmak için önce en az bir aktif hesap ekleyin.");

        var start = subscription.NextEstimatedDate.Date;
        var store = new RecurringPlanStore(database, workspaceId);
        return store.Create(new RecurringPlanInput(
            subscription.Description,
            "Gider",
            Math.Round(subscription.AverageAmount, 2, MidpointRounding.AwayFromZero),
            subscription.Category,
            resolvedAccountId,
            start,
            RecurrenceFrequency.Monthly,
            null,
            $"Akıllı abonelik keşfi ile oluşturuldu ({subscription.OccurrenceCount} tekrar, ~{subscription.AverageIntervalDays} gün aralık)."));
    }

    private static List<SpendingAnomaly> DetectSpendingAnomalies(
        DateTime today,
        DateTime currentMonthStart,
        DateTime currentMonthEnd,
        DateTime lookbackStart,
        IReadOnlyList<FinanceTransaction> allTransactions,
        bool isEnglish = false)
    {
        var result = new List<SpendingAnomaly>();
        var currentEffectiveEnd = today < currentMonthEnd ? today : currentMonthEnd;

        var expenses = allTransactions
            .Where(t => string.Equals(t.Type, "Gider", StringComparison.OrdinalIgnoreCase) && t.Amount > 0m)
            .ToList();

        var currentExpenses = expenses
            .Where(t => t.Date.Date >= currentMonthStart && t.Date.Date <= currentEffectiveEnd)
            .ToList();
        var historicalExpenses = expenses
            .Where(t => t.Date.Date >= lookbackStart && t.Date.Date < currentMonthStart)
            .ToList();

        if (currentExpenses.Count == 0 || historicalExpenses.Count == 0)
            return result;

        // 1. Category-level 3-6 month baseline comparison
        var historicalMonthsByCategory = historicalExpenses
            .GroupBy(t => t.Category, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => new DateTime(x.Date.Year, x.Date.Month, 1))
                      .Select(mg => mg.Sum(x => x.Amount))
                      .ToList(),
                StringComparer.OrdinalIgnoreCase);

        foreach (var currentCatGroup in currentExpenses.GroupBy(t => t.Category, StringComparer.OrdinalIgnoreCase))
        {
            if (!historicalMonthsByCategory.TryGetValue(currentCatGroup.Key, out var priorMonthTotals) || priorMonthTotals.Count < 2)
                continue;

            var currentAmount = currentCatGroup.Sum(x => x.Amount);
            var mean = priorMonthTotals.Average();
            if (mean <= 0m) continue;

            var variance = priorMonthTotals.Average(v => (double)((v - mean) * (v - mean)));
            var stdDev = (decimal)Math.Sqrt(variance);
            var excessAmount = currentAmount - mean;
            var excessPercent = (excessAmount / mean) * 100m;

            var exceedsThreshold = excessPercent > 30m
                && excessAmount >= 250m
                && (stdDev == 0m || currentAmount >= mean + 1.25m * stdDev || excessPercent >= 35m);

            if (exceedsThreshold)
            {
                result.Add(new SpendingAnomaly(
                    currentCatGroup.Key,
                    Math.Round(currentAmount, 2),
                    Math.Round(mean, 2),
                    Math.Round(stdDev, 2),
                    Math.Round(excessPercent, 1),
                    isEnglish
                        ? $"{currentCatGroup.Key} spending this month is {excessPercent:0.#}% above its {priorMonthTotals.Count}-month average ({FormatTry(mean)}), totaling {FormatTry(currentAmount)}."
                        : $"Bu ay {currentCatGroup.Key} harcaması {priorMonthTotals.Count} aylık ortalamanın ({FormatTry(mean)}) %{excessPercent:0.#} üzerinde ({FormatTry(currentAmount)}).",
                    IsSingleLargeExpense: false));
            }
        }

        // 2. Single large outlier transaction detection
        if (historicalExpenses.Count >= 3)
        {
            var avgTx = historicalExpenses.Average(t => t.Amount);
            if (avgTx > 0m)
            {
                foreach (var tx in currentExpenses
                    .Where(t => t.Amount >= 1_000m && t.Amount >= avgTx * 2.5m)
                    .OrderByDescending(t => t.Amount)
                    .Take(2))
                {
                    var pct = ((tx.Amount - avgTx) / avgTx) * 100m;
                    result.Add(new SpendingAnomaly(
                        tx.Category,
                        Math.Round(tx.Amount, 2),
                        Math.Round(avgTx, 2),
                        0m,
                        Math.Round(pct, 1),
                        isEnglish
                            ? $"Single high expense: '{tx.Description}' ({FormatTry(tx.Amount)}) is {tx.Amount / avgTx:0.#}x the historical transaction average ({FormatTry(avgTx)})."
                            : $"Tekil yüksek harcama: '{tx.Description}' ({FormatTry(tx.Amount)}), geçmiş işlem ortalamasının ({FormatTry(avgTx)}) {tx.Amount / avgTx:0.#} katı.",
                        IsSingleLargeExpense: true,
                        TransactionDescription: tx.Description));
                }
            }
        }

        return result
            .OrderByDescending(a => a.ExcessPercent)
            .ThenByDescending(a => a.CurrentMonthAmount - a.HistoricalMean)
            .ToList();
    }

    private static List<DiscoveredSubscription> DiscoverHiddenSubscriptions(
        DateTime today,
        IReadOnlyList<FinanceTransaction> allTransactions,
        IReadOnlyList<RecurringPlan> existingPlans)
    {
        var activePlans = existingPlans.Where(p => !p.IsCancelled).ToList();
        var discovered = new List<DiscoveredSubscription>();

        var expenseGroups = allTransactions
            .Where(t => string.Equals(t.Type, "Gider", StringComparison.OrdinalIgnoreCase)
                && t.Amount > 0m
                && !string.IsNullOrWhiteSpace(t.Description))
            .GroupBy(t => NormalizeDescription(t.Description), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length >= 3);

        foreach (var group in expenseGroups)
        {
            var ordered = group.OrderBy(t => t.Date.Date).ToList();
            if (ordered.Count < 2)
                continue;

            // Keep cluster close to median amount (±12%)
            var sortedAmounts = ordered.Select(x => x.Amount).OrderBy(x => x).ToList();
            var median = sortedAmounts[sortedAmounts.Count / 2];
            if (median <= 0m) continue;

            var matchedAmountRows = ordered
                .Where(x => Math.Abs(x.Amount - median) <= median * 0.12m)
                .OrderBy(x => x.Date.Date)
                .ToList();
            if (matchedAmountRows.Count < 2)
                continue;

            // Collapse same-day duplicates, require consecutive spacing in 24..36d range and mean 26..34d
            var byDate = matchedAmountRows
                .GroupBy(x => x.Date.Date)
                .Select(g => g.First())
                .OrderBy(x => x.Date.Date)
                .ToList();
            if (byDate.Count < 2)
                continue;

            var intervals = new List<int>();
            var validCadence = true;
            for (var i = 1; i < byDate.Count; i++)
            {
                var diff = (byDate[i].Date.Date - byDate[i - 1].Date.Date).Days;
                if (diff < 24 || diff > 36)
                {
                    validCadence = false;
                    break;
                }
                intervals.Add(diff);
            }

            if (!validCadence || intervals.Count == 0)
                continue;

            var avgInterval = (int)Math.Round(intervals.Average(), MidpointRounding.AwayFromZero);
            if (avgInterval < 26 || avgInterval > 34)
                continue;

            var last = byDate[^1];
            if ((today - last.Date.Date).TotalDays > 65)
                continue;

            var avgAmount = Math.Round(byDate.Average(x => x.Amount), 2);
            if (IsCoveredByExistingPlan(group.Key, last.Category, avgAmount, activePlans))
                continue;

            discovered.Add(new DiscoveredSubscription(
                group.Key,
                last.Description.Trim(),
                last.Category,
                avgAmount,
                byDate.Count,
                avgInterval,
                last.Date.Date,
                last.Date.Date.AddDays(avgInterval),
                byDate.LastOrDefault(x => x.AccountId.HasValue)?.AccountId));
        }

        return discovered
            .OrderByDescending(s => s.OccurrenceCount)
            .ThenByDescending(s => s.AverageAmount)
            .ToList();
    }

    private static bool IsCoveredByExistingPlan(
        string normalizedDesc,
        string category,
        decimal averageAmount,
        IReadOnlyList<RecurringPlan> plans)
    {
        foreach (var plan in plans)
        {
            var planName = NormalizeDescription(plan.Name);
            var planDesc = NormalizeDescription(plan.Description);

            if (planName.Equals(normalizedDesc, StringComparison.OrdinalIgnoreCase)
                || planDesc.Equals(normalizedDesc, StringComparison.OrdinalIgnoreCase)
                || (planName.Length >= 4 && normalizedDesc.Contains(planName, StringComparison.OrdinalIgnoreCase))
                || (normalizedDesc.Length >= 4 && planName.Contains(normalizedDesc, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (string.Equals(plan.Category, category, StringComparison.OrdinalIgnoreCase)
                && plan.Amount > 0m
                && Math.Abs(plan.Amount - averageAmount) <= Math.Max(plan.Amount, averageAmount) * 0.10m
                && SharesMeaningfulToken(normalizedDesc, planName + " " + planDesc))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SharesMeaningfulToken(string left, string right)
    {
        var leftTokens = left.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 4)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (leftTokens.Count == 0) return false;
        return right.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Any(t => t.Length >= 4 && leftTokens.Contains(t));
    }

    private static (string? Category, decimal GrowthPercent) FindFastestGrowingCategory(
        DateTime currentMonthStart,
        DateTime currentMonthEnd,
        DateTime lookbackStart,
        IReadOnlyList<FinanceTransaction> allTransactions)
    {
        var expenses = allTransactions
            .Where(t => string.Equals(t.Type, "Gider", StringComparison.OrdinalIgnoreCase) && t.Amount > 0m)
            .ToList();
        var currentByCat = expenses
            .Where(t => t.Date.Date >= currentMonthStart && t.Date.Date <= currentMonthEnd)
            .GroupBy(t => t.Category, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount), StringComparer.OrdinalIgnoreCase);

        var priorByCat = expenses
            .Where(t => t.Date.Date >= lookbackStart && t.Date.Date < currentMonthStart)
            .GroupBy(t => t.Category, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => new DateTime(x.Date.Year, x.Date.Month, 1)).Average(mg => mg.Sum(x => x.Amount)),
                StringComparer.OrdinalIgnoreCase);

        string? bestCat = null;
        var bestPct = 0m;
        foreach (var (cat, current) in currentByCat)
        {
            if (!priorByCat.TryGetValue(cat, out var mean) || mean <= 0m)
                continue;
            var growth = ((current - mean) / mean) * 100m;
            if (growth > 10m && (bestCat is null || growth > bestPct))
            {
                bestCat = cat;
                bestPct = Math.Round(growth, 1);
            }
        }

        return (bestCat, bestPct);
    }

    private static (string? AssetClassLabel, decimal ReturnPercent) FindTopInvestmentAssetClass(
        IReadOnlyList<InvestmentHolding> investments,
        IReadOnlyList<ExchangeRateQuote> rates,
        string targetCurrency)
    {
        var open = investments.Where(h => h.Quantity > 0m).ToList();
        if (open.Count == 0)
            return (null, 0m);

        var best = open
            .GroupBy(h => h.AssetType)
            .Select(g =>
            {
                decimal totalCost = 0m;
                decimal totalValue = 0m;
                foreach (var h in g)
                {
                    var cost = CurrencyConversionService.TryConvert(h.TotalCost, h.CurrencyCode, targetCurrency, rates, out var cc, out _) ? cc : h.TotalCost;
                    var val = CurrencyConversionService.TryConvert(h.MarketValue, h.CurrencyCode, targetCurrency, rates, out var cv, out _) ? cv : h.MarketValue;
                    totalCost += cost;
                    totalValue += val;
                }
                var retPct = totalCost > 0m ? ((totalValue - totalCost) / totalCost) * 100m : 0m;
                return (Label: InvestmentAssetTypes.ToLabel(g.Key), ReturnPct: Math.Round(retPct, 1));
            })
            .OrderByDescending(x => x.ReturnPct)
            .FirstOrDefault();

        return (best.Label, best.ReturnPct);
    }

    private static decimal ComputeFreeCashflowTrendDelta(
        DateTime currentMonthStart,
        DateTime currentMonthEnd,
        IReadOnlyList<FinanceTransaction> allTransactions)
    {
        var currentNet = MonthlyNet(currentMonthStart, currentMonthEnd, allTransactions);
        var priorNets = new List<decimal>();
        for (var i = 1; i <= 3; i++)
        {
            var mStart = currentMonthStart.AddMonths(-i);
            var mEnd = mStart.AddMonths(1).AddDays(-1);
            if (allTransactions.Any(t => t.Date.Date >= mStart && t.Date.Date <= mEnd))
                priorNets.Add(MonthlyNet(mStart, mEnd, allTransactions));
        }

        if (priorNets.Count == 0)
            return currentNet;

        return currentNet - priorNets.Average();
    }

    private static decimal MonthlyNet(DateTime start, DateTime end, IReadOnlyList<FinanceTransaction> transactions)
    {
        var slice = transactions.Where(t => t.Date.Date >= start && t.Date.Date <= end).ToList();
        var income = slice.Where(t => t.Type == "Gelir").Sum(t => t.Amount);
        var expense = slice.Where(t => t.Type == "Gider").Sum(t => t.Amount);
        return income - expense;
    }

    private static List<SmartInsightCard> BuildCards(
        IReadOnlyList<SpendingAnomaly> anomalies,
        IReadOnlyList<DiscoveredSubscription> subscriptions,
        string? fastestGrowingCat,
        decimal fastestGrowthPct,
        string? topAssetClass,
        decimal topAssetReturnPct,
        decimal cashflowDelta,
        string targetCurrency,
        bool isEnglish = false)
    {
        var cards = new List<SmartInsightCard>();

        foreach (var anomaly in anomalies.Take(2))
        {
            cards.Add(new SmartInsightCard(
                isEnglish
                    ? (anomaly.IsSingleLargeExpense
                        ? $"High Single Expense · {anomaly.Category}"
                        : $"Spending Anomaly · {anomaly.Category}")
                    : (anomaly.IsSingleLargeExpense
                        ? $"Yüksek Tekil Harcama · {anomaly.Category}"
                        : $"Harcama Anomalisi · {anomaly.Category}"),
                anomaly.Reason,
                anomaly.ExcessPercent >= 60m ? FinancialInsightSeverity.Critical : FinancialInsightSeverity.Warning,
                isEnglish ? "Anomaly" : "Anomali"));
        }

        if (subscriptions.Count > 0)
        {
            var topSub = subscriptions[0];
            cards.Add(new SmartInsightCard(
                isEnglish
                    ? $"Hidden Subscription Discovered ({subscriptions.Count})"
                    : $"Gizli Abonelik Keşfi ({subscriptions.Count})",
                isEnglish
                    ? $"'{topSub.Description}' repeats roughly every {topSub.AverageIntervalDays} days (~{FormatTry(topSub.AverageAmount)}) and is not registered in Recurring Plans."
                    : $"'{topSub.Description}' yaklaşık her {topSub.AverageIntervalDays} günde ~{FormatTry(topSub.AverageAmount)} tutarında tekrarlıyor ancak Düzenli Planlar'da kayıtlı değil.",
                FinancialInsightSeverity.Info,
                isEnglish ? "Subscription" : "Abonelik"));
        }

        if (!string.IsNullOrWhiteSpace(fastestGrowingCat))
        {
            cards.Add(new SmartInsightCard(
                isEnglish
                    ? $"Fastest Growing Expense: {fastestGrowingCat}"
                    : $"En Hızlı Artan Gider: {fastestGrowingCat}",
                isEnglish
                    ? $"{fastestGrowingCat} increased by +{fastestGrowthPct:0.#}% compared to prior period average."
                    : $"{fastestGrowingCat} kategorisi önceki dönem ortalamasına göre +%{fastestGrowthPct:0.#} artış gösterdi.",
                FinancialInsightSeverity.Warning,
                isEnglish ? "Trend" : "Trend"));
        }

        if (!string.IsNullOrWhiteSpace(topAssetClass))
        {
            cards.Add(new SmartInsightCard(
                isEnglish
                    ? $"Top Asset Class: {topAssetClass}"
                    : $"En Verimli Varlık Sınıfı: {topAssetClass}",
                isEnglish
                    ? $"In {targetCurrency} terms, open positions in {topAssetClass} delivered {(topAssetReturnPct >= 0m ? "+" : string.Empty)}{topAssetReturnPct:0.#}% return."
                    : $"{targetCurrency} bazında mevcut açık pozisyonlarda {topAssetClass} sınıfı %{(topAssetReturnPct >= 0m ? "+" : string.Empty)}{topAssetReturnPct:0.#} getiri sağladı.",
                topAssetReturnPct >= 0m ? FinancialInsightSeverity.Positive : FinancialInsightSeverity.Warning,
                isEnglish ? "Portfolio" : "Portföy"));
        }

        if (cashflowDelta != 0m)
        {
            var positive = cashflowDelta > 0m;
            cards.Add(new SmartInsightCard(
                isEnglish
                    ? (positive ? "Free Cash Flow Strengthening" : "Free Cash Flow Tightening")
                    : (positive ? "Serbest Nakit Akışı Güçleniyor" : "Serbest Nakit Akışında Daralma"),
                isEnglish
                    ? $"This month's net cash flow differs by {(positive ? "+" : "")}{FormatTry(cashflowDelta)} vs. the 3-month average."
                    : $"Bu ay net nakit akışınız son 3 ay ortalamasına göre {(positive ? "+" : "")}{FormatTry(cashflowDelta)} fark gösterdi.",
                positive ? FinancialInsightSeverity.Positive : FinancialInsightSeverity.Warning,
                isEnglish ? "Cash Flow" : "Nakit Akışı"));
        }

        return cards;
    }

    internal static string NormalizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return string.Empty;
        var lowered = description.Trim().ToLower(Tr);
        lowered = TrailingRefRegex().Replace(lowered, string.Empty);
        lowered = MultiSpaceRegex().Replace(lowered, " ").Trim();
        return lowered;
    }

    private static string NormalizeCurrency(string? currency)
        => string.IsNullOrWhiteSpace(currency) ? "TRY" : currency.Trim().ToUpperInvariant();

    private static string FormatTry(decimal value) => value.ToString("C2", Tr);
}
