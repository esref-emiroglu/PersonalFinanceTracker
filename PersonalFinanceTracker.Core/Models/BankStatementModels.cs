namespace PersonalFinanceTracker.Core;

internal enum StatementRowKind
{
    Expense,
    Refund,
    CardPayment,
    SummaryIgnored
}

internal enum RefundImportMode
{
    AsIncome,
    AsRefundTagged
}

internal sealed record PdfTextWord(
    string Text,
    double Left,
    double Right,
    double Bottom,
    double Top,
    int PageNumber)
{
    public double CenterY => (Bottom + Top) * 0.5d;
    public double CenterX => (Left + Right) * 0.5d;
}

internal sealed record BankStatementLineItem(
    DateTime Date,
    string Description,
    string NormalizedDescription,
    decimal SignedAmount,
    decimal AbsoluteAmount,
    StatementRowKind Kind,
    string SuggestedCategory,
    string InstallmentTag,
    decimal? InstallmentTotalAmount,
    string ForeignCurrencyNote,
    string Note,
    string Fingerprint,
    bool IsDuplicate,
    bool SelectedByDefault,
    int PageNumber);

internal sealed record BankStatementParseResult(
    string ParserName,
    DateTime? PeriodStart,
    DateTime? PeriodEnd,
    decimal? StatementTotalDebt,
    decimal? PreviousStatementBalance,
    decimal? MonthlyInstallmentDebtTotal,
    decimal? RemainingInstallmentDebtTotal,
    decimal ParsedNetTotal,
    decimal CardPaymentsTotal,
    decimal? ReconciliationDifference,
    bool IsReconciled,
    string MaskedCardLast4,
    IReadOnlyList<BankStatementLineItem> Items,
    int SkippedSummaryCount,
    int TotalPageCount,
    int ParsedPageCount,
    IReadOnlyList<string> Warnings);

internal sealed record BankStatementImportSelection(
    DateTime Date,
    string Description,
    decimal Amount,
    string Category,
    StatementRowKind Kind,
    string Note,
    string InstallmentTag,
    string ForeignCurrencyNote,
    string Fingerprint);

internal sealed record BankStatementImportResult(
    int ImportedCount,
    int SkippedDuplicateCount,
    IReadOnlyList<int> InsertedTransactionIds);

internal sealed record StatementImportMetadataRecord(
    int Id,
    int WorkspaceId,
    int TransactionId,
    string Fingerprint,
    string Note,
    string InstallmentTag,
    string OriginalCurrencyNote,
    bool IsRefund,
    string SourceAccountLabel,
    DateTime ImportedAtUtc);

internal sealed class PdfPasswordRequiredException : Exception
{
    public PdfPasswordRequiredException(string message, bool isWrongPassword = false, Exception? innerException = null)
        : base(message, innerException)
    {
        IsWrongPassword = isWrongPassword;
    }

    public bool IsWrongPassword { get; }
}
