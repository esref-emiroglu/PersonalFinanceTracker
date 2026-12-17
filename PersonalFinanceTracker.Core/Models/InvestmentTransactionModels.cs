using System.IO;

namespace PersonalFinanceTracker.Core;

internal enum InvestmentTransactionType
{
    Buy,
    Sell,
    Dividend
}

internal static class InvestmentTransactionTypes
{
    internal static IReadOnlyList<InvestmentTransactionType> All { get; } =
    [
        InvestmentTransactionType.Buy,
        InvestmentTransactionType.Sell,
        InvestmentTransactionType.Dividend
    ];

    internal static string ToLabel(InvestmentTransactionType type) => type switch
    {
        InvestmentTransactionType.Buy => "Alım",
        InvestmentTransactionType.Sell => "Satış",
        InvestmentTransactionType.Dividend => "Temettü",
        _ => "İşlem"
    };

    internal static string ToStorageKey(InvestmentTransactionType type) => type switch
    {
        InvestmentTransactionType.Buy => "Buy",
        InvestmentTransactionType.Sell => "Sell",
        InvestmentTransactionType.Dividend => "Dividend",
        _ => "Buy"
    };

    internal static InvestmentTransactionType ParseStorageKey(string? key) => key?.Trim() switch
    {
        var s when string.Equals(s, "Buy", StringComparison.OrdinalIgnoreCase) => InvestmentTransactionType.Buy,
        var s when string.Equals(s, "Sell", StringComparison.OrdinalIgnoreCase) => InvestmentTransactionType.Sell,
        var s when string.Equals(s, "Dividend", StringComparison.OrdinalIgnoreCase) => InvestmentTransactionType.Dividend,
        _ => throw new InvalidDataException($"Desteklenmeyen yatırım işlem türü: {key}")
    };
}

internal sealed record InvestmentTransaction(
    int Id,
    int WorkspaceId,
    int HoldingId,
    string Symbol,
    string HoldingName,
    InvestmentTransactionType TransactionType,
    decimal Quantity,
    decimal UnitPrice,
    decimal Fee,
    decimal TotalAmount,
    decimal RealizedProfitLoss,
    string CurrencyCode,
    int? AccountId,
    DateTime TransactionDate,
    string Notes,
    decimal QuantityBefore,
    decimal AverageCostBefore,
    bool IsCancelled,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public string TypeLabel => InvestmentTransactionTypes.ToLabel(TransactionType);
    public bool IsActive => !IsCancelled;
}

internal sealed record InvestmentTransactionInput(
    int HoldingId,
    InvestmentTransactionType TransactionType,
    decimal Quantity,
    decimal UnitPrice,
    decimal Fee,
    int? AccountId,
    DateTime TransactionDate,
    string Notes,
    decimal GrossDividendAmount = 0m);

internal sealed record InvestmentTradeSimulation(
    decimal Quantity,
    decimal UnitPrice,
    decimal Fee,
    decimal TotalAmount,
    decimal RealizedProfitLoss,
    decimal NewQuantity,
    decimal NewAverageCost,
    string NormalizedNotes);

