using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed class TransactionWriteStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    public TransactionWriteStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public TransactionWriteStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }
    internal TransactionWriteStore(FinanceDatabase database) : this(database, WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    internal TransactionWriteStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    public int Add(FinanceTransaction tx)
    {
        EnsureWorkspaceExists();
        ValidateAccount(tx.AccountId, null);
        CreateVerifiedBackup();

        using var db = _database.OpenReadWrite();
        using var cmd = db.CreateCommand();
        var scoped = _database.SupportsWorkspaceSchema();
        var accounts = _database.SupportsAccountsSchema();
        cmd.CommandText = scoped
            ? accounts
                ? "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId, AccountId) VALUES ($type, $description, $amount, $category, $date, $workspaceId, $accountId); SELECT last_insert_rowid();"
                : "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId) VALUES ($type, $description, $amount, $category, $date, $workspaceId); SELECT last_insert_rowid();"
            : "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate) VALUES ($type, $description, $amount, $category, $date); SELECT last_insert_rowid();";
        AddParameters(cmd, tx);
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (accounts) cmd.Parameters.AddWithValue("$accountId", (object?)tx.AccountId ?? DBNull.Value);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal int AddBatch(IEnumerable<FinanceTransaction> transactions)
        => AddBatchWithIds(transactions).Count;

    internal IReadOnlyList<int> AddBatchWithIds(IEnumerable<FinanceTransaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        var items = transactions.ToList();
        if (items.Count == 0)
            return [];

        EnsureWorkspaceExists();
        foreach (var tx in items)
        {
            if (tx.Type is not ("Gelir" or "Gider"))
                throw new ArgumentException("İşlem türü 'Gelir' veya 'Gider' olmalıdır.", nameof(transactions));
            if (string.IsNullOrWhiteSpace(tx.Description))
                throw new ArgumentException("İşlem açıklaması boş olamaz.", nameof(transactions));
            if (string.IsNullOrWhiteSpace(tx.Category))
                throw new ArgumentException("İşlem kategorisi boş olamaz.", nameof(transactions));
            if (tx.Amount <= 0m)
                throw new ArgumentOutOfRangeException(nameof(transactions), "İşlem tutarı sıfırdan büyük olmalıdır.");
        }

        foreach (var accountId in items.Select(x => x.AccountId).Where(id => id.HasValue).Distinct())
        {
            ValidateAccount(accountId, null);
        }

        CreateVerifiedBackup();

        using var db = _database.OpenReadWrite();
        using var dbTransaction = db.BeginTransaction(deferred: false);
        try
        {
            var scoped = _database.SupportsWorkspaceSchema();
            var accounts = _database.SupportsAccountsSchema();
            var insertedIds = new List<int>(items.Count);

            foreach (var tx in items)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = dbTransaction;
                cmd.CommandText = scoped
                    ? accounts
                        ? "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId, AccountId) VALUES ($type, $description, $amount, $category, $date, $workspaceId, $accountId); SELECT last_insert_rowid();"
                        : "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId) VALUES ($type, $description, $amount, $category, $date, $workspaceId); SELECT last_insert_rowid();"
                    : "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate) VALUES ($type, $description, $amount, $category, $date); SELECT last_insert_rowid();";
                AddParameters(cmd, tx);
                if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
                if (accounts) cmd.Parameters.AddWithValue("$accountId", (object?)tx.AccountId ?? DBNull.Value);
                insertedIds.Add(Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
            }

            dbTransaction.Commit();
            return insertedIds;
        }
        catch
        {
            try { dbTransaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    public void Update(FinanceTransaction tx)
    {
        if (tx.Id <= 0) throw new ArgumentOutOfRangeException(nameof(tx), "İşlem kimliği geçersiz.");
        EnsureWorkspaceExists();
        ValidateAccount(tx.AccountId, tx.Id);
        CreateVerifiedBackup();

        using var db = _database.OpenReadWrite();
        using var cmd = db.CreateCommand();
        var scoped = _database.SupportsWorkspaceSchema();
        var accounts = _database.SupportsAccountsSchema();
        cmd.CommandText = scoped
            ? accounts
                ? "UPDATE Transactions SET Type = $type, Description = $description, Amount = $amount, Category = $category, TransactionDate = $date, AccountId = $accountId WHERE Id = $id AND WorkspaceId = $workspaceId;"
                : "UPDATE Transactions SET Type = $type, Description = $description, Amount = $amount, Category = $category, TransactionDate = $date WHERE Id = $id AND WorkspaceId = $workspaceId;"
            : "UPDATE Transactions SET Type = $type, Description = $description, Amount = $amount, Category = $category, TransactionDate = $date WHERE Id = $id;";
        AddParameters(cmd, tx);
        cmd.Parameters.AddWithValue("$id", tx.Id);
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (accounts) cmd.Parameters.AddWithValue("$accountId", (object?)tx.AccountId ?? DBNull.Value);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Düzenlenecek işlem veritabanında bulunamadı.");
    }

    public void Delete(int id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id), "İşlem kimliği geçersiz.");
        EnsureWorkspaceExists();
        CreateVerifiedBackup();

        using var db = _database.OpenReadWrite();
        using var cmd = db.CreateCommand();
        var scoped = _database.SupportsWorkspaceSchema();
        cmd.CommandText = scoped
            ? "DELETE FROM Transactions WHERE Id = $id AND WorkspaceId = $workspaceId;"
            : "DELETE FROM Transactions WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Silinecek işlem veritabanında bulunamadı.");

        db.Close();
        new TransactionTagStore(_database, _workspaceId).DeleteTagsForTransaction(id);
        new TransactionSplitStore(_database, _workspaceId).DeleteSplitsForTransaction(id);
        new AttachmentService(_database, _workspaceId).DeleteAllForTransaction(id);
        new StatementImportMetadataStore(_database, _workspaceId).DeleteForTransaction(id);
    }

    public int BulkUpdateCategory(IEnumerable<int> transactionIds, string newCategory)
    {
        ArgumentNullException.ThrowIfNull(transactionIds);
        if (string.IsNullOrWhiteSpace(newCategory))
            throw new ArgumentException("Yeni kategori boş olamaz.", nameof(newCategory));

        var ids = transactionIds.Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
            return 0;

        var normalizedCategory = newCategory.Trim();
        EnsureWorkspaceExists();
        CreateVerifiedBackup();

        using var db = _database.OpenReadWrite();
        using var dbTransaction = db.BeginTransaction(deferred: false);
        try
        {
            var scoped = _database.SupportsWorkspaceSchema();
            var updated = 0;

            foreach (var id in ids)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = dbTransaction;
                cmd.CommandText = scoped
                    ? "UPDATE Transactions SET Category = $category WHERE Id = $id AND WorkspaceId = $workspaceId;"
                    : "UPDATE Transactions SET Category = $category WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$category", normalizedCategory);
                cmd.Parameters.AddWithValue("$id", id);
                if (scoped)
                    cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

                var rows = cmd.ExecuteNonQuery();
                if (rows != 1)
                    throw new InvalidOperationException($"Güncellenecek işlem (#{id}) seçili çalışma alanında bulunamadı.");
                updated += rows;
            }

            dbTransaction.Commit();
            return updated;
        }
        catch
        {
            try { dbTransaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    public int BulkDelete(IEnumerable<int> transactionIds)
    {
        ArgumentNullException.ThrowIfNull(transactionIds);
        var ids = transactionIds.Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
            return 0;

        EnsureWorkspaceExists();
        CreateVerifiedBackup();

        using var db = _database.OpenReadWrite();
        using var dbTransaction = db.BeginTransaction(deferred: false);
        try
        {
            var scoped = _database.SupportsWorkspaceSchema();
            var hasTags = TableExists(db, "TransactionTags", dbTransaction);
            var hasSplits = TableExists(db, "TransactionSplits", dbTransaction);
            var hasImportMeta = TableExists(db, "StatementImportRecords", dbTransaction);
            var deleted = 0;

            foreach (var id in ids)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = dbTransaction;
                cmd.CommandText = scoped
                    ? "DELETE FROM Transactions WHERE Id = $id AND WorkspaceId = $workspaceId;"
                    : "DELETE FROM Transactions WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                if (scoped)
                    cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

                var rows = cmd.ExecuteNonQuery();
                if (rows != 1)
                    throw new InvalidOperationException($"Silinecek işlem (#{id}) seçili çalışma alanında bulunamadı.");
                deleted += rows;

                if (hasTags)
                {
                    using var delTags = db.CreateCommand();
                    delTags.Transaction = dbTransaction;
                    delTags.CommandText = "DELETE FROM TransactionTags WHERE WorkspaceId = $workspaceId AND TransactionId = $id;";
                    delTags.Parameters.AddWithValue("$workspaceId", _workspaceId);
                    delTags.Parameters.AddWithValue("$id", id);
                    delTags.ExecuteNonQuery();
                }

                if (hasSplits)
                {
                    using var delSplits = db.CreateCommand();
                    delSplits.Transaction = dbTransaction;
                    delSplits.CommandText = "DELETE FROM TransactionSplits WHERE WorkspaceId = $workspaceId AND TransactionId = $id;";
                    delSplits.Parameters.AddWithValue("$workspaceId", _workspaceId);
                    delSplits.Parameters.AddWithValue("$id", id);
                    delSplits.ExecuteNonQuery();
                }

                if (hasImportMeta)
                {
                    using var delMeta = db.CreateCommand();
                    delMeta.Transaction = dbTransaction;
                    delMeta.CommandText = "DELETE FROM StatementImportRecords WHERE WorkspaceId = $workspaceId AND TransactionId = $id;";
                    delMeta.Parameters.AddWithValue("$workspaceId", _workspaceId);
                    delMeta.Parameters.AddWithValue("$id", id);
                    delMeta.ExecuteNonQuery();
                }
            }

            dbTransaction.Commit();
            db.Close();

            var attachments = new AttachmentService(_database, _workspaceId);
            foreach (var id in ids)
            {
                attachments.DeleteAllForTransaction(id);
            }

            return deleted;
        }
        catch
        {
            try { dbTransaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private static bool TableExists(SqliteConnection connection, string tableName, SqliteTransaction transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    internal string CreateVerifiedBackupForWrite()
    {
        return CreateVerifiedBackup();
    }

    private string CreateVerifiedBackup()
    {
        var backupDirectory = Path.Combine(Path.GetDirectoryName(_database.PathName)!, "Backups");
        Directory.CreateDirectory(backupDirectory);
        var backupPath = Path.Combine(backupDirectory,
            $"transactions-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.db");

        using (var source = _database.OpenReadOnly())
        using (var target = _database.OpenBackupDestination(backupPath))
        {
            source.Open();
            target.Open();
            source.BackupDatabase(target);
        }

        if (!File.Exists(backupPath) || new FileInfo(backupPath).Length == 0)
            throw new IOException("Veritabanı yedeği oluşturulamadı. Hiçbir kayıt değiştirilmedi.");

        using var verify = _database.OpenBackupReadOnly(backupPath);
        using var check = verify.CreateCommand();
        check.CommandText = "PRAGMA integrity_check;";
        var result = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Veritabanı yedeği doğrulanamadı. Hiçbir kayıt değiştirilmedi.");

        return backupPath;
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var db = _database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. İşlem kaydedilmedi.");
    }

    private void ValidateAccount(int? accountId, int? transactionId)
    {
        if (accountId is null) return;
        if (!_database.SupportsAccountsSchema())
            throw new InvalidOperationException("Hesap bağlantısı yalnızca şema 2 veritabanında kullanılabilir.");
        using var db = _database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = transactionId.HasValue
            ? "SELECT a.IsArchived, a.WorkspaceId, t.AccountId, a.CurrencyCode FROM FinancialAccounts a LEFT JOIN Transactions t ON t.Id=$transactionId AND t.WorkspaceId=$workspaceId WHERE a.Id=$accountId;"
            : "SELECT IsArchived, WorkspaceId, NULL, CurrencyCode FROM FinancialAccounts WHERE Id=$accountId;";
        command.Parameters.AddWithValue("$accountId", accountId.Value);
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (transactionId.HasValue) command.Parameters.AddWithValue("$transactionId", transactionId.Value);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(1) != _workspaceId)
            throw new InvalidOperationException("Seçilen hesap bu çalışma alanında bulunamadı.");
        var unchangedArchivedLink = transactionId.HasValue && !reader.IsDBNull(2) && reader.GetInt32(2) == accountId.Value;
        if (reader.GetInt32(0) != 0 && !unchangedArchivedLink)
            throw new InvalidOperationException("Arşivlenmiş hesaplara yeni işlem bağlanamaz.");
        if (!string.Equals(reader.GetString(3), "TRY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("İşlem tablosunda para birimi alanı bulunmadığı için şimdilik yalnızca TRY hesaplarına işlem bağlanabilir.");
    }

    private static void AddParameters(SqliteCommand cmd, FinanceTransaction tx)
    {
        cmd.Parameters.AddWithValue("$type", tx.Type);
        cmd.Parameters.AddWithValue("$description", tx.Description);
        cmd.Parameters.AddWithValue("$amount", tx.Amount.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$category", tx.Category);
        cmd.Parameters.AddWithValue("$date", tx.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
}
