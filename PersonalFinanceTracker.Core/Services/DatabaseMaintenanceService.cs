using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record TableRowCount(string TableName, long RowCount);

internal sealed record DatabaseHealthReport(
    string DatabasePath,
    long FileSizeBytes,
    long PageCount,
    long PageSizeBytes,
    long FreelistPageCount,
    double FragmentationPercent,
    string IntegrityStatus,
    bool IsHealthy,
    int ExistingRecommendedIndexCount,
    int MissingRecommendedIndexCount,
    int OrphanSplitRows,
    int OrphanTagRows,
    int OrphanAttachmentRows,
    int OrphanDebtPaymentRows,
    int OrphanAttachmentFiles,
    IReadOnlyList<TableRowCount> TableCounts)
{
    internal int TotalOrphanItems =>
        OrphanSplitRows + OrphanTagRows + OrphanAttachmentRows + OrphanDebtPaymentRows + OrphanAttachmentFiles;
}

internal sealed record DatabaseOptimizationResult(
    string PreMaintenanceBackupPath,
    int CreatedIndexCount,
    int CleanedOrphanRows,
    int CleanedOrphanFiles,
    long SizeBeforeBytes,
    long SizeAfterBytes,
    string PostIntegrityStatus,
    DateTime CompletedAtUtc);

/// <summary>
/// Inspects SQLite database health, creates recommended performance indexes without changing PRAGMA user_version,
/// removes orphan rows/attachment files atomically after safety backup, and executes PRAGMA optimize + VACUUM.
/// </summary>
internal sealed class DatabaseMaintenanceService
{
    private readonly record struct IndexDefinition(string IndexName, string TableName, string CreateSql);

    private static readonly IndexDefinition[] RecommendedIndexes =
    [
        new("IX_Transactions_WorkspaceDate", "Transactions",
            "CREATE INDEX IF NOT EXISTS IX_Transactions_WorkspaceDate ON Transactions (WorkspaceId, TransactionDate DESC, Id DESC);"),
        new("IX_Transactions_WorkspaceTypeDate", "Transactions",
            "CREATE INDEX IF NOT EXISTS IX_Transactions_WorkspaceTypeDate ON Transactions (WorkspaceId, Type, TransactionDate);"),
        new("IX_Transactions_WorkspaceCategory", "Transactions",
            "CREATE INDEX IF NOT EXISTS IX_Transactions_WorkspaceCategory ON Transactions (WorkspaceId, Category);"),
        new("IX_TransactionSplits_TxId", "TransactionSplits",
            "CREATE INDEX IF NOT EXISTS IX_TransactionSplits_TxId ON TransactionSplits (TransactionId);"),
        new("IX_TransactionTags_WorkspaceTag", "TransactionTags",
            "CREATE INDEX IF NOT EXISTS IX_TransactionTags_WorkspaceTag ON TransactionTags (WorkspaceId, Tag);"),
        new("IX_TransactionAttachments_WorkspaceTx", "TransactionAttachments",
            "CREATE INDEX IF NOT EXISTS IX_TransactionAttachments_WorkspaceTx ON TransactionAttachments (WorkspaceId, TransactionId);"),
        new("IX_InstallmentSchedules_WorkspaceStatusDue", "InstallmentSchedules",
            "CREATE INDEX IF NOT EXISTS IX_InstallmentSchedules_WorkspaceStatusDue ON InstallmentSchedules (WorkspaceId, Status, DueDate);"),
        new("IX_Loans_WorkspaceClosedFirstPay", "Loans",
            "CREATE INDEX IF NOT EXISTS IX_Loans_WorkspaceClosedFirstPay ON Loans (WorkspaceId, IsClosed, FirstPaymentDate);"),
        new("IX_PersonalDebts_WorkspaceSettledDue", "PersonalDebts",
            "CREATE INDEX IF NOT EXISTS IX_PersonalDebts_WorkspaceSettledDue ON PersonalDebts (WorkspaceId, IsSettled, DueDate);"),
        new("IX_PortfolioSnapshots_WorkspaceDate", "PortfolioSnapshots",
            "CREATE INDEX IF NOT EXISTS IX_PortfolioSnapshots_WorkspaceDate ON PortfolioSnapshots (WorkspaceId, SnapshotDate);"),
        new("IX_MarketPriceHistory_Lookup", "MarketPriceHistory",
            "CREATE INDEX IF NOT EXISTS IX_MarketPriceHistory_Lookup ON MarketPriceHistory (Symbol, AssetType, CurrencyCode, PriceDate DESC);"),
        new("IX_MarketQuoteCache_Updated", "MarketQuoteCache",
            "CREATE INDEX IF NOT EXISTS IX_MarketQuoteCache_Updated ON MarketQuoteCache (LastUpdatedUtc DESC);"),
        new("IX_MarketWatchlist_Workspace", "MarketWatchlist",
            "CREATE INDEX IF NOT EXISTS IX_MarketWatchlist_Workspace ON MarketWatchlist (WorkspaceId, Id ASC);")
    ];

    private readonly FinanceDatabase _database;
    private readonly BackupRestoreService _backupRestoreService;

