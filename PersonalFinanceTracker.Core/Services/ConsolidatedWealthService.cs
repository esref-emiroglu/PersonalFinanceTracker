using System.IO;

namespace PersonalFinanceTracker.Core;

internal sealed record WorkspaceWealthBreakdown(
    int WorkspaceId,
    string WorkspaceName,
    WorkspaceType WorkspaceType,
    bool IsDemoWorkspace,
    decimal LiquidAssets,
    decimal InvestmentAssets,
    decimal OpenReceivables,
    decimal CreditCardDebt,
    decimal LoanRemainingPrincipal,
    decimal OpenPayables,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal NetWorth,
    decimal WeightPercent);

internal sealed record ConsolidatedWealthReport(
    string BaseCurrency,
    bool ExcludeDemoWorkspace,
    int IncludedWorkspaceCount,
    decimal TotalLiquidAssets,
    decimal TotalInvestmentAssets,
    decimal TotalOpenReceivables,
    decimal TotalCreditCardDebt,
    decimal TotalLoanRemainingPrincipal,
    decimal TotalOpenPayables,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal TotalNetWorth,
    IReadOnlyList<WorkspaceWealthBreakdown> Workspaces);

/// <summary>
/// Aggregates Net Worth, liquid cash/bank balances, investments, card debt, loans, and personal receivables/payables
/// across all active workspaces into the user's configured base currency without WPF dependencies.
/// </summary>
internal sealed class ConsolidatedWealthService
{
    private readonly FinanceDatabase _database;

