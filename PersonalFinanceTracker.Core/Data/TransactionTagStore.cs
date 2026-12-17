using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record TagCostSummary(
    string Tag,
    int TransactionCount,
    decimal ExpenseTotal,
    decimal IncomeTotal,
    decimal NetTotal);

/// <summary>
/// Persists cross-category freeform hashtags (#etiket) per transaction in lazy sidecar table TransactionTags
/// without altering PRAGMA user_version.
/// </summary>
internal sealed class TransactionTagStore
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    internal TransactionTagStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    internal static string NormalizeTag(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Etiket boş olamaz.", nameof(raw));

        var trimmed = raw.Trim().TrimStart('#');
        if (trimmed.Length == 0)
            throw new ArgumentException("Geçerli bir etiket adı girin.", nameof(raw));

        var lower = trimmed.ToLower(Tr);
        var sb = new StringBuilder(lower.Length);
        var prevDash = false;
        foreach (var ch in lower)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(ch);
                prevDash = false;
            }
            else if (ch is '-' or ' ' or '.' or '/')
            {
                if (sb.Length > 0 && !prevDash)
                {
                    sb.Append('-');
                    prevDash = true;
                }
            }
        }

        var cleaned = sb.ToString().Trim('-');
        if (cleaned.Length == 0)
            throw new ArgumentException($"Geçersiz etiket biçimi: '{raw}'.", nameof(raw));
        if (cleaned.Length > 40)
            cleaned = cleaned[..40].TrimEnd('-');

        return "#" + cleaned;
    }

    internal static IReadOnlyList<string> ParseTagInput(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return [];

        var tokens = rawInput.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var token in tokens)
        {
            var t = token.Trim().TrimStart('#');
            if (t.Length == 0) continue;
            var normalized = NormalizeTag(token);
            if (seen.Add(normalized))
                result.Add(normalized);
        }

        return result;
    }

    internal IReadOnlyList<string> LoadTagsForTransaction(int transactionId)
    {
        if (transactionId <= 0 || !File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TransactionTags"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Tag FROM TransactionTags WHERE WorkspaceId = $workspaceId AND TransactionId = $txId ORDER BY Tag COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$txId", transactionId);

        var tags = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            tags.Add(reader.GetString(0));
        return tags;
    }

    internal Dictionary<int, IReadOnlyList<string>> LoadAllTagsByTransaction()
    {
        var map = new Dictionary<int, List<string>>();
        if (!File.Exists(_database.PathName))
            return new Dictionary<int, IReadOnlyList<string>>();

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TransactionTags"))
            return new Dictionary<int, IReadOnlyList<string>>();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT TransactionId, Tag FROM TransactionTags WHERE WorkspaceId = $workspaceId ORDER BY TransactionId, Tag COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var txId = reader.GetInt32(0);
            var tag = reader.GetString(1);
            if (!map.TryGetValue(txId, out var list))
            {
                list = new List<string>();
                map[txId] = list;
            }
            list.Add(tag);
        }

        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value);
    }

    internal IReadOnlyList<string> LoadDistinctTags()
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TransactionTags"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT Tag FROM TransactionTags WHERE WorkspaceId = $workspaceId ORDER BY Tag COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var tags = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            tags.Add(reader.GetString(0));
        return tags;
    }

    internal void SetTagsForTransaction(int transactionId, IEnumerable<string> tags)
    {
        if (transactionId <= 0) throw new ArgumentOutOfRangeException(nameof(transactionId));
        ArgumentNullException.ThrowIfNull(tags);
        EnsureWorkspaceAndTransactionExist(transactionId);

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var tag = NormalizeTag(raw);
            if (seen.Add(tag))
                normalized.Add(tag);
        }

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, tx);

            using (var del = connection.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM TransactionTags WHERE WorkspaceId = $workspaceId AND TransactionId = $txId;";
                del.Parameters.AddWithValue("$workspaceId", _workspaceId);
                del.Parameters.AddWithValue("$txId", transactionId);
                del.ExecuteNonQuery();
            }

            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            foreach (var tag in normalized)
            {
                using var ins = connection.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO TransactionTags (WorkspaceId, TransactionId, Tag, CreatedAtUtc)
                    VALUES ($workspaceId, $txId, $tag, $now);
                    """;
                ins.Parameters.AddWithValue("$workspaceId", _workspaceId);
                ins.Parameters.AddWithValue("$txId", transactionId);
                ins.Parameters.AddWithValue("$tag", tag);
                ins.Parameters.AddWithValue("$now", now);
                ins.ExecuteNonQuery();
            }

            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal int BulkAddTags(IEnumerable<int> transactionIds, IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(transactionIds);
        ArgumentNullException.ThrowIfNull(tags);

        var ids = transactionIds.Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
            return 0;

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var tag = NormalizeTag(raw);
            if (seen.Add(tag))
                normalized.Add(tag);
        }

        if (normalized.Count == 0)
            throw new ArgumentException("Eklenecek en az bir geçerli etiket girin.", nameof(tags));

        EnsureWorkspaceAndTransactionsExist(ids);
        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, tx);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            using var ins = connection.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO TransactionTags (WorkspaceId, TransactionId, Tag, CreatedAtUtc)
                VALUES ($workspaceId, $txId, $tag, $now);
                """;
            ins.Parameters.AddWithValue("$workspaceId", _workspaceId);
            var pTxId = ins.Parameters.Add("$txId", SqliteType.Integer);
            var pTag = ins.Parameters.Add("$tag", SqliteType.Text);
            ins.Parameters.AddWithValue("$now", now);

            foreach (var transactionId in ids)
            {
                pTxId.Value = transactionId;
                foreach (var tag in normalized)
                {
                    pTag.Value = tag;
                    ins.ExecuteNonQuery();
                }
            }

            tx.Commit();
            return ids.Count;
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal int BulkAddTagMap(IReadOnlyDictionary<int, IReadOnlyList<string>> tagsByTransactionId)
    {
        ArgumentNullException.ThrowIfNull(tagsByTransactionId);
        if (tagsByTransactionId.Count == 0)
            return 0;

        var sanitized = new Dictionary<int, List<string>>();
        foreach (var (txId, rawTags) in tagsByTransactionId)
        {
            if (txId <= 0 || rawTags is null || rawTags.Count == 0)
                continue;
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in rawTags)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var norm = NormalizeTag(raw);
                if (seen.Add(norm))
                    list.Add(norm);
            }
            if (list.Count > 0)
                sanitized[txId] = list;
        }

        if (sanitized.Count == 0)
            return 0;

        var ids = sanitized.Keys.ToList();
        EnsureWorkspaceAndTransactionsExist(ids);
        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, tx);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            using var ins = connection.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO TransactionTags (WorkspaceId, TransactionId, Tag, CreatedAtUtc)
                VALUES ($workspaceId, $txId, $tag, $now);
                """;
            ins.Parameters.AddWithValue("$workspaceId", _workspaceId);
            var pTxId = ins.Parameters.Add("$txId", SqliteType.Integer);
            var pTag = ins.Parameters.Add("$tag", SqliteType.Text);
            ins.Parameters.AddWithValue("$now", now);

            foreach (var (txId, tags) in sanitized)
            {
                pTxId.Value = txId;
                foreach (var tag in tags)
                {
                    pTag.Value = tag;
                    ins.ExecuteNonQuery();
                }
            }

            tx.Commit();
            return sanitized.Count;
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private void EnsureWorkspaceAndTransactionsExist(IReadOnlyList<int> transactionIds)
    {
        if (transactionIds.Count == 0)
            return;

        using var conn = _database.OpenReadOnly();
        var scoped = _database.SupportsWorkspaceSchema();
        var foundIds = new HashSet<int>();

        const int chunkSize = 500;
        for (var offset = 0; offset < transactionIds.Count; offset += chunkSize)
        {
            var chunk = transactionIds.Skip(offset).Take(chunkSize).ToList();
            using var cmd = conn.CreateCommand();
            var paramNames = new List<string>(chunk.Count);
            for (var i = 0; i < chunk.Count; i++)
            {
                var pName = $"$id{i}";
                paramNames.Add(pName);
                cmd.Parameters.AddWithValue(pName, chunk[i]);
            }

            var inClause = string.Join(", ", paramNames);
            cmd.CommandText = scoped
                ? $"SELECT Id FROM Transactions WHERE WorkspaceId = $workspaceId AND Id IN ({inClause});"
                : $"SELECT Id FROM Transactions WHERE Id IN ({inClause});";
            if (scoped)
                cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                foundIds.Add(reader.GetInt32(0));
        }

        foreach (var id in transactionIds)
        {
            if (!foundIds.Contains(id))
                throw new InvalidOperationException($"Etiketlenecek işlem (#{id}) seçili çalışma alanında bulunamadı.");
        }
    }

    internal void DeleteTagsForTransaction(int transactionId)
    {
        if (transactionId <= 0 || !File.Exists(_database.PathName))
            return;

        using var read = _database.OpenReadOnly();
        if (!TableExists(read, "TransactionTags"))
            return;
        read.Close();

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            using var del = connection.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM TransactionTags WHERE WorkspaceId = $workspaceId AND TransactionId = $txId;";
            del.Parameters.AddWithValue("$workspaceId", _workspaceId);
            del.Parameters.AddWithValue("$txId", transactionId);
            del.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal IReadOnlyList<TagCostSummary> BuildTagCostSummaries(IReadOnlyList<FinanceTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        if (transactions.Count == 0)
            return [];

        var tagsByTx = LoadAllTagsByTransaction();
        if (tagsByTx.Count == 0)
            return [];

        var acc = new Dictionary<string, (int Count, decimal Expense, decimal Income)>(StringComparer.OrdinalIgnoreCase);
        foreach (var tx in transactions)
        {
            if (!tagsByTx.TryGetValue(tx.Id, out var tags) || tags.Count == 0)
                continue;

            foreach (var tag in tags)
            {
                acc.TryGetValue(tag, out var cur);
                var isIncome = string.Equals(tx.Type, "Gelir", StringComparison.OrdinalIgnoreCase);
                acc[tag] = (
                    cur.Count + 1,
                    cur.Expense + (isIncome ? 0m : tx.Amount),
                    cur.Income + (isIncome ? tx.Amount : 0m));
            }
        }

        return acc
            .Select(kv => new TagCostSummary(
                kv.Key,
                kv.Value.Count,
                Math.Round(kv.Value.Expense, 2),
                Math.Round(kv.Value.Income, 2),
                Math.Round(kv.Value.Income - kv.Value.Expense, 2)))
            .OrderByDescending(s => s.ExpenseTotal)
            .ThenByDescending(s => s.TransactionCount)
            .ThenBy(s => s.Tag, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void EnsureWorkspaceAndTransactionExist(int transactionId)
    {
        using var conn = _database.OpenReadOnly();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = _database.SupportsWorkspaceSchema()
            ? "SELECT 1 FROM Transactions WHERE Id = $txId AND WorkspaceId = $workspaceId LIMIT 1;"
            : "SELECT 1 FROM Transactions WHERE Id = $txId LIMIT 1;";
        cmd.Parameters.AddWithValue("$txId", transactionId);
        if (_database.SupportsWorkspaceSchema())
            cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (cmd.ExecuteScalar() is null)
            throw new InvalidOperationException("Etiketlenecek işlem seçili çalışma alanında bulunamadı.");
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static void EnsureTableExists(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS TransactionTags (
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                TransactionId INTEGER NOT NULL CHECK (TransactionId > 0),
                Tag TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                PRIMARY KEY (WorkspaceId, TransactionId, Tag)
            );
            """;
        cmd.ExecuteNonQuery();
    }
}