    internal DatabaseMaintenanceService(FinanceDatabase database, BackupRestoreService? backupRestoreService = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _backupRestoreService = backupRestoreService ?? new BackupRestoreService(database);
    }

    internal DatabaseHealthReport InspectHealth()
    {
        if (!File.Exists(_database.PathName))
        {
            return new DatabaseHealthReport(
                _database.PathName,
                0L, 0L, 0L, 0L, 0d,
                "missing",
                false,
                0, 0, 0, 0, 0, 0, 0,
                []);
        }

        var fileSize = new FileInfo(_database.PathName).Length;
        using var conn = _database.OpenReadOnly();

        var pageCount = ExecuteInt64Pragma(conn, "PRAGMA page_count;");
        var pageSize = ExecuteInt64Pragma(conn, "PRAGMA page_size;");
        var freelistCount = ExecuteInt64Pragma(conn, "PRAGMA freelist_count;");
        var fragPercent = pageCount > 0 ? Math.Round((double)freelistCount / pageCount * 100d, 2) : 0d;

        var integrity = ExecuteScalarString(conn, "PRAGMA integrity_check;") ?? "unknown";
        var isHealthy = string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase);

        var existingTables = LoadUserTables(conn);
        var tableCounts = new List<TableRowCount>(existingTables.Count);
        foreach (var table in existingTables)
        {
            tableCounts.Add(new TableRowCount(table, CountTableRows(conn, table)));
        }

        var existingIndexes = LoadUserIndexes(conn);
        var existingRecCount = 0;
        var missingRecCount = 0;
        var supportsWorkspace = TableHasColumn(conn, "Transactions", "WorkspaceId");

        foreach (var idx in RecommendedIndexes)
        {
            if (!existingTables.Contains(idx.TableName))
                continue;
            if (idx.TableName == "Transactions" && !supportsWorkspace && idx.CreateSql.Contains("WorkspaceId", StringComparison.Ordinal))
                continue;

            if (existingIndexes.Contains(idx.IndexName))
                existingRecCount++;
            else
                missingRecCount++;
        }

        var orphanSplits = existingTables.Contains("TransactionSplits") && existingTables.Contains("Transactions")
            ? CountQuery(conn, "SELECT COUNT(*) FROM TransactionSplits WHERE TransactionId NOT IN (SELECT Id FROM Transactions);")
            : 0;
        var orphanTags = existingTables.Contains("TransactionTags") && existingTables.Contains("Transactions")
            ? CountQuery(conn, "SELECT COUNT(*) FROM TransactionTags WHERE TransactionId NOT IN (SELECT Id FROM Transactions);")
            : 0;
        var orphanAttachments = existingTables.Contains("TransactionAttachments") && existingTables.Contains("Transactions")
            ? CountQuery(conn, "SELECT COUNT(*) FROM TransactionAttachments WHERE TransactionId NOT IN (SELECT Id FROM Transactions);")
            : 0;
        var orphanDebtPayments = existingTables.Contains("PersonalDebtPayments") && existingTables.Contains("PersonalDebts")
            ? CountQuery(conn, "SELECT COUNT(*) FROM PersonalDebtPayments WHERE DebtId NOT IN (SELECT Id FROM PersonalDebts);")
            : 0;

        var orphanFiles = FindOrphanAttachmentFiles(conn, existingTables.Contains("TransactionAttachments")).Count;

