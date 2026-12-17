namespace PersonalFinanceTracker.Core;

internal sealed record RebalanceAllocationRow(
    PortfolioStrategyClass AssetClass,
    string Label,
    decimal CurrentAmount,
    decimal CurrentWeightPercent,
    decimal TargetWeightPercent,
    decimal DriftPercent,
    decimal TargetAmount,
    decimal BuySellDelta,
    decimal NewCashContribution);

internal sealed record RebalancePlan(
    string BaseCurrency,
    decimal TotalPortfolioValue,
    decimal AdditionalCash,
    IReadOnlyList<RebalanceAllocationRow> Rows,
    decimal MaxAbsoluteDriftPercent,
    bool NeedsRebalancing);

internal sealed record FxAttributionItem(
    int HoldingId,
    string Symbol,
    string HoldingCurrency,
    string BaseCurrency,
    decimal PurchaseFxRate,
    decimal CurrentFxRate,
    decimal CostInBase,
    decimal MarketValueInBase,
    decimal TotalReturnInBase,
    decimal AssetPriceContributionInBase,
    decimal FxContributionInBase);

internal sealed record FxAttributionSummary(
    string BaseCurrency,
    decimal TotalCostInBase,
    decimal TotalMarketValueInBase,
    decimal TotalReturnInBase,
    decimal AssetPerformanceContributionInBase,
    decimal FxContributionInBase,
    IReadOnlyList<FxAttributionItem> Items);

internal sealed record BenchmarkComparisonItem(
    string Name,
    decimal BenchmarkReturnPercent,
    decimal PortfolioReturnPercent,
    decimal AlphaPercent);

internal sealed record BenchmarkComparisonSummary(
    string BaseCurrency,
    decimal PortfolioReturnPercent,
    decimal AnnualInflationPercent,
    decimal RealPortfolioReturnPercent,
    IReadOnlyList<BenchmarkComparisonItem> Benchmarks);

