using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record DatabaseBackupInfo(
    string FileName,
    string FullPath,
    DateTime CreatedAtLocal,
    long SizeBytes,
    string IntegrityStatus,
    bool IsValid)
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    public string CreatedAtDisplay => CreatedAtLocal.ToString("dd.MM.yyyy HH:mm:ss", Turkish);
    public string SizeDisplay => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / 1048576d:0.##} MB"
        : $"{Math.Max(1, SizeBytes / 1024d):0.#} KB";
    public string StatusLabel => IsValid ? "Doğrulandı (OK)" : $"Hatalı ({IntegrityStatus})";
}

internal sealed record BackupRestoreResult(
    string RestoredFromPath,
    string PreRestoreBackupPath,
    DateTime RestoredAtUtc);

/// <summary>
/// Lists, verifies, creates, prunes, and atomically restores SQLite database backups under Backups/.
/// </summary>
internal sealed class BackupRestoreService
{
    private readonly FinanceDatabase _database;

    internal BackupRestoreService(FinanceDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    internal string BackupDirectory => Path.Combine(Path.GetDirectoryName(_database.PathName)!, "Backups");

    internal IReadOnlyList<DatabaseBackupInfo> ListBackups(int maxCount = 50, bool verifyIntegrity = true)
    {
        if (maxCount <= 0) throw new ArgumentOutOfRangeException(nameof(maxCount));
        if (!Directory.Exists(BackupDirectory))
            return [];

        var files = new DirectoryInfo(BackupDirectory)
            .GetFiles("*.db", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(maxCount)
            .ToList();

        var result = new List<DatabaseBackupInfo>(files.Count);
        foreach (var file in files)
        {
            var (status, isValid) = verifyIntegrity
                ? CheckBackupIntegrity(file.FullName)
                : ("Kontrol edilmedi", true);

            result.Add(new DatabaseBackupInfo(
                file.Name,
                file.FullName,
                file.LastWriteTime,
                file.Length,
                status,
                isValid));
        }

        return result;
    }

    internal DatabaseBackupInfo CreateManualBackup()
    {
        var path = new TransactionWriteStore(_database).CreateVerifiedBackupForWrite();
        var info = new FileInfo(path);
        var (status, isValid) = CheckBackupIntegrity(path);
        return new DatabaseBackupInfo(
            info.Name,
            info.FullName,
            info.LastWriteTime,
            info.Length,
            status,
            isValid);
    }

    internal BackupRestoreResult RestoreFromBackup(string backupPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        if (!File.Exists(_database.PathName))
            throw new FileNotFoundException("Hedef veritabanı bulunamadı.", _database.PathName);

        using (var probe = _database.OpenBackupReadOnly(backupPath))
        {
            var integrity = ReadIntegrity(probe);
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Seçilen yedek bütünlük kontrolünden geçemedi: {integrity}");

            using var hasTransactions = probe.CreateCommand();
            hasTransactions.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='Transactions' LIMIT 1;";
            if (hasTransactions.ExecuteScalar() is null)
                throw new InvalidDataException("Seçilen yedek dosyası geçerli bir PersonalFinanceTracker veritabanı değil.");
        }

        var preRestoreBackup = new TransactionWriteStore(_database).CreateVerifiedBackupForWrite();

        using (var source = _database.OpenBackupReadOnly(backupPath))
        using (var target = _database.OpenReadWrite())
        {
            source.BackupDatabase(target);
        }

        using (var verify = _database.OpenReadOnly())
        {
            var postIntegrity = ReadIntegrity(verify);
            if (!string.Equals(postIntegrity, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Geri yükleme sonrası bütünlük kontrolü başarısız oldu: {postIntegrity}");
        }

        return new BackupRestoreResult(Path.GetFullPath(backupPath), preRestoreBackup, DateTime.UtcNow);
    }

    internal int PruneOldBackups(int keepNewest = 20)
    {
        if (keepNewest <= 0) throw new ArgumentOutOfRangeException(nameof(keepNewest));
        if (!Directory.Exists(BackupDirectory))
            return 0;

        var oldFiles = new DirectoryInfo(BackupDirectory)
            .GetFiles("*.db", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Skip(keepNewest)
            .ToList();

        var deleted = 0;
        foreach (var file in oldFiles)
        {
            file.Delete();
            deleted++;
        }

        return deleted;
    }

    internal DatabaseBackupInfo? EnsureDailyBackupIfDue(DateTime? referenceLocal = null)
    {
        if (!File.Exists(_database.PathName))
            return null;

        var today = (referenceLocal ?? DateTime.Now).Date;
        var latest = ListBackups(maxCount: 1, verifyIntegrity: false).FirstOrDefault();
        if (latest is not null && latest.CreatedAtLocal.Date >= today)
            return null;

        return CreateManualBackup();
    }

    private (string Status, bool IsValid) CheckBackupIntegrity(string fullPath)
    {
        try
        {
            using var connection = _database.OpenBackupReadOnly(fullPath);
            var status = ReadIntegrity(connection);
            return (status, string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            return (ex.Message, false);
        }
    }

    private static string ReadIntegrity(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "hata";
    }
}
