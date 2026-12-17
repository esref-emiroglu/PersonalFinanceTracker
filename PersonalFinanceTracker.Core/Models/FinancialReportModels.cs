using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal sealed record MonthlyFinancialReport(DateTime Month, decimal Income, decimal Expense);
internal sealed record CategoryFinancialReport(string Category, decimal Expense, decimal Percentage, int TransactionCount)
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    public string ExpenseDisplay => Expense.ToString("N2", Turkish) + " TL";
    public string PercentageDisplay => Percentage.ToString("N1", Turkish) + "%";
}
internal sealed record FinancialReportResult(
    DateTime StartDate,
    DateTime EndDate,
    decimal Income,
    decimal Expense,
    decimal NetCashFlow,
    int TransactionCount,
    decimal AverageTransactionAmount,
    IReadOnlyList<MonthlyFinancialReport> Monthly,
    IReadOnlyList<CategoryFinancialReport> Categories)
{
    public bool HasTransactions => TransactionCount > 0;
}
