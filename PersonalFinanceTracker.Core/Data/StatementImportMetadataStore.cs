using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Persists non-PII PDF statement import metadata (fingerprint, note, installment tag,
/// original FX note, refund flag) in a lazy side table without changing PRAGMA user_version.
/// </summary>
internal sealed class StatementImportMetadataStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    internal StatementImportMetadataStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    internal HashSet<string> LoadFingerprints()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_database.PathName))
            return set;

        using var conn = _database.OpenReadOnly();
        if (!TableExists(conn, "StatementImportRecords"))
            return set;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Fingerprint FROM StatementImportRecords WHERE WorkspaceId = $workspaceId;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var fp = reader.GetString(0);
            if (!string.IsNullOrWhiteSpace(fp))
                set.Add(fp);
        }

        return set;
    }

    internal IReadOnlyDictionary<int, StatementImportMetadataRecord> LoadAllByTransactionId()
    {
        var dict = new Dictionary<int, StatementImportMetadataRecord>();
        if (!File.Exists(_database.PathName))
            return dict;

        using var conn = _database.OpenReadOnly();
        if (!TableExists(conn, "StatementImportRecords"))
            return dict;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, WorkspaceId, TransactionId, Fingerprint, Note, InstallmentTag, OriginalCurrencyNote, IsRefund, SourceAccountLabel, ImportedAtUtc
            FROM StatementImportRecords
            WHERE WorkspaceId = $workspaceId;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var record = new StatementImportMetadataRecord(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                reader.GetInt32(7) != 0,
                reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                DateTime.TryParse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                    ? dt.ToUniversalTime()
                    : DateTime.UtcNow);
            dict[record.TransactionId] = record;
        }

        return dict;
    }

    internal void AddBatch(IEnumerable<(int TransactionId, string Fingerprint, string Note, string InstallmentTag, string OriginalCurrencyNote, bool IsRefund, string SourceAccountLabel)> entries)
    {
        var list = entries.ToList();
        if (list.Count == 0)
            return;

        using var conn = _database.OpenReadWrite();
        using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            EnsureTable(conn, tx);
            var nowUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            foreach (var item in list)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR REPLACE INTO StatementImportRecords
                        (WorkspaceId, TransactionId, Fingerprint, Note, InstallmentTag, OriginalCurrencyNote, IsRefund, SourceAccountLabel, ImportedAtUtc)
                    VALUES
                        ($workspaceId, $txId, $fp, $note, $instTag, $fxNote, $isRefund, $sourceLabel, $importedAt);
                    """;
                cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
                cmd.Parameters.AddWithValue("$txId", item.TransactionId);
                cmd.Parameters.AddWithValue("$fp", item.Fingerprint);
                cmd.Parameters.AddWithValue("$note", item.Note ?? string.Empty);
                cmd.Parameters.AddWithValue("$instTag", item.InstallmentTag ?? string.Empty);
                cmd.Parameters.AddWithValue("$fxNote", item.OriginalCurrencyNote ?? string.Empty);
                cmd.Parameters.AddWithValue("$isRefund", item.IsRefund ? 1 : 0);
                cmd.Parameters.AddWithValue("$sourceLabel", SanitizeSourceLabel(item.SourceAccountLabel));
                cmd.Parameters.AddWithValue("$importedAt", nowUtc);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void DeleteForTransaction(int transactionId)
    {
        if (transactionId <= 0 || !File.Exists(_database.PathName))
            return;

        using var conn = _database.OpenReadWrite();
        if (!TableExists(conn, "StatementImportRecords"))
            return;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM StatementImportRecords WHERE WorkspaceId = $workspaceId AND TransactionId = $txId;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$txId", transactionId);
        cmd.ExecuteNonQuery();
    }

    private static string SanitizeSourceLabel(string? raw)
    {
        var clean = StatementTextNormalizer.StripPotentialPii(raw);
        if (clean.Length > 48) clean = clean[..48];
        return clean;
    }

    internal static void EnsureTable(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS StatementImportRecords (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                TransactionId INTEGER NOT NULL,
                Fingerprint TEXT NOT NULL,
                Note TEXT NOT NULL DEFAULT '',
                InstallmentTag TEXT NOT NULL DEFAULT '',
                OriginalCurrencyNote TEXT NOT NULL DEFAULT '',
                IsRefund INTEGER NOT NULL DEFAULT 0,
                SourceAccountLabel TEXT NOT NULL DEFAULT '',
                ImportedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_StatementImportRecords_Workspace_Fp
                ON StatementImportRecords (WorkspaceId, Fingerprint);
            CREATE INDEX IF NOT EXISTS IX_StatementImportRecords_Workspace_Tx
                ON StatementImportRecords (WorkspaceId, TransactionId);
            """;
        cmd.ExecuteNonQuery();
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }
}
