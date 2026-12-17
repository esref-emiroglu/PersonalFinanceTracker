using System.Globalization;
using System.IO;
using System.Text;

namespace PersonalFinanceTracker.Core;

internal enum InvestmentAssetType
{
    Stock,
    Fund,
    GoldCommodity,
    Currency,
    Crypto,
    FixedIncome
}

internal static class InvestmentAssetTypes
{
    internal static IReadOnlyList<InvestmentAssetType> All { get; } =
    [
        InvestmentAssetType.Stock,
        InvestmentAssetType.Fund,
        InvestmentAssetType.GoldCommodity,
        InvestmentAssetType.Currency,
        InvestmentAssetType.Crypto,
        InvestmentAssetType.FixedIncome
    ];

    internal static string ToLabel(InvestmentAssetType type) => type switch
    {
        InvestmentAssetType.Stock => "Hisse Senedi",
        InvestmentAssetType.Fund => "Yatırım Fonu",
        InvestmentAssetType.GoldCommodity => "Altın / Emtia",
        InvestmentAssetType.Currency => "Döviz",
        InvestmentAssetType.Crypto => "Kripto",
        InvestmentAssetType.FixedIncome => "Mevduat / Tahvil",
        _ => "Diğer"
    };

    internal static string ToStorageKey(InvestmentAssetType type) => type switch
    {
        InvestmentAssetType.Stock => "Stock",
        InvestmentAssetType.Fund => "Fund",
        InvestmentAssetType.GoldCommodity => "GoldCommodity",
        InvestmentAssetType.Currency => "Currency",
        InvestmentAssetType.Crypto => "Crypto",
        InvestmentAssetType.FixedIncome => "FixedIncome",
        _ => "Stock"
    };

    internal static InvestmentAssetType ParseStorageKey(string? key) => key?.Trim() switch
    {
        var s when string.Equals(s, "Stock", StringComparison.OrdinalIgnoreCase) => InvestmentAssetType.Stock,
        var s when string.Equals(s, "Fund", StringComparison.OrdinalIgnoreCase) => InvestmentAssetType.Fund,
        var s when string.Equals(s, "GoldCommodity", StringComparison.OrdinalIgnoreCase) => InvestmentAssetType.GoldCommodity,
        var s when string.Equals(s, "Currency", StringComparison.OrdinalIgnoreCase) => InvestmentAssetType.Currency,
        var s when string.Equals(s, "Crypto", StringComparison.OrdinalIgnoreCase) => InvestmentAssetType.Crypto,
        var s when string.Equals(s, "FixedIncome", StringComparison.OrdinalIgnoreCase) => InvestmentAssetType.FixedIncome,
        _ => throw new InvalidDataException($"Desteklenmeyen yatırım varlık türü: {key}")
    };

    internal static string ToAccentHex(InvestmentAssetType type) => type switch
    {
        InvestmentAssetType.Stock => "#38BDF8",
        InvestmentAssetType.Fund => "#818CF8",
        InvestmentAssetType.GoldCommodity => "#FACC15",
        InvestmentAssetType.Currency => "#22D99B",
        InvestmentAssetType.Crypto => "#C084FC",
        InvestmentAssetType.FixedIncome => "#2DD4BF",
        _ => "#60A5FA"
    };
}

internal sealed record InvestmentHolding(
    int Id,
    int WorkspaceId,
    string Symbol,
    string Name,
    InvestmentAssetType AssetType,
    decimal Quantity,
    decimal AverageCost,
    decimal CurrentPrice,
    string CurrencyCode,
    DateTime PurchaseDate,
    string Notes,
    DateTime UpdatedAt)
{
    public decimal TotalCost => Quantity * AverageCost;
    public decimal MarketValue => Quantity * CurrentPrice;
    public decimal ProfitLoss => MarketValue - TotalCost;
    public decimal ReturnPercent => TotalCost > 0m ? (ProfitLoss / TotalCost) * 100m : 0m;
    public string AssetTypeLabel => InvestmentAssetTypes.ToLabel(AssetType);
}

internal sealed record InvestmentHoldingInput(
    string Symbol,
    string Name,
    InvestmentAssetType AssetType,
    decimal Quantity,
    decimal AverageCost,
    decimal CurrentPrice,
    string CurrencyCode,
    DateTime PurchaseDate,
    string Notes);

internal sealed record AssetAllocationSlice(
    InvestmentAssetType AssetType,
    string Label,
    decimal MarketValue,
    decimal Percentage,
    int Count,
    string AccentHex);

internal sealed record CurrencyPortfolioSummary(
    string CurrencyCode,
    decimal TotalMarketValue,
    decimal TotalCost,
    decimal TotalProfitLoss,
    decimal TotalReturnPercent,
    int HoldingCount,
    int ProfitableCount,
    int LossCount,
    InvestmentHolding? BestPerformer,
    InvestmentHolding? WorstPerformer,
    IReadOnlyList<AssetAllocationSlice> Allocations);

internal sealed record PortfolioSummary(
    string ActiveCurrency,
    decimal TotalMarketValue,
    decimal TotalCost,
    decimal TotalProfitLoss,
    decimal TotalReturnPercent,
    int HoldingCount,
    int ProfitableCount,
    int LossCount,
    InvestmentHolding? BestPerformer,
    InvestmentHolding? WorstPerformer,
    IReadOnlyList<AssetAllocationSlice> Allocations,
    IReadOnlyList<string> Currencies,
    IReadOnlyList<CurrencyPortfolioSummary> ByCurrency);

