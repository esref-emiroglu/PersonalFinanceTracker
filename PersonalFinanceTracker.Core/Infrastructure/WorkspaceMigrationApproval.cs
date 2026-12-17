using System.IO;

namespace PersonalFinanceTracker.Core;

/// <summary>Short-lived authorization bound to one exact SQLite path and an explicit typed confirmation.</summary>
internal sealed class WorkspaceMigrationApproval
{
    private WorkspaceMigrationApproval(string databasePath) => DatabasePath = databasePath;

    internal string DatabasePath { get; }

    internal static WorkspaceMigrationApproval Create(string databasePath, string? typedConfirmation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var expected = $"MIGRATE {fullPath}";
        if (!string.Equals(typedConfirmation?.Trim(), expected, StringComparison.Ordinal))
            throw new InvalidOperationException("Geçiş onayı verilmedi. İstenen tam ifadeyi yazmadığınız için veritabanı değiştirilmedi.");
        return new WorkspaceMigrationApproval(fullPath);
    }
}
