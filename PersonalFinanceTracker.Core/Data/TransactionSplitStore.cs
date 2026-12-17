using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record TransactionSplitItem(
    int Id,
    int WorkspaceId,
    int TransactionId,
    string Category,
    decimal Amount,
    string Notes,
    int SortOrder);

internal sealed record TransactionSplitInput(
    string Category,
    decimal Amount,
    string Notes = "");

internal sealed record ExpandedTransactionSlice(
    int TransactionId,
    string Category,
    decimal Amount,
    DateTime Date,
    string Description);

/// <summary>
/// Manages split-category allocations for single transactions in the lazy TransactionSplits sidecar table
/// without altering PRAGMA user_version.
/// </summary>
internal sealed class TransactionSplitStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    internal TransactionSplitStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    internal IReadOnlyList<TransactionSplitItem> LoadForTransaction(int transactionId)
    {
        if (transactionId <= 0 || !File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TransactionSplits"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, WorkspaceId, TransactionId, Category, Amount, Notes, SortOrder
            FROM TransactionSplits
            WHERE WorkspaceId = $workspaceId AND TransactionId = $txId
            ORDER BY SortOrder ASC, Id ASC;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$txId", transactionId);

        var items = new List<TransactionSplitItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            items.Add(ReadItem(reader));
        return items;
    }

    internal Dictionary<int, IReadOnlyList<TransactionSplitItem>> LoadAllByTransaction()
    {
        var result = new Dictionary<int, IReadOnlyList<TransactionSplitItem>>();
        if (!File.Exists(_database.PathName))
            return result;

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TransactionSplits"))
            return result;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, WorkspaceId, TransactionId, Category, Amount, Notes, SortOrder
            FROM TransactionSplits
            WHERE WorkspaceId = $workspaceId
            ORDER BY TransactionId ASC, SortOrder ASC, Id ASC;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var grouped = new Dictionary<int, List<TransactionSplitItem>>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var item = ReadItem(reader);
            if (!grouped.TryGetValue(item.TransactionId, out var list))
            {
                list = [];
                grouped[item.TransactionId] = list;
            }
            list.Add(item);
        }

        foreach (var pair in grouped)
            result[pair.Key] = pair.Value;
        return result;
    }

    internal void SetSplits(int transactionId, IReadOnlyList<TransactionSplitInput> splits)
    {
        if (transactionId <= 0) throw new ArgumentOutOfRangeException(nameof(transactionId));
        ArgumentNullException.ThrowIfNull(splits);

        decimal parentAmount;
        using (var read = _database.OpenReadOnly())
        {
            using var txCmd = read.CreateCommand();
            txCmd.CommandText = _database.SupportsWorkspaceSchema()
                ? "SELECT Amount FROM Transactions WHERE Id = $id AND WorkspaceId = $workspaceId LIMIT 1;"
                : "SELECT Amount FROM Transactions WHERE Id = $id LIMIT 1;";
            txCmd.Parameters.AddWithValue("$id", transactionId);
            if (_database.SupportsWorkspaceSchema())
                txCmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
            var raw = txCmd.ExecuteScalar() as string
                ?? throw new InvalidOperationException("Bölünecek işlem veritabanında bulunamadı.");
            parentAmount = Math.Round(decimal.Parse(raw, CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
        }

        var normalized = new List<TransactionSplitInput>(splits.Count);
        foreach (var split in splits)
        {
            if (string.IsNullOrWhiteSpace(split.Category))
                throw new ArgumentException("Bölünmüş satır kategorisi boş olamaz.", nameof(splits));
            var amt = Math.Round(split.Amount, 2, MidpointRounding.AwayFromZero);
            if (amt <= 0m)
                throw new ArgumentOutOfRangeException(nameof(splits), "Bölünmüş satır tutarı sıfırdan büyük olmalıdır.");
            normalized.Add(new TransactionSplitInput(split.Category.Trim(), amt, split.Notes?.Trim() ?? string.Empty));
        }

        if (normalized.Count > 0)
        {
            var sum = Math.Round(normalized.Sum(s => s.Amount), 2, MidpointRounding.AwayFromZero);
            if (sum != parentAmount)
            {
                throw new ArgumentException(
                    $"Bölünmüş kategori tutarlarının toplamı ({sum:N2}) ana işlem tutarına ({parentAmount:N2}) tam eşit olmalıdır.",
                    nameof(splits));
            }
        }

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        EnsureTable(connection);
        using var dbTx = connection.BeginTransaction(deferred: false);
        try
        {
            using (var del = connection.CreateCommand())
            {
                del.Transaction = dbTx;
                del.CommandText = "DELETE FROM TransactionSplits WHERE WorkspaceId = $workspaceId AND TransactionId = $txId;";
                del.Parameters.AddWithValue("$workspaceId", _workspaceId);
                del.Parameters.AddWithValue("$txId", transactionId);
                del.ExecuteNonQuery();
            }

            for (var i = 0; i < normalized.Count; i++)
            {
                var item = normalized[i];
                using var ins = connection.CreateCommand();
                ins.Transaction = dbTx;
                ins.CommandText = """
                    INSERT INTO TransactionSplits
                    (WorkspaceId, TransactionId, Category, Amount, Notes, SortOrder)
                    VALUES
                    ($workspaceId, $txId, $category, $amount, $notes, $sortOrder);
                    """;
                ins.Parameters.AddWithValue("$workspaceId", _workspaceId);
                ins.Parameters.AddWithValue("$txId", transactionId);
                ins.Parameters.AddWithValue("$category", item.Category);
                ins.Parameters.AddWithValue("$amount", item.Amount.ToString("0.00", CultureInfo.InvariantCulture));
                ins.Parameters.AddWithValue("$notes", item.Notes);
                ins.Parameters.AddWithValue("$sortOrder", i);
                ins.ExecuteNonQuery();
            }

            dbTx.Commit();
        }
        catch
        {
            try { dbTx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void DeleteSplitsForTransaction(int transactionId)
    {
        if (transactionId <= 0 || !File.Exists(_database.PathName))
            return;

        using var connection = _database.OpenReadWrite();
        if (!TableExists(connection, "TransactionSplits"))
            return;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM TransactionSplits WHERE WorkspaceId = $workspaceId AND TransactionId = $txId;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$txId", transactionId);
        cmd.ExecuteNonQuery();
    }

    internal static IEnumerable<ExpandedTransactionSlice> ExpandForCategoryAnalytics(
        IEnumerable<FinanceTransaction> transactions,
        IReadOnlyDictionary<int, IReadOnlyList<TransactionSplitItem>>? splitsByTransaction)
    {
        foreach (var tx in transactions)
        {
            if (splitsByTransaction is not null
                && splitsByTransaction.TryGetValue(tx.Id, out var splits)
                && splits.Count > 0)
            {
                foreach (var split in splits)
                {
                    var cat = string.IsNullOrWhiteSpace(split.Category) ? "Kategorisiz" : split.Category.Trim();
                    yield return new ExpandedTransactionSlice(tx.Id, cat, split.Amount, tx.Date, tx.Description);
                }
            }
            else
            {
                var cat = string.IsNullOrWhiteSpace(tx.Category) ? "Kategorisiz" : tx.Category.Trim();
                yield return new ExpandedTransactionSlice(tx.Id, cat, tx.Amount, tx.Date, tx.Description);
            }
        }
    }

    private static TransactionSplitItem ReadItem(SqliteDataReader r) => new(
        r.GetInt32(0),
        r.GetInt32(1),
        r.GetInt32(2),
        r.GetString(3),
        decimal.Parse(r.GetString(4), CultureInfo.InvariantCulture),
        r.GetString(5),
        r.GetInt32(6));

    private static void EnsureTable(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS TransactionSplits (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL,
                TransactionId INTEGER NOT NULL,
                Category TEXT NOT NULL,
                Amount TEXT NOT NULL,
                Notes TEXT NOT NULL DEFAULT '',
                SortOrder INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS IX_TransactionSplits_WorkspaceTx
            ON TransactionSplits (WorkspaceId, TransactionId, SortOrder);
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