        return new DatabaseHealthReport(
            _database.PathName,
            fileSize,
            pageCount,
            pageSize,
            freelistCount,
            fragPercent,
            integrity,
            isHealthy,
            existingRecCount,
            missingRecCount,
            orphanSplits,
            orphanTags,
            orphanAttachments,
            orphanDebtPayments,
            orphanFiles,
            tableCounts.OrderByDescending(t => t.RowCount).ThenBy(t => t.TableName, StringComparer.OrdinalIgnoreCase).ToList());
    }

    internal int EnsureRecommendedIndexes()
    {
        if (!File.Exists(_database.PathName))
            return 0;

        using var conn = _database.OpenReadWrite();
        var existingTables = LoadUserTables(conn);
        var existingIndexes = LoadUserIndexes(conn);
        var supportsWorkspace = TableHasColumn(conn, "Transactions", "WorkspaceId");
        var created = 0;

        foreach (var idx in RecommendedIndexes)
        {
            if (!existingTables.Contains(idx.TableName))
                continue;
            if (idx.TableName == "Transactions" && !supportsWorkspace && idx.CreateSql.Contains("WorkspaceId", StringComparison.Ordinal))
                continue;
            if (existingIndexes.Contains(idx.IndexName))
                continue;

            using var cmd = conn.CreateCommand();
            cmd.CommandText = idx.CreateSql;
            cmd.ExecuteNonQuery();
            created++;
        }

        return created;
    }

    internal Task<DatabaseOptimizationResult> OptimizeAndCleanAsync(CancellationToken cancellationToken = default)
        => Task.Run(OptimizeAndClean, cancellationToken);

    internal DatabaseOptimizationResult OptimizeAndClean()
    {
        if (!File.Exists(_database.PathName))
            throw new FileNotFoundException("Optimize edilecek veritabanı bulunamadı.", _database.PathName);

        var sizeBefore = new FileInfo(_database.PathName).Length;
        var safetyBackup = _backupRestoreService.CreateManualBackup();

        var createdIndexes = EnsureRecommendedIndexes();
        var cleanedRows = 0;
        List<string> orphanFilesToDelete;

        using (var conn = _database.OpenReadWrite())
        {
            var existingTables = LoadUserTables(conn);
            using var dbTx = conn.BeginTransaction(deferred: false);
            try
            {
                if (existingTables.Contains("TransactionSplits") && existingTables.Contains("Transactions"))
                {
                    cleanedRows += DeleteNonQuery(conn, dbTx,
                        "DELETE FROM TransactionSplits WHERE TransactionId NOT IN (SELECT Id FROM Transactions);");
                }
                if (existingTables.Contains("TransactionTags") && existingTables.Contains("Transactions"))
                {
                    cleanedRows += DeleteNonQuery(conn, dbTx,
                        "DELETE FROM TransactionTags WHERE TransactionId NOT IN (SELECT Id FROM Transactions);");
                }
                if (existingTables.Contains("TransactionAttachments") && existingTables.Contains("Transactions"))
                {
                    cleanedRows += DeleteNonQuery(conn, dbTx,
                        "DELETE FROM TransactionAttachments WHERE TransactionId NOT IN (SELECT Id FROM Transactions);");
                }
                if (existingTables.Contains("PersonalDebtPayments") && existingTables.Contains("PersonalDebts"))
                {
                    cleanedRows += DeleteNonQuery(conn, dbTx,
                        "DELETE FROM PersonalDebtPayments WHERE DebtId NOT IN (SELECT Id FROM PersonalDebts);");
                }

                dbTx.Commit();
            }
            catch
            {
                try { dbTx.Rollback(); } catch (SqliteException) { }
                throw;
            }

            orphanFilesToDelete = FindOrphanAttachmentFiles(conn, existingTables.Contains("TransactionAttachments"));
        }

        var cleanedFiles = 0;
        var attachmentHelper = new AttachmentService(_database, WorkspaceSchemaMigrator.DefaultWorkspaceId);
        foreach (var fileName in orphanFilesToDelete)
        {
            try
            {
                var safePath = attachmentHelper.ResolveAttachmentPath(fileName);
                if (File.Exists(safePath))
                {
                    File.Delete(safePath);
                    cleanedFiles++;
                }
            }
            catch (IOException)
            {
                // Ignore transient file locks during cleanup
            }
        }

        string postIntegrity;
        SqliteConnection.ClearAllPools();
        using (var vacuumConn = _database.OpenReadWrite())
        {
            using (var opt = vacuumConn.CreateCommand())
            {
                opt.CommandText = "PRAGMA optimize;";
                opt.ExecuteNonQuery();
            }

            using (var vac = vacuumConn.CreateCommand())
            {
                vac.CommandText = "VACUUM;";
                vac.ExecuteNonQuery();
            }

            postIntegrity = ExecuteScalarString(vacuumConn, "PRAGMA integrity_check;") ?? "unknown";
        }

        SqliteConnection.ClearAllPools();
        var sizeAfter = File.Exists(_database.PathName) ? new FileInfo(_database.PathName).Length : sizeBefore;

        return new DatabaseOptimizationResult(
            safetyBackup.FullPath,
            createdIndexes,
            cleanedRows,
            cleanedFiles,
            sizeBefore,
            sizeAfter,
            postIntegrity,
            DateTime.UtcNow);
    }

    private List<string> FindOrphanAttachmentFiles(SqliteConnection conn, bool hasAttachmentsTable)
    {
        var attachmentsDir = Path.Combine(Path.GetDirectoryName(_database.PathName)!, "Attachments");
        if (!Directory.Exists(attachmentsDir))
            return [];

        var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (hasAttachmentsTable)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT StoredFileName FROM TransactionAttachments;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                knownNames.Add(reader.GetString(0).Trim());
        }

        var orphans = new List<string>();
        foreach (var fullPath in Directory.EnumerateFiles(attachmentsDir, "*", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(fullPath);
            if (!AttachmentService.IsSupportedExtension(fileName))
                continue;
            if (!knownNames.Contains(fileName))
                orphans.Add(fileName);
        }

        return orphans;
    }

    private static HashSet<string> LoadUserTables(SqliteConnection conn)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            set.Add(reader.GetString(0));
        return set;
    }

    private static HashSet<string> LoadUserIndexes(SqliteConnection conn)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='index' AND name NOT LIKE 'sqlite_%';";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            set.Add(reader.GetString(0));
        return set;
    }

    private static bool TableHasColumn(SqliteConnection conn, string tableName, string columnName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"", StringComparison.Ordinal)}\");";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static long CountTableRows(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{tableName.Replace("\"", "\"\"", StringComparison.Ordinal)}\";";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static int CountQuery(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static int DeleteNonQuery(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }

    private static long ExecuteInt64Pragma(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string? ExecuteScalarString(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