    internal ConsolidatedWealthService(FinanceDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    internal ConsolidatedWealthReport BuildReport(
        bool excludeDemoWorkspace = true,
        string? baseCurrency = null,
        IReadOnlyList<ExchangeRateQuote>? preloadedRates = null)
    {
        var targetCurrency = string.IsNullOrWhiteSpace(baseCurrency)
            ? NormalizeCurrency(new AppPreferenceStore(_database).Load().BaseCurrency)
            : NormalizeCurrency(baseCurrency);

        if (!File.Exists(_database.PathName))
        {
            return new ConsolidatedWealthReport(
                targetCurrency,
                excludeDemoWorkspace,
                0,
                0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m,
                []);
        }

        var catalog = new WorkspaceStore(_database).LoadCatalog();
        var rates = preloadedRates ?? new ExchangeRateStore(_database).LoadAll();
        var supportsAccounts = _database.SupportsAccountsSchema();

        var candidates = catalog.Workspaces
            .Where(ws => !excludeDemoWorkspace
                || !string.Equals(ws.Name.Trim(), DemoWorkspaceSeeder.DemoWorkspaceName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var rawRows = new List<WorkspaceWealthBreakdown>(candidates.Count);

        foreach (var ws in candidates)
        {
            var isDemo = string.Equals(ws.Name.Trim(), DemoWorkspaceSeeder.DemoWorkspaceName, StringComparison.OrdinalIgnoreCase);

            decimal liquid = 0m;
            decimal cardDebt = 0m;
            if (supportsAccounts)
            {
                var accounts = new FinancialAccountStore(_database, ws.Id).Load(includeArchived: false);
                var liquidMap = accounts
                    .Where(a => a.Type != FinancialAccountType.CreditCard && a.Balance != 0m)
                    .GroupBy(a => NormalizeCurrency(a.CurrencyCode), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Sum(a => a.Balance), StringComparer.OrdinalIgnoreCase);
                if (liquidMap.Count > 0)
                    liquid = CurrencyConversionService.Consolidate(liquidMap, rates, targetCurrency).ConsolidatedAmount;

                var cardMap = accounts
                    .Where(a => a.Type == FinancialAccountType.CreditCard && a.Debt > 0m)
                    .GroupBy(a => NormalizeCurrency(a.CurrencyCode), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Sum(a => a.Debt), StringComparer.OrdinalIgnoreCase);
                if (cardMap.Count > 0)
                    cardDebt = CurrencyConversionService.Consolidate(cardMap, rates, targetCurrency).ConsolidatedAmount;
            }

            decimal invAssets = 0m;
            var holdings = new InvestmentStore(_database, ws.Id).Load();
            if (holdings.Count > 0)
            {
                var invMap = holdings
                    .Where(h => h.Quantity > 0m && h.MarketValue > 0m)
                    .GroupBy(h => NormalizeCurrency(h.CurrencyCode), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Sum(h => h.MarketValue), StringComparer.OrdinalIgnoreCase);
                if (invMap.Count > 0)
                    invAssets = CurrencyConversionService.Consolidate(invMap, rates, targetCurrency).ConsolidatedAmount;
            }

            var exposure = new LoanAndDebtStore(_database, ws.Id).LoadDebtExposureSummary();
            var loanMap = exposure.ActiveLoanRemaining;
            var recMap = exposure.OpenReceivables;
            var payMap = exposure.OpenPayables;

            var loanPrincipal = loanMap.Count > 0
                ? CurrencyConversionService.Consolidate(loanMap, rates, targetCurrency).ConsolidatedAmount
                : 0m;
            var receivables = recMap.Count > 0
                ? CurrencyConversionService.Consolidate(recMap, rates, targetCurrency).ConsolidatedAmount
                : 0m;
            var payables = payMap.Count > 0
                ? CurrencyConversionService.Consolidate(payMap, rates, targetCurrency).ConsolidatedAmount
                : 0m;

            var totalAssets = decimal.Round(liquid + invAssets + receivables, 2);
            var totalLiabilities = decimal.Round(cardDebt + loanPrincipal + payables, 2);
            var netWorth = decimal.Round(totalAssets - totalLiabilities, 2);

            rawRows.Add(new WorkspaceWealthBreakdown(
                ws.Id,
                ws.Name,
                ws.Type,
                isDemo,
                decimal.Round(liquid, 2),
                decimal.Round(invAssets, 2),
                decimal.Round(receivables, 2),
                decimal.Round(cardDebt, 2),
                decimal.Round(loanPrincipal, 2),
                decimal.Round(payables, 2),
                totalAssets,
                totalLiabilities,
                netWorth,
                0m));
        }

        var positiveNetSum = rawRows.Where(r => r.NetWorth > 0m).Sum(r => r.NetWorth);
        var weighted = rawRows
            .Select(r =>
            {
                decimal weight = positiveNetSum > 0m
                    ? decimal.Round(Math.Max(0m, r.NetWorth) / positiveNetSum * 100m, 1)
                    : (rawRows.Count > 0 ? decimal.Round(100m / rawRows.Count, 1) : 0m);
                return r with { WeightPercent = weight };
            })
            .OrderByDescending(r => r.NetWorth)
            .ThenBy(r => r.WorkspaceId)
            .ToList();

        return new ConsolidatedWealthReport(
            targetCurrency,
            excludeDemoWorkspace,
            weighted.Count,
            decimal.Round(weighted.Sum(w => w.LiquidAssets), 2),
            decimal.Round(weighted.Sum(w => w.InvestmentAssets), 2),
            decimal.Round(weighted.Sum(w => w.OpenReceivables), 2),
            decimal.Round(weighted.Sum(w => w.CreditCardDebt), 2),
            decimal.Round(weighted.Sum(w => w.LoanRemainingPrincipal), 2),
            decimal.Round(weighted.Sum(w => w.OpenPayables), 2),
            decimal.Round(weighted.Sum(w => w.TotalAssets), 2),
            decimal.Round(weighted.Sum(w => w.TotalLiabilities), 2),
            decimal.Round(weighted.Sum(w => w.NetWorth), 2),
            weighted);
    }

    private static string NormalizeCurrency(string? code)
    {
        var s = (code ?? string.Empty).Trim().ToUpperInvariant();
        return s.Length == 3 && s.All(char.IsAsciiLetter) ? s : "TRY";
    }
}