internal static class InvestmentTransactionCalculator
{
    internal static InvestmentTradeSimulation Simulate(InvestmentHolding holding, InvestmentTransactionInput input)
    {
        ArgumentNullException.ThrowIfNull(holding);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Fee < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Komisyon veya kesinti tutarı negatif olamaz.");

        var notes = (input.Notes ?? string.Empty).Trim();
        if (notes.Length > 300)
            throw new ArgumentException("Notlar en fazla 300 karakter olabilir.", nameof(input));

        switch (input.TransactionType)
        {
            case InvestmentTransactionType.Buy:
            {
                if (input.Quantity <= 0m)
                    throw new ArgumentOutOfRangeException(nameof(input), "Alım adedi sıfırdan büyük olmalıdır.");
                if (input.UnitPrice <= 0m)
                    throw new ArgumentOutOfRangeException(nameof(input), "Birim alım fiyatı sıfırdan büyük olmalıdır.");

                var totalAmount = input.Quantity * input.UnitPrice + input.Fee;
                var newQuantity = holding.Quantity + input.Quantity;
                var existingCostBasis = holding.Quantity * holding.AverageCost;
                var newAverageCost = (existingCostBasis + totalAmount) / newQuantity;

                return new InvestmentTradeSimulation(
                    input.Quantity,
                    input.UnitPrice,
                    input.Fee,
                    totalAmount,
                    0m,
                    newQuantity,
                    newAverageCost,
                    notes);
            }
            case InvestmentTransactionType.Sell:
            {
                if (input.Quantity <= 0m)
                    throw new ArgumentOutOfRangeException(nameof(input), "Satış adedi sıfırdan büyük olmalıdır.");
                if (input.UnitPrice <= 0m)
                    throw new ArgumentOutOfRangeException(nameof(input), "Birim satış fiyatı sıfırdan büyük olmalıdır.");
                if (input.Quantity > holding.Quantity)
                    throw new InvalidOperationException("Satış adedi mevcut pozisyon adedini aşamaz.");

                var gross = input.Quantity * input.UnitPrice;
                if (input.Fee > gross)
                    throw new ArgumentException("Komisyon satış tutarını aşamaz.", nameof(input));

                var totalAmount = gross - input.Fee;
                var costBasis = input.Quantity * holding.AverageCost;
                var realizedProfitLoss = totalAmount - costBasis;
                var newQuantity = holding.Quantity - input.Quantity;

                return new InvestmentTradeSimulation(
                    input.Quantity,
                    input.UnitPrice,
                    input.Fee,
                    totalAmount,
                    realizedProfitLoss,
                    newQuantity,
                    holding.AverageCost,
                    notes);
            }
            case InvestmentTransactionType.Dividend:
            {
                if (input.GrossDividendAmount <= 0m)
                    throw new ArgumentOutOfRangeException(nameof(input), "Brüt temettü tutarı sıfırdan büyük olmalıdır.");
                if (input.Fee >= input.GrossDividendAmount)
                    throw new ArgumentException("Kesinti brüt temettü tutarından küçük olmalıdır.", nameof(input));

                var totalAmount = input.GrossDividendAmount - input.Fee;
                return new InvestmentTradeSimulation(
                    0m,
                    0m,
                    input.Fee,
                    totalAmount,
                    0m,
                    holding.Quantity,
                    holding.AverageCost,
                    notes);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(input), "Desteklenmeyen yatırım işlem türü.");
        }
    }
}

internal sealed record CurrencyRealizedSummary(
    string CurrencyCode,
    decimal RealizedTradeProfitLoss,
    decimal TotalDividends,
    int ActiveTransactionCount,
    int BuyCount,
    int SellCount,
    int DividendCount)
{
    public decimal TotalRealizedGain => RealizedTradeProfitLoss + TotalDividends;
}

internal static class InvestmentTransactionAnalytics
{
    internal static IReadOnlyList<CurrencyRealizedSummary> SummarizeByCurrency(IReadOnlyList<InvestmentTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        return transactions
            .Where(t => t.IsActive)
            .GroupBy(t => t.CurrencyCode.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Key.Equals("TRY", StringComparison.OrdinalIgnoreCase))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var items = group.ToList();
                var tradePl = items.Where(t => t.TransactionType == InvestmentTransactionType.Sell).Sum(t => t.RealizedProfitLoss);
                var dividends = items.Where(t => t.TransactionType == InvestmentTransactionType.Dividend).Sum(t => t.TotalAmount);
                return new CurrencyRealizedSummary(
                    group.Key,
                    tradePl,
                    dividends,
                    items.Count,
                    items.Count(t => t.TransactionType == InvestmentTransactionType.Buy),
                    items.Count(t => t.TransactionType == InvestmentTransactionType.Sell),
                    items.Count(t => t.TransactionType == InvestmentTransactionType.Dividend));
            })
            .ToList();
    }

    internal static bool CanCancel(InvestmentTransaction transaction, IReadOnlyList<InvestmentTransaction> allTransactions)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(allTransactions);
        if (transaction.IsCancelled)
            return false;
        if (transaction.TransactionType == InvestmentTransactionType.Dividend)
            return true;

        return !allTransactions.Any(other =>
            other.IsActive
            && other.HoldingId == transaction.HoldingId
            && other.TransactionType is InvestmentTransactionType.Buy or InvestmentTransactionType.Sell
            && other.Id > transaction.Id);
    }
}