internal static class PortfolioAnalyticsService
{
    internal static PortfolioSummary Calculate(IReadOnlyList<InvestmentHolding> holdings, string? currencyFilter = null)
    {
        ArgumentNullException.ThrowIfNull(holdings);
        var requested = string.IsNullOrWhiteSpace(currencyFilter) ? null : currencyFilter.Trim().ToUpperInvariant();
        if (holdings.Count == 0)
        {
            return new PortfolioSummary(requested ?? "TRY", 0m, 0m, 0m, 0m, 0, 0, 0, null, null, [], [], []);
        }

        var byCurrency = holdings
            .GroupBy(h => h.CurrencyCode.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Key.Equals("TRY", StringComparison.OrdinalIgnoreCase))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var items = group.ToList();
                var totalValue = items.Sum(h => h.MarketValue);
                var totalCost = items.Sum(h => h.TotalCost);
                var totalProfitLoss = totalValue - totalCost;
                var totalReturnPercent = totalCost > 0m ? (totalProfitLoss / totalCost) * 100m : 0m;
                var profitableCount = items.Count(h => h.ProfitLoss > 0m);
                var lossCount = items.Count(h => h.ProfitLoss < 0m);
                var best = items.OrderByDescending(h => h.ReturnPercent).ThenByDescending(h => h.ProfitLoss).FirstOrDefault();
                var worst = items.OrderBy(h => h.ReturnPercent).ThenBy(h => h.ProfitLoss).FirstOrDefault();

                var allocations = items
                    .GroupBy(h => h.AssetType)
                    .Select(assetGroup =>
                    {
                        var value = assetGroup.Sum(h => h.MarketValue);
                        var percentage = totalValue > 0m ? (value / totalValue) * 100m : 0m;
                        return new AssetAllocationSlice(
                            assetGroup.Key,
                            InvestmentAssetTypes.ToLabel(assetGroup.Key),
                            value,
                            percentage,
                            assetGroup.Count(),
                            InvestmentAssetTypes.ToAccentHex(assetGroup.Key));
                    })
                    .OrderByDescending(s => s.MarketValue)
                    .ThenBy(s => s.Label, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                return new CurrencyPortfolioSummary(
                    group.Key,
                    totalValue,
                    totalCost,
                    totalProfitLoss,
                    totalReturnPercent,
                    items.Count,
                    profitableCount,
                    lossCount,
                    best,
                    worst,
                    allocations);
            })
            .ToList();

        var currencies = byCurrency.Select(x => x.CurrencyCode).ToList();
        CurrencyPortfolioSummary? active = requested is not null
            ? byCurrency.FirstOrDefault(x => x.CurrencyCode.Equals(requested, StringComparison.OrdinalIgnoreCase))
            : byCurrency[0];

        if (active is null)
        {
            return new PortfolioSummary(
                requested!,
                0m,
                0m,
                0m,
                0m,
                0,
                0,
                0,
                null,
                null,
                [],
                currencies,
                byCurrency);
        }

        return new PortfolioSummary(
            active.CurrencyCode,
            active.TotalMarketValue,
            active.TotalCost,
            active.TotalProfitLoss,
            active.TotalReturnPercent,
            active.HoldingCount,
            active.ProfitableCount,
            active.LossCount,
            active.BestPerformer,
            active.WorstPerformer,
            active.Allocations,
            currencies,
            byCurrency);
    }
}

internal static class InvestmentCsvExporter
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    internal static void Export(string path, IEnumerable<InvestmentHolding> holdings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(holdings);

        var lines = new List<string>
        {
            string.Join(';', new[]
            {
                "Sembol", "Varlık Adı", "Tür", "Adet", "Ortalama Maliyet", "Güncel Fiyat",
                "Para Birimi", "Toplam Maliyet", "Güncel Değer", "Kâr/Zarar", "Getiri %", "Alış Tarihi", "Notlar"
            }.Select(Escape))
        };

        foreach (var holding in holdings)
        {
            lines.Add(string.Join(';', new[]
            {
                holding.Symbol,
                holding.Name,
                holding.AssetTypeLabel,
                holding.Quantity.ToString("0.######", Turkish),
                holding.AverageCost.ToString("N4", Turkish),
                holding.CurrentPrice.ToString("N4", Turkish),
                holding.CurrencyCode,
                holding.TotalCost.ToString("N2", Turkish),
                holding.MarketValue.ToString("N2", Turkish),
                holding.ProfitLoss.ToString("N2", Turkish),
                holding.ReturnPercent.ToString("N2", Turkish),
                holding.PurchaseDate.ToString("dd.MM.yyyy", Turkish),
                holding.Notes
            }.Select(Escape)));
        }

        File.WriteAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Escape(string? value)
    {
        value ??= string.Empty;
        var firstMeaningful = value.AsSpan().TrimStart();
        if (value.Length > 0 && (value[0] is '\t' or '\r' or '\n'
            || (firstMeaningful.Length > 0 && firstMeaningful[0] is '=' or '+' or '-' or '@')))
            value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
