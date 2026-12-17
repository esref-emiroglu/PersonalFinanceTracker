namespace PersonalFinanceTracker.Core;

internal sealed record CategoryRule(
    int Id,
    int WorkspaceId,
    string Keyword,
    string Category,
    string? TransactionType,
    int Priority,
    DateTime CreatedAt,
    string? AutoTag = null);

internal sealed record CategoryRuleInput(
    string Keyword,
    string Category,
    string? TransactionType = null,
    int Priority = 100,
    string? AutoTag = null);

internal sealed record CsvParsedTable(
    char Delimiter,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows);

internal sealed record CsvColumnMapping(
    int DateColumn,
    int DescriptionColumn,
    int AmountColumn,
    int? TypeColumn = null,
    int? CategoryColumn = null,
    int? DebitColumn = null,
    int? CreditColumn = null,
    int? CurrencyColumn = null);

internal enum ImportRowStatus
{
    Ready,
    Duplicate,
    Invalid
}

internal sealed record TransactionImportRow(
    int LineNumber,
    DateTime? Date,
    string Type,
    string Description,
    decimal Amount,
    string Category,
    ImportRowStatus Status,
    string? Reason,
    bool SelectedByDefault,
    string? MatchedRuleKeyword = null,
    string CurrencyCode = "TRY",
    string? DuplicateHash = null,
    string? SuggestedTag = null);

internal sealed record TransactionImportPreview(
    IReadOnlyList<TransactionImportRow> Rows,
    int ReadyCount,
    int DuplicateCount,
    int InvalidCount);

internal sealed record SmartCsvAnalysisResult(
    CsvParsedTable Table,
    CsvColumnMapping AppliedMapping,
    TransactionImportPreview Preview,
    string DetectedNumberFormat);
