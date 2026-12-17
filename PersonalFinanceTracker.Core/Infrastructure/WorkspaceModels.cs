namespace PersonalFinanceTracker.Core;

internal enum WorkspaceType
{
    Personal,
    Business
}

internal sealed record WorkspaceRecord(
    int Id,
    string Name,
    WorkspaceType Type,
    DateTime CreatedAt)
{
    public string TypeLabel => Type == WorkspaceType.Business ? "İşletme" : "Kişisel";
}

internal sealed record WorkspaceCatalog(
    bool IsWorkspaceFeatureEnabled,
    IReadOnlyList<WorkspaceRecord> Workspaces,
    string StatusMessage);

internal sealed record WorkspaceFinanceSnapshot(
    int TransactionCount,
    decimal IncomeTotal,
    decimal ExpenseTotal,
    int BudgetCount,
    decimal BudgetLimitTotal,
    int SavingsGoalCount,
    decimal SavingsTargetTotal,
    decimal SavingsSavedTotal);

internal sealed record WorkspaceMigrationResult(
    int VersionBefore,
    int VersionAfter,
    int DefaultWorkspaceId,
    string? VerifiedBackupPath,
    WorkspaceFinanceSnapshot Before,
    WorkspaceFinanceSnapshot After,
    bool WasAlreadyCurrent);