internal sealed class PortfolioStrategyService
{
    internal RebalancePlan BuildRebalancePlan(
        IReadOnlyList<InvestmentHolding> holdings,
        IReadOnlyList<FinancialAccount> accounts,
        IReadOnlyList<ExchangeRateQuote> rates,
        IReadOnlyList<TargetAllocationEntry> targets,
        string baseCurrency = "TRY",
        decimal additionalCash = 0m)
    {
        ArgumentNullException.ThrowIfNull(holdings);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(targets);
        if (additionalCash < 0m)
            throw new ArgumentOutOfRangeException(nameof(additionalCash), "Eklenecek nakit tutarı negatif olamaz.");

        var normalizedBase = NormalizeCurrency(baseCurrency);
        var validTargets = TargetAllocationStore.NormalizeAndValidate(targets);
        var targetMap = validTargets.ToDictionary(t => t.AssetClass, t => t.TargetPercent);

        var currentAmounts = PortfolioStrategyClasses.All.ToDictionary(c => c, _ => 0m);
        foreach (var h in holdings.Where(h => h.Quantity > 0m))
        {
            var cls = PortfolioStrategyClasses.MapInvestmentAsset(h.AssetType);
            var converted = ConvertToBase(h.MarketValue, h.CurrencyCode, normalizedBase, rates);
            currentAmounts[cls] += converted;
        }

        foreach (var account in accounts.Where(a => !a.IsArchived && a.Type != FinancialAccountType.CreditCard && a.Balance > 0m))
        {
            var converted = ConvertToBase(account.Balance, account.CurrencyCode, normalizedBase, rates);
            currentAmounts[PortfolioStrategyClass.Cash] += converted;
        }

        foreach (var cls in PortfolioStrategyClasses.All)
        {
            currentAmounts[cls] = decimal.Round(currentAmounts[cls], 2);
        }

        var totalValue = currentAmounts.Values.Sum();
        var postCashTotal = totalValue + decimal.Round(additionalCash, 2);

        // Mode (a): Buy / Sell exact zero-sum targets
        var targetAmounts = PortfolioStrategyClasses.All.ToDictionary(
            cls => cls,
            cls => decimal.Round(totalValue * (targetMap[cls] / 100m), 2));
        var buySellDeltas = PortfolioStrategyClasses.All.ToDictionary(
            cls => cls,
            cls => targetAmounts[cls] - currentAmounts[cls]);

        if (totalValue > 0m)
        {
            var deltaSum = buySellDeltas.Values.Sum();
            if (deltaSum != 0m)
            {
                var adjustClass = targetMap.OrderByDescending(kv => kv.Value).First().Key;
                targetAmounts[adjustClass] -= deltaSum;
                buySellDeltas[adjustClass] -= deltaSum;
            }
        }

        // Mode (b): New Cash Only (zero selling)
        var newCashAllocations = PortfolioStrategyClasses.All.ToDictionary(c => c, _ => 0m);
        var roundedCash = decimal.Round(additionalCash, 2);
        if (roundedCash > 0m)
        {
            var deficits = PortfolioStrategyClasses.All.ToDictionary(
                cls => cls,
                cls => Math.Max(0m, postCashTotal * (targetMap[cls] / 100m) - currentAmounts[cls]));
            var totalDeficit = deficits.Values.Sum();

            if (totalDeficit > 0m)
            {
                foreach (var cls in PortfolioStrategyClasses.All)
                {
                    var share = (deficits[cls] / totalDeficit) * roundedCash;
                    newCashAllocations[cls] = Math.Floor(share * 100m) / 100m;
                }
            }
            else
            {
                foreach (var cls in PortfolioStrategyClasses.All)
                {
                    var share = (targetMap[cls] / 100m) * roundedCash;
                    newCashAllocations[cls] = Math.Floor(share * 100m) / 100m;
                }
            }

            var remainder = roundedCash - newCashAllocations.Values.Sum();
            if (remainder != 0m)
            {
                var topClass = totalDeficit > 0m
                    ? deficits.OrderByDescending(kv => kv.Value).ThenByDescending(kv => targetMap[kv.Key]).First().Key
                    : targetMap.OrderByDescending(kv => kv.Value).First().Key;
                newCashAllocations[topClass] += remainder;
            }
        }

        var rows = new List<RebalanceAllocationRow>(PortfolioStrategyClasses.All.Count);
        var maxDrift = 0m;
        foreach (var cls in PortfolioStrategyClasses.All)
        {
            var currentAmt = currentAmounts[cls];
            var currentWeight = totalValue > 0m ? decimal.Round((currentAmt / totalValue) * 100m, 2) : 0m;
            var targetWeight = targetMap[cls];
            var drift = totalValue > 0m ? decimal.Round(currentWeight - targetWeight, 2) : 0m;
            maxDrift = Math.Max(maxDrift, Math.Abs(drift));

            rows.Add(new RebalanceAllocationRow(
                cls,
                PortfolioStrategyClasses.ToLabel(cls),
                currentAmt,
                currentWeight,
                targetWeight,
                drift,
                targetAmounts[cls],
                buySellDeltas[cls],
                newCashAllocations[cls]));
        }

        return new RebalancePlan(
            normalizedBase,
            totalValue,
            roundedCash,
            rows,
            maxDrift,
            totalValue > 0m && maxDrift > 5m);
    }

