using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed class CategoryRuleStore
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;
    private readonly int _workspaceId;

    internal static IReadOnlyList<(string Keyword, string Category, string? TransactionType)> BuiltInRules { get; } =
    [
        ("migros", "Market", "Gider"),
        ("bim", "Market", "Gider"),
        ("a101", "Market", "Gider"),
        ("şok", "Market", "Gider"),
        ("carrefour", "Market", "Gider"),
        ("macrocenter", "Market", "Gider"),
        ("file market", "Market", "Gider"),
        ("yemeksepeti", "Yeme İçme", "Gider"),
        ("getir", "Yeme İçme", "Gider"),
        ("starbucks", "Yeme İçme", "Gider"),
        ("kahve", "Yeme İçme", "Gider"),
        ("restoran", "Yeme İçme", "Gider"),
        ("burger", "Yeme İçme", "Gider"),
        ("cafe", "Yeme İçme", "Gider"),
        ("shell", "Ulaşım", "Gider"),
        ("opet", "Ulaşım", "Gider"),
        ("petrol ofisi", "Ulaşım", "Gider"),
        ("bp", "Ulaşım", "Gider"),
        ("iett", "Ulaşım", "Gider"),
        ("martı", "Ulaşım", "Gider"),
        ("uber", "Ulaşım", "Gider"),
        ("bitaksi", "Ulaşım", "Gider"),
        ("hgs", "Ulaşım", "Gider"),
        ("ogs", "Ulaşım", "Gider"),
        ("thy", "Ulaşım", "Gider"),
        ("elektrik", "Faturalar", "Gider"),
        ("doğalgaz", "Faturalar", "Gider"),
        ("igdaş", "Faturalar", "Gider"),
        ("iski", "Faturalar", "Gider"),
        ("turkcell", "Faturalar", "Gider"),
        ("vodafone", "Faturalar", "Gider"),
        ("türk telekom", "Faturalar", "Gider"),
        ("superonline", "Faturalar", "Gider"),
        ("fatura", "Faturalar", "Gider"),
        ("netflix", "Abonelik", "Gider"),
        ("spotify", "Abonelik", "Gider"),
        ("youtube", "Abonelik", "Gider"),
        ("apple.com", "Abonelik", "Gider"),
        ("amazon prime", "Abonelik", "Gider"),
        ("disney", "Abonelik", "Gider"),
        ("icloud", "Abonelik", "Gider"),
        ("openai", "Abonelik", "Gider"),
        ("kira", "Kira", "Gider"),
        ("aidat", "Kira", "Gider"),
        ("eczane", "Sağlık", "Gider"),
        ("hastane", "Sağlık", "Gider"),
        ("klinik", "Sağlık", "Gider"),
        ("diş", "Sağlık", "Gider"),
        ("maaş", "Maaş", "Gelir"),
        ("bordro", "Maaş", "Gelir"),
        ("prim", "Maaş", "Gelir"),
        ("burs", "Maaş", "Gelir")
    ];

    public CategoryRuleStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public CategoryRuleStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal CategoryRuleStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<CategoryRule> LoadCustomRules()
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "CategoryRules"))
            return [];

        var hasAutoTag = HasColumn(connection, "CategoryRules", "AutoTag");
        using var command = connection.CreateCommand();
        command.CommandText = hasAutoTag
            ? """
              SELECT Id, WorkspaceId, Keyword, Category, TransactionType, Priority, CreatedAt, AutoTag
              FROM CategoryRules
              WHERE WorkspaceId = $workspaceId
              ORDER BY Priority DESC, Id DESC;
              """
            : """
              SELECT Id, WorkspaceId, Keyword, Category, TransactionType, Priority, CreatedAt, NULL AS AutoTag
              FROM CategoryRules
              WHERE WorkspaceId = $workspaceId
              ORDER BY Priority DESC, Id DESC;
              """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var items = new List<CategoryRule>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new CategoryRule(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt32(5),
                DateTime.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return items;
    }

    internal int AddRule(CategoryRuleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var keyword = (input.Keyword ?? string.Empty).Trim();
        var category = (input.Category ?? string.Empty).Trim();
        if (keyword.Length is < 2 or > 80)
            throw new ArgumentException("Anahtar kelime 2 ile 80 karakter arasında olmalıdır.", nameof(input));
        if (category.Length is < 1 or > 60)
            throw new ArgumentException("Kategori adı 1 ile 60 karakter arasında olmalıdır.", nameof(input));

        string? txType = null;
        if (!string.IsNullOrWhiteSpace(input.TransactionType))
        {
            var normalizedType = input.TransactionType.Trim();
            if (normalizedType is not ("Gelir" or "Gider"))
                throw new ArgumentException("İşlem türü filtresi 'Gelir' veya 'Gider' olmalıdır.", nameof(input));
            txType = normalizedType;
        }

        string? autoTag = null;
        if (!string.IsNullOrWhiteSpace(input.AutoTag))
        {
            autoTag = TransactionTagStore.NormalizeTag(input.AutoTag);
        }

        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO CategoryRules (WorkspaceId, Keyword, Category, TransactionType, Priority, CreatedAt, AutoTag)
                VALUES ($workspaceId, $keyword, $category, $txType, $priority, $now, $autoTag);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            command.Parameters.AddWithValue("$keyword", keyword);
            command.Parameters.AddWithValue("$category", category);
            command.Parameters.AddWithValue("$txType", (object?)txType ?? DBNull.Value);
            command.Parameters.AddWithValue("$priority", input.Priority);
            command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$autoTag", (object?)autoTag ?? DBNull.Value);
            var id = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            transaction.Commit();
            return id;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void DeleteRule(int id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM CategoryRules WHERE Id = $id AND WorkspaceId = $workspaceId;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Silinecek kategori kuralı bulunamadı.");
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal static (string Category, string? MatchedKeyword) ResolveCategory(
        string description,
        string transactionType,
        IReadOnlyList<CategoryRule> customRules)
    {
        var (category, keyword, _) = ResolveRuleMatch(description, transactionType, customRules);
        return (category, keyword);
    }

    internal static (string Category, string? MatchedKeyword, string? AutoTag) ResolveRuleMatch(
        string description,
        string transactionType,
        IReadOnlyList<CategoryRule> customRules)
    {
        ArgumentNullException.ThrowIfNull(customRules);
        var text = (description ?? string.Empty).Trim();

        if (text.Length > 0)
        {
            foreach (var rule in customRules.OrderByDescending(r => r.Priority).ThenByDescending(r => r.Id))
            {
                if (!string.IsNullOrEmpty(rule.TransactionType)
                    && !string.Equals(rule.TransactionType, transactionType, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (ContainsKeyword(text, rule.Keyword))
                    return (rule.Category, rule.Keyword, rule.AutoTag);
            }

            foreach (var (keyword, category, ruleType) in BuiltInRules)
            {
                if (!string.IsNullOrEmpty(ruleType)
                    && !string.Equals(ruleType, transactionType, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (ContainsKeyword(text, keyword))
                    return (category, keyword, null);
            }
        }

        return (string.Equals(transactionType, "Gelir", StringComparison.OrdinalIgnoreCase) ? "Ek Gelir" : "Diğer", null, null);
    }

    private static bool ContainsKeyword(string text, string keyword)
        => Tr.CompareInfo.IndexOf(text, keyword, CompareOptions.IgnoreCase) >= 0
           || CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, keyword, CompareOptions.IgnoreCase) >= 0;

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. Kategori kuralı kaydedilmedi.");
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }

    private static bool HasColumn(SqliteConnection connection, string tableName, string columnName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void EnsureTableExists(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS CategoryRules (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0),
                Keyword TEXT NOT NULL CHECK (length(trim(Keyword)) BETWEEN 2 AND 80),
                Category TEXT NOT NULL CHECK (length(trim(Category)) BETWEEN 1 AND 60),
                TransactionType TEXT NULL CHECK (TransactionType IS NULL OR TransactionType IN ('Gelir', 'Gider')),
                Priority INTEGER NOT NULL DEFAULT 100,
                CreatedAt TEXT NOT NULL,
                AutoTag TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CategoryRules_Workspace_Priority
                ON CategoryRules (WorkspaceId, Priority DESC, Id DESC);
            """;
        command.ExecuteNonQuery();

        using var pragma = connection.CreateCommand();
        pragma.Transaction = transaction;
        pragma.CommandText = "PRAGMA table_info(CategoryRules);";
        var hasAutoTag = false;
        using (var reader = pragma.ExecuteReader())
        {
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "AutoTag", StringComparison.OrdinalIgnoreCase))
                {
                    hasAutoTag = true;
                    break;
                }
            }
        }

        if (!hasAutoTag)
        {
            using var alter = connection.CreateCommand();
            alter.Transaction = transaction;
            alter.CommandText = "ALTER TABLE CategoryRules ADD COLUMN AutoTag TEXT NULL;";
            alter.ExecuteNonQuery();
        }
    }
}
