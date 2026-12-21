using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal sealed record FinancialHealthScoreBreakdown(
    int OverallScore,
    string GradeLabel,
    string BaseCurrency,
    decimal SavingsRatePercent,
    int SavingsScore,
    decimal EmergencyRunwayMonths,
    int RunwayScore,
    decimal DebtToAssetRatioPercent,
    int DebtScore,
    decimal InvestmentRatioPercent,
    int InvestmentScore,
    decimal NetWorth,
    decimal LiquidAssets,
    decimal InvestmentAssets,
    decimal TotalDebt,
    decimal AverageMonthlyIncome,
    decimal AverageMonthlyExpense,
    decimal FutureInstallmentObligation,
    IReadOnlyList<FinancialInsight> Insights,
    bool HasInsufficientData = false);

internal sealed class FinancialInsightsService
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    internal FinancialHealthScoreBreakdown Evaluate(
        DateTime referenceDate,
        IReadOnlyList<FinanceTransaction> recentTransactions,
        IReadOnlyList<FinancialAccount> accounts,
        IReadOnlyList<MonthlyBudget> currentMonthBudgets,
        IReadOnlyList<InvestmentHolding> investments,
        IReadOnlyList<ExchangeRateQuote> rates,
        IReadOnlyList<InstallmentScheduleItem> unpaidInstallments,
        string? baseCurrency = null,
        IReadOnlyDictionary<string, decimal>? loanDebtByCurrency = null,
        IReadOnlyDictionary<string, decimal>? openReceivablesByCurrency = null,
        IReadOnlyDictionary<string, decimal>? openPayablesByCurrency = null)
    {
        ArgumentNullException.ThrowIfNull(recentTransactions);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(currentMonthBudgets);
        ArgumentNullException.ThrowIfNull(investments);
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(unpaidInstallments);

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

        var liquidAssets = liquidByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(liquidByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var cardDebt = debtByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(debtByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var loanDebt = loanDebtByCurrency is { Count: > 0 }
            ? CurrencyConversionService.Consolidate(loanDebtByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var payableDebt = openPayablesByCurrency is { Count: > 0 }
            ? CurrencyConversionService.Consolidate(openPayablesByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var receivableAssets = openReceivablesByCurrency is { Count: > 0 }
            ? CurrencyConversionService.Consolidate(openReceivablesByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;
        var totalDebt = cardDebt + loanDebt + payableDebt;
        var investmentAssets = invByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(invByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;

        var totalAssets = liquidAssets + investmentAssets + receivableAssets;
        var netWorth = totalAssets - totalDebt;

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

        var avgIncome = CurrencyConversionService.TryConvert(avgIncomeRaw, "TRY", targetCurrency, rates, out var convInc, out _)
            ? convInc
            : avgIncomeRaw;
        var avgExpense = CurrencyConversionService.TryConvert(avgExpenseRaw, "TRY", targetCurrency, rates, out var convExp, out _)
            ? convExp
            : avgExpenseRaw;

        var futureInstallmentsByCurrency = unpaidInstallments
            .Where(i => i.Status is InstallmentStatus.Scheduled or InstallmentStatus.Billed)
            .GroupBy(i => NormalizeCurrency(i.CurrencyCode), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.Amount), StringComparer.OrdinalIgnoreCase);
        var futureInstallmentTotal = futureInstallmentsByCurrency.Count > 0
            ? CurrencyConversionService.Consolidate(futureInstallmentsByCurrency, rates, targetCurrency).ConsolidatedAmount
            : 0m;

        var savingsRate = avgIncome > 0m
            ? ((avgIncome - avgExpense) / avgIncome) * 100m
            : 0m;
        var runwayMonths = avgExpense > 0m
            ? liquidAssets / avgExpense
            : (liquidAssets > 0m ? 12m : 0m);
        var debtToAssetRatio = totalAssets > 0m
            ? (totalDebt / totalAssets) * 100m
            : (totalDebt > 0m ? 100m : 0m);
        var investmentRatio = totalAssets > 0m
            ? (investmentAssets / totalAssets) * 100m
            : 0m;

        var hasNoFinancialData = totalAssets == 0m
            && totalDebt == 0m
            && windowTx.Count == 0
            && futureInstallmentTotal == 0m;

        int savingsScore;
        int runwayScore;
        int debtScore;
        int investmentScore;
        int overallScore;
        string grade;
        if (hasNoFinancialData)
        {
            savingsScore = 0;
            runwayScore = 0;
            debtScore = 0;
            investmentScore = 0;
            overallScore = 0;
            grade = "Veri bekleniyor";
        }
        else
        {
            savingsScore = (int)Math.Round(Math.Clamp(savingsRate / 30m, 0m, 1m) * 30m);
            runwayScore = (int)Math.Round(Math.Clamp(runwayMonths / 6m, 0m, 1m) * 30m);
            debtScore = (int)Math.Round(Math.Clamp(1m - (debtToAssetRatio / 80m), 0m, 1m) * 25m);
            investmentScore = (int)Math.Round(Math.Clamp(investmentRatio / 30m, 0m, 1m) * 15m);
            overallScore = Math.Clamp(savingsScore + runwayScore + debtScore + investmentScore, 0, 100);

            grade = overallScore switch
            {
                >= 85 => "Mükemmel",
                >= 70 => "Güçlü",
                >= 50 => "Dengeli",
                >= 30 => "Geliştirilmeli",
                _ => "Kritik"
            };
        }

        var insights = new List<FinancialInsight>();
        if (avgIncome > 0m)
        {
            if (savingsRate >= 20m)
                insights.Add(new FinancialInsight($"Güçlü Tasarruf Oranı (%{savingsRate:0.#})", $"Ortalama aylık gelirinizin %{savingsRate:0.#} kadarı tasarrufta kalıyor.", FinancialInsightSeverity.Positive));
            else if (savingsRate >= 0m)
                insights.Add(new FinancialInsight($"Tasarruf Oranı %{savingsRate:0.#}", "İdeal %20+ tasarruf hedefine yaklaşmak için bütçe limitlerini sıkılaştırabilirsiniz.", FinancialInsightSeverity.Info));
            else
                insights.Add(new FinancialInsight($"Negatif Tasarruf (%{savingsRate:0.#})", "Son dönem ortalama giderler gelirleri aşıyor.", FinancialInsightSeverity.Critical));
        }

        if (avgExpense > 0m)
        {
            var sev = runwayMonths >= 6m ? FinancialInsightSeverity.Positive : runwayMonths >= 3m ? FinancialInsightSeverity.Info : FinancialInsightSeverity.Warning;
            insights.Add(new FinancialInsight($"Acil Durum Fonu Ömrü: {runwayMonths:0.#} ay", $"Mevcut likit varlıklar ({FormatMoney(liquidAssets, targetCurrency)}) ortalama aylık gideri {runwayMonths:0.#} ay karşılıyor.", sev));
        }

        if (debtToAssetRatio > 40m)
        {
            insights.Add(new FinancialInsight($"Borç/Varlık Oranı Yüksek (%{debtToAssetRatio:0.#})", $"Toplam kart borcu ({FormatMoney(totalDebt, targetCurrency)}) varlıkların %40'ını aşıyor.", FinancialInsightSeverity.Warning));
        }

        if (futureInstallmentTotal > 0m)
        {
            insights.Add(new FinancialInsight($"Gelecek Taksit Yükü: {FormatMoney(futureInstallmentTotal, targetCurrency)}", "Önümüzdeki dönem kredi kartı ekstrelerine dağılacak toplam bekleyen taksit tutarı.", FinancialInsightSeverity.Info));
        }

        foreach (var budget in currentMonthBudgets.Where(b => b.LimitAmount > 0m && b.SpentAmount > b.LimitAmount))
        {
            insights.Add(new FinancialInsight($"Bütçe Aşımı: {budget.Category}", $"{budget.Category} kategorisinde bütçe limiti aşıldı.", FinancialInsightSeverity.Critical));
        }

        return new FinancialHealthScoreBreakdown(
            overallScore,
            grade,
            targetCurrency,
            decimal.Round(savingsRate, 1),
            savingsScore,
            decimal.Round(runwayMonths, 1),
            runwayScore,
            decimal.Round(debtToAssetRatio, 1),
            debtScore,
            decimal.Round(investmentRatio, 1),
            investmentScore,
            decimal.Round(netWorth, 2),
            decimal.Round(liquidAssets, 2),
            decimal.Round(investmentAssets, 2),
            decimal.Round(totalDebt, 2),
            decimal.Round(avgIncome, 2),
            decimal.Round(avgExpense, 2),
            decimal.Round(futureInstallmentTotal, 2),
            insights,
            hasNoFinancialData);
    }

    private static string NormalizeCurrency(string? code)
    {
        var s = (code ?? string.Empty).Trim().ToUpperInvariant();
        return s.Length == 3 && s.All(char.IsAsciiLetter) ? s : "TRY";
    }

    private static string FormatMoney(decimal amount, string currency) =>
        currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? amount.ToString("C2", Tr)
            : $"{amount.ToString("N2", Tr)} {currency}";
}