    internal FxAttributionSummary CalculateFxAttribution(
        IReadOnlyList<InvestmentHolding> holdings,
        IReadOnlyList<ExchangeRateQuote> currentRates,
        string baseCurrency = "TRY",
        IReadOnlyDictionary<int, decimal>? purchaseFxRatesByHoldingId = null)
    {
        ArgumentNullException.ThrowIfNull(holdings);
        ArgumentNullException.ThrowIfNull(currentRates);

        var targetBase = NormalizeCurrency(baseCurrency);
        var items = new List<FxAttributionItem>(holdings.Count);

        foreach (var h in holdings.Where(h => h.Quantity > 0m))
        {
            var holdingCurrency = NormalizeCurrency(h.CurrencyCode);
            var currentFx = CurrencyConversionService.TryConvert(1m, holdingCurrency, targetBase, currentRates, out var resolvedFx, out _)
                ? resolvedFx
                : 1m;
            var purchaseFx = purchaseFxRatesByHoldingId is not null
                && purchaseFxRatesByHoldingId.TryGetValue(h.Id, out var historicalFx)
                && historicalFx > 0m
                ? historicalFx
                : currentFx;

            var costInBase = decimal.Round(h.Quantity * h.AverageCost * purchaseFx, 2);
            var marketValueInBase = decimal.Round(h.Quantity * h.CurrentPrice * currentFx, 2);
            var totalReturnInBase = marketValueInBase - costInBase;
            var assetContribution = decimal.Round(h.Quantity * (h.CurrentPrice - h.AverageCost) * purchaseFx, 2);
            var fxContribution = totalReturnInBase - assetContribution;

            items.Add(new FxAttributionItem(
                h.Id,
                h.Symbol,
                holdingCurrency,
                targetBase,
                purchaseFx,
                currentFx,
                costInBase,
                marketValueInBase,
                totalReturnInBase,
                assetContribution,
                fxContribution));
        }

        return new FxAttributionSummary(
            targetBase,
            items.Sum(i => i.CostInBase),
            items.Sum(i => i.MarketValueInBase),
            items.Sum(i => i.TotalReturnInBase),
            items.Sum(i => i.AssetPriceContributionInBase),
            items.Sum(i => i.FxContributionInBase),
            items);
    }

    internal BenchmarkComparisonSummary CompareBenchmarks(
        string baseCurrency,
        decimal portfolioReturnPercent,
        decimal usdTryReturnPercent,
        decimal goldReturnPercent,
        decimal annualInflationPercent)
    {
        var normalizedBase = NormalizeCurrency(baseCurrency);
        var realReturn = annualInflationPercent > -100m
            ? decimal.Round((((1m + portfolioReturnPercent / 100m) / (1m + annualInflationPercent / 100m)) - 1m) * 100m, 2)
            : portfolioReturnPercent;

        var benchmarks = new List<BenchmarkComparisonItem>
        {
            new("USD/TRY Değişimi", decimal.Round(usdTryReturnPercent, 2), decimal.Round(portfolioReturnPercent, 2), decimal.Round(portfolioReturnPercent - usdTryReturnPercent, 2)),
            new("Gram Altın (GAU/TRY)", decimal.Round(goldReturnPercent, 2), decimal.Round(portfolioReturnPercent, 2), decimal.Round(portfolioReturnPercent - goldReturnPercent, 2)),
            new("Yıllık Enflasyon Eşiği", decimal.Round(annualInflationPercent, 2), decimal.Round(portfolioReturnPercent, 2), decimal.Round(portfolioReturnPercent - annualInflationPercent, 2))
        };

        return new BenchmarkComparisonSummary(
            normalizedBase,
            decimal.Round(portfolioReturnPercent, 2),
            decimal.Round(annualInflationPercent, 2),
            realReturn,
            benchmarks);
    }

    private static decimal ConvertToBase(decimal amount, string fromCurrency, string targetCurrency, IReadOnlyList<ExchangeRateQuote> rates) =>
        CurrencyConversionService.TryConvert(amount, NormalizeCurrency(fromCurrency), targetCurrency, rates, out var converted, out _)
            ? converted
            : amount;

    private static string NormalizeCurrency(string? code)
    {
        var s = (code ?? string.Empty).Trim().ToUpperInvariant();
        return s.Length == 3 && s.All(char.IsAsciiLetter) ? s : "TRY";
    }
}
