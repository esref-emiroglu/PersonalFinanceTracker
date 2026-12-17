using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record TransactionAttachment(
    int Id,
    int WorkspaceId,
    int TransactionId,
    string OriginalFileName,
    string StoredFileName,
    string ContentType,
    long FileSizeBytes,
    string Sha256Hex,
    DateTime CreatedAtUtc);

/// <summary>
/// Manages local receipt/invoice attachments (PDF, PNG, JPG) in Attachments/ with path-traversal protection,
/// extension &amp; size validation, and orphan cleanup on transaction delete without altering PRAGMA user_version.
/// </summary>
internal sealed class AttachmentService
{
    internal const long MaxFileSizeBytes = 15L * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".png", ".jpg", ".jpeg"
    };

    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    internal AttachmentService(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    internal string AttachmentsDirectory =>
        Path.Combine(Path.GetDirectoryName(_database.PathName)!, "Attachments");

    internal static bool IsSupportedExtension(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension))
            return false;
        var ext = pathOrExtension.StartsWith('.') ? pathOrExtension : Path.GetExtension(pathOrExtension);
        return !string.IsNullOrWhiteSpace(ext) && AllowedExtensions.Contains(ext);
    }

    internal string ResolveAttachmentPath(string storedFileName)
    {
        if (string.IsNullOrWhiteSpace(storedFileName))
            throw new UnauthorizedAccessException("Ek dosya adı geçersiz.");

        var trimmed = storedFileName.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.IndexOfAny(['/', '\\', ':']) >= 0
            || Path.IsPathRooted(trimmed)
            || !string.Equals(trimmed, Path.GetFileName(trimmed), StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Güvenlik ihlali: Ek dosya yolunda geçersiz dizin karakteri.");
        }

        var rootFull = Path.GetFullPath(AttachmentsDirectory);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
            rootFull += Path.DirectorySeparatorChar;

        var candidate = Path.GetFullPath(Path.Combine(AttachmentsDirectory, trimmed));
        if (!candidate.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Güvenlik ihlali: Attachments dizini dışına erişim engellendi.");

        return candidate;
    }

    internal TransactionAttachment AttachFile(int transactionId, string sourceFilePath)
    {
        if (transactionId <= 0) throw new ArgumentOutOfRangeException(nameof(transactionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);

        var fullSource = Path.GetFullPath(sourceFilePath);
        if (!File.Exists(fullSource))
            throw new FileNotFoundException("Eklenecek belge dosyası bulunamadı.", fullSource);

        var ext = Path.GetExtension(fullSource).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext))
            throw new ArgumentException($"Desteklenmeyen dosya türü: '{ext}'. Yalnızca PDF, PNG veya JPG/JPEG eklenebilir.", nameof(sourceFilePath));

        var info = new FileInfo(fullSource);
        if (info.Length <= 0)
            throw new ArgumentException("Boş belge dosyası eklenemez.", nameof(sourceFilePath));
        if (info.Length > MaxFileSizeBytes)
            throw new ArgumentException($"Belge boyutu en fazla {MaxFileSizeBytes / (1024 * 1024)} MB olabilir.", nameof(sourceFilePath));

        EnsureTransactionExists(transactionId);

        Directory.CreateDirectory(AttachmentsDirectory);
        var storedFileName = $"att-{_workspaceId}-{transactionId}-{Guid.NewGuid():N}{ext}";
        var destinationPath = ResolveAttachmentPath(storedFileName);
        var originalFileName = SanitizeOriginalFileName(Path.GetFileName(fullSource), ext);
        var contentType = ext switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            _ => "image/jpeg"
        };

        string shaHex;
        using (var sourceStream = File.OpenRead(fullSource))
        {
            shaHex = Convert.ToHexString(SHA256.HashData(sourceStream));
        }

        File.Copy(fullSource, destinationPath, overwrite: false);

        try
        {
            new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

            var nowUtc = DateTime.UtcNow;
            var nowStr = nowUtc.ToString("O", CultureInfo.InvariantCulture);

            using var connection = _database.OpenReadWrite();
            using var tx = connection.BeginTransaction(deferred: false);
            try
            {
                EnsureTableExists(connection, tx);
                using var insert = connection.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO TransactionAttachments (
                        WorkspaceId, TransactionId, OriginalFileName, StoredFileName,
                        ContentType, FileSizeBytes, Sha256Hex, CreatedAtUtc
                    )
                    VALUES ($workspaceId, $txId, $orig, $stored, $ctype, $size, $sha, $now);
                    SELECT last_insert_rowid();
                    """;
                insert.Parameters.AddWithValue("$workspaceId", _workspaceId);
                insert.Parameters.AddWithValue("$txId", transactionId);
                insert.Parameters.AddWithValue("$orig", originalFileName);
                insert.Parameters.AddWithValue("$stored", storedFileName);
                insert.Parameters.AddWithValue("$ctype", contentType);
                insert.Parameters.AddWithValue("$size", info.Length);
                insert.Parameters.AddWithValue("$sha", shaHex);
                insert.Parameters.AddWithValue("$now", nowStr);

                var id = Convert.ToInt32(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
                tx.Commit();
                return new TransactionAttachment(id, _workspaceId, transactionId, originalFileName, storedFileName, contentType, info.Length, shaHex, nowUtc);
            }
            catch
            {
                try { tx.Rollback(); } catch (SqliteException) { }
                throw;
            }
        }
        catch
        {
            TryDeletePhysical(destinationPath);
            throw;
        }
    }

    internal IReadOnlyList<TransactionAttachment> LoadForTransaction(int transactionId)
    {
        if (transactionId <= 0 || !File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TransactionAttachments"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, WorkspaceId, TransactionId, OriginalFileName, StoredFileName,
                   ContentType, FileSizeBytes, Sha256Hex, CreatedAtUtc
            FROM TransactionAttachments
            WHERE WorkspaceId = $workspaceId AND TransactionId = $txId
            ORDER BY Id DESC;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$txId", transactionId);

        var items = new List<TransactionAttachment>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            items.Add(ReadAttachment(reader));
        return items;
    }

    internal Dictionary<int, int> LoadAttachmentCountsByTransaction()
    {
        var map = new Dictionary<int, int>();
        if (!File.Exists(_database.PathName))
            return map;

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TransactionAttachments"))
            return map;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT TransactionId, COUNT(*) FROM TransactionAttachments WHERE WorkspaceId = $workspaceId GROUP BY TransactionId;";
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            map[reader.GetInt32(0)] = reader.GetInt32(1);
        return map;
    }

    internal void RemoveAttachment(int attachmentId)
    {
        if (attachmentId <= 0) throw new ArgumentOutOfRangeException(nameof(attachmentId));
        if (!File.Exists(_database.PathName))
            return;

        string? storedFileName = null;
        using (var read = _database.OpenReadOnly())
        {
            if (!TableExists(read, "TransactionAttachments"))
                return;
            using var find = read.CreateCommand();
            find.CommandText = "SELECT StoredFileName FROM TransactionAttachments WHERE Id = $id AND WorkspaceId = $workspaceId LIMIT 1;";
            find.Parameters.AddWithValue("$id", attachmentId);
            find.Parameters.AddWithValue("$workspaceId", _workspaceId);
            storedFileName = find.ExecuteScalar() as string;
        }

        if (storedFileName is null)
            return;

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            using var del = connection.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM TransactionAttachments WHERE Id = $id AND WorkspaceId = $workspaceId;";
            del.Parameters.AddWithValue("$id", attachmentId);
            del.Parameters.AddWithValue("$workspaceId", _workspaceId);
            del.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }

        TryDeletePhysical(ResolveAttachmentPath(storedFileName));
    }

    internal int DeleteAllForTransaction(int transactionId)
    {
        if (transactionId <= 0 || !File.Exists(_database.PathName))
            return 0;

        var storedNames = new List<string>();
        using (var read = _database.OpenReadOnly())
        {
            if (!TableExists(read, "TransactionAttachments"))
                return 0;
            using var find = read.CreateCommand();
            find.CommandText = "SELECT StoredFileName FROM TransactionAttachments WHERE WorkspaceId = $workspaceId AND TransactionId = $txId;";
            find.Parameters.AddWithValue("$workspaceId", _workspaceId);
            find.Parameters.AddWithValue("$txId", transactionId);
            using var reader = find.ExecuteReader();
            while (reader.Read())
                storedNames.Add(reader.GetString(0));
        }

        if (storedNames.Count == 0)
            return 0;

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            using var del = connection.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM TransactionAttachments WHERE WorkspaceId = $workspaceId AND TransactionId = $txId;";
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

        foreach (var stored in storedNames)
        {
            try
            {
                TryDeletePhysical(ResolveAttachmentPath(stored));
            }
            catch (UnauthorizedAccessException)
            {
                // Never traverse even during cleanup
            }
        }

        return storedNames.Count;
    }

    internal int DeleteAllForWorkspace()
    {
        if (!File.Exists(_database.PathName))
            return 0;

        var storedNames = new List<string>();
        using (var read = _database.OpenReadOnly())
        {
            if (!TableExists(read, "TransactionAttachments"))
                return 0;
            using var find = read.CreateCommand();
            find.CommandText = "SELECT StoredFileName FROM TransactionAttachments WHERE WorkspaceId = $workspaceId;";
            find.Parameters.AddWithValue("$workspaceId", _workspaceId);
            using var reader = find.ExecuteReader();
            while (reader.Read())
                storedNames.Add(reader.GetString(0));
        }

        foreach (var stored in storedNames)
        {
            try { TryDeletePhysical(ResolveAttachmentPath(stored)); }
            catch (UnauthorizedAccessException) { }
        }

        return storedNames.Count;
    }

    private void EnsureTransactionExists(int transactionId)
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
            throw new InvalidOperationException("Belge eklenecek işlem seçili çalışma alanında bulunamadı.");
    }

    private static string SanitizeOriginalFileName(string fileName, string ext)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName)?.Trim();
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = "belge";
        if (baseName.Length > 120)
            baseName = baseName[..120];
        return baseName + ext;
    }

    private static void TryDeletePhysical(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
                File.Delete(fullPath);
        }
        catch (IOException)
        {
            // File locked; metadata is already removed.
        }
    }

    private static TransactionAttachment ReadAttachment(SqliteDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetInt32(1),
        reader.GetInt32(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetInt64(6),
        reader.GetString(7),
        DateTime.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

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
            CREATE TABLE IF NOT EXISTS TransactionAttachments (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                TransactionId INTEGER NOT NULL CHECK (TransactionId > 0),
                OriginalFileName TEXT NOT NULL,
                StoredFileName TEXT NOT NULL,
                ContentType TEXT NOT NULL,
                FileSizeBytes INTEGER NOT NULL,
                Sha256Hex TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }
}
