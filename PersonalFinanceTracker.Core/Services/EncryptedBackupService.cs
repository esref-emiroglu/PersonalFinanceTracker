using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record EncryptedBackupExportResult(
    string OutputPath,
    long PackageBytes,
    int Iterations,
    DateTime ExportedAtUtc,
    int AttachmentMetadataCount = 0);

internal sealed record EncryptedBackupImportResult(
    string PackagePath,
    string PreRestoreBackupPath,
    DateTime RestoredAtUtc,
    int RestoredAttachmentCount = 0);

/// <summary>
/// Portable encrypted archive (.pftbak v2) bundling SQLite DB + verified Attachments/ + SHA-256 manifest
/// compressed and encrypted with PBKDF2-HMAC-SHA256 (600,000) + AES-256-GCM, preserving full v1 import compatibility.
/// Zero WPF dependencies.
/// </summary>
internal sealed class EncryptedBackupService
{
    internal static readonly byte[] MagicBytes = "PFTB"u8.ToArray();
    internal const string FileExtension = ".pftbak";
    internal const byte LegacyFormatVersionV1 = 1;
    internal const byte FormatVersion = 2;
    internal const int DefaultIterations = 600_000;
    internal const int MinIterations = 600_000;
    internal const int MaxIterations = 5_000_000;
    internal const int SaltSizeBytes = 16;
    internal const int NonceSizeBytes = 12;
    internal const int TagSizeBytes = 16;
    internal const int KeySizeBytes = 32;
    internal const int HeaderAuthDataLength = 4 + 1 + 4 + SaltSizeBytes + NonceSizeBytes; // 37 bytes
    internal const int HeaderTotalLength = HeaderAuthDataLength + TagSizeBytes; // 53 bytes
    internal const int MinPasswordLength = 8;
    internal const int MaxDecompressedBytes = 512 * 1024 * 1024; // 512 MiB zip/archive safety cap
    private const string DbEntryName = "database.sqlite";
    private const string ManifestEntryName = "manifest.json";

    private sealed record AttachmentManifestEntry(
        string StoredFileName,
        long FileSizeBytes,
        string Sha256Hex);

    private sealed record BackupManifestV2(
        int FormatVersion,
        DateTime CreatedAtUtc,
        string DatabaseSha256,
        List<AttachmentManifestEntry> Attachments);

    private readonly FinanceDatabase _database;
    private readonly BackupRestoreService _backupRestoreService;

    internal EncryptedBackupService(FinanceDatabase database, BackupRestoreService backupRestoreService)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _backupRestoreService = backupRestoreService ?? throw new ArgumentNullException(nameof(backupRestoreService));
    }

    internal Task<EncryptedBackupExportResult> ExportEncryptedBackupAsync(
        string destinationPath,
        string password,
        CancellationToken cancellationToken = default)
        => Task.Run(() => ExportEncryptedBackup(destinationPath, password), cancellationToken);

    internal Task<EncryptedBackupImportResult> ImportEncryptedBackupAsync(
        string packagePath,
        string password,
        CancellationToken cancellationToken = default)
        => Task.Run(() => ImportEncryptedBackup(packagePath, password), cancellationToken);

    internal EncryptedBackupExportResult ExportEncryptedBackup(string destinationPath, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ValidateExportPassword(password);
        if (!File.Exists(_database.PathName))
            throw new FileNotFoundException("Dışa aktarılacak veritabanı bulunamadı.", _database.PathName);

        var tempDir = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-EncExport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var snapshotPath = Path.Combine(tempDir, "snapshot.db");
        byte[]? rawDbBytes = null;
        byte[]? zipArchiveBytes = null;

        try
        {
            using (var source = _database.OpenReadOnly())
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = snapshotPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString()))
            {
                target.Open();
                source.BackupDatabase(target);
            }

            rawDbBytes = File.ReadAllBytes(snapshotPath);
            var dbSha256 = Convert.ToHexString(SHA256.HashData(rawDbBytes)).ToLowerInvariant();
            var attachmentsDir = Path.Combine(Path.GetDirectoryName(_database.PathName)!, "Attachments");
            var attachmentFiles = CollectAttachmentFiles(snapshotPath, attachmentsDir);

            using var archiveStream = new MemoryStream();
            var manifestEntries = new List<AttachmentManifestEntry>(attachmentFiles.Count);
            using (var zip = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var dbEntry = zip.CreateEntry(DbEntryName, CompressionLevel.NoCompression);
                using (var dbStream = dbEntry.Open())
                    dbStream.Write(rawDbBytes, 0, rawDbBytes.Length);

                foreach (var (storedFileName, fullFilePath) in attachmentFiles)
                {
                    var fileBytes = File.ReadAllBytes(fullFilePath);
                    var fileSha = Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant();
                    manifestEntries.Add(new AttachmentManifestEntry(storedFileName, fileBytes.LongLength, fileSha));

                    var attEntry = zip.CreateEntry($"attachments/{storedFileName}", CompressionLevel.NoCompression);
                    using var attStream = attEntry.Open();
                    attStream.Write(fileBytes, 0, fileBytes.Length);
                }

                var manifest = new BackupManifestV2(
                    FormatVersion,
                    DateTime.UtcNow,
                    dbSha256,
                    manifestEntries);
                var manifestJson = JsonSerializer.SerializeToUtf8Bytes(manifest);
                var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.NoCompression);
                using var manifestStream = manifestEntry.Open();
                manifestStream.Write(manifestJson, 0, manifestJson.Length);
            }

            zipArchiveBytes = archiveStream.ToArray();
            var package = EncryptPayload(zipArchiveBytes, password, DefaultIterations, FormatVersion);

            var fullDest = Path.GetFullPath(destinationPath);
            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrWhiteSpace(destDir))
                Directory.CreateDirectory(destDir);

            var tempOut = $"{fullDest}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tempOut, package);
                File.Move(tempOut, fullDest, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch (IOException) { }
                throw;
            }

            return new EncryptedBackupExportResult(fullDest, package.LongLength, DefaultIterations, DateTime.UtcNow, manifestEntries.Count);
        }
        finally
        {
            if (rawDbBytes is not null)
                CryptographicOperations.ZeroMemory(rawDbBytes);
            if (zipArchiveBytes is not null)
                CryptographicOperations.ZeroMemory(zipArchiveBytes);

            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException) { }
        }
    }

    internal EncryptedBackupImportResult ImportEncryptedBackup(string packagePath, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Şifre çözme için parola boş olamaz.", nameof(password));

        var fullPackagePath = Path.GetFullPath(packagePath);
        if (!File.Exists(fullPackagePath))
            throw new FileNotFoundException("Şifreli yedek dosyası bulunamadı.", fullPackagePath);
        if (!File.Exists(_database.PathName))
            throw new FileNotFoundException("Hedef veritabanı bulunamadı.", _database.PathName);

        var packageBytes = File.ReadAllBytes(fullPackagePath);
        byte[]? decryptedBytes = null;

        var tempDir = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-EncImport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var decryptedDbPath = Path.Combine(tempDir, "decrypted.db");
        var stagedAttachmentsDir = Path.Combine(tempDir, "attachments");
        string? stagedBackupPath = null;

        try
        {
            decryptedBytes = DecryptPayloadWithVersion(packageBytes, password, out var detectedVersion);
            var stagedFiles = new List<(string StoredFileName, string StagedPath)>();

            if (detectedVersion == LegacyFormatVersionV1)
            {
                File.WriteAllBytes(decryptedDbPath, decryptedBytes);
            }
            else if (detectedVersion == FormatVersion)
            {
                ExtractAndVerifyV2Archive(decryptedBytes, decryptedDbPath, stagedAttachmentsDir, stagedFiles);
            }
            else
            {
                throw new InvalidDataException($"Desteklenmeyen yedek format sürümü: v{detectedVersion}.");
            }

            VerifySqliteSnapshot(decryptedDbPath);

            Directory.CreateDirectory(_backupRestoreService.BackupDirectory);
            stagedBackupPath = Path.Combine(_backupRestoreService.BackupDirectory, $"import-stage-{Guid.NewGuid():N}.db");
            File.Copy(decryptedDbPath, stagedBackupPath, overwrite: true);

            var restore = _backupRestoreService.RestoreFromBackup(stagedBackupPath);

            var restoredAttachments = 0;
            if (stagedFiles.Count > 0)
            {
                var liveAttachmentHelper = new AttachmentService(_database, WorkspaceSchemaMigrator.DefaultWorkspaceId);
                Directory.CreateDirectory(liveAttachmentHelper.AttachmentsDirectory);
                foreach (var (storedFileName, stagedPath) in stagedFiles)
                {
                    var liveTarget = liveAttachmentHelper.ResolveAttachmentPath(storedFileName);
                    var tmpAtt = $"{liveTarget}.{Guid.NewGuid():N}.tmp";
                    File.Copy(stagedPath, tmpAtt, overwrite: true);
                    File.Move(tmpAtt, liveTarget, overwrite: true);
                    restoredAttachments++;
                }
            }

            return new EncryptedBackupImportResult(fullPackagePath, restore.PreRestoreBackupPath, restore.RestoredAtUtc, restoredAttachments);
        }
        finally
        {
            if (decryptedBytes is not null)
                CryptographicOperations.ZeroMemory(decryptedBytes);

            if (!string.IsNullOrEmpty(stagedBackupPath))
            {
                try { if (File.Exists(stagedBackupPath)) File.Delete(stagedBackupPath); } catch (IOException) { }
            }

            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException) { }
        }
    }

    internal static byte[] EncryptPayload(
        ReadOnlySpan<byte> rawPayload,
        string password,
        int iterations = DefaultIterations,
        byte formatVersion = FormatVersion)
    {
        ValidateExportPassword(password);
        if (iterations is < MinIterations or > MaxIterations)
            throw new ArgumentOutOfRangeException(nameof(iterations), $"İterasyon sayısı {MinIterations:N0} ile {MaxIterations:N0} arasında olmalıdır.");
        if (formatVersion is not (LegacyFormatVersionV1 or FormatVersion))
            throw new ArgumentOutOfRangeException(nameof(formatVersion), $"Desteklenmeyen format sürümü: v{formatVersion}.");

        var compressed = CompressGZip(rawPayload);
        Span<byte> salt = stackalloc byte[SaltSizeBytes];
        Span<byte> nonce = stackalloc byte[NonceSizeBytes];
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var key = new byte[KeySizeBytes];

        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, key, iterations, HashAlgorithmName.SHA256);

            var output = new byte[HeaderTotalLength + compressed.Length];
            var headerAad = output.AsSpan(0, HeaderAuthDataLength);
            MagicBytes.CopyTo(headerAad[..4]);
            headerAad[4] = formatVersion;
            BinaryPrimitives.WriteInt32BigEndian(headerAad.Slice(5, 4), iterations);
            salt.CopyTo(headerAad.Slice(9, SaltSizeBytes));
            nonce.CopyTo(headerAad.Slice(25, NonceSizeBytes));

            var tagSpan = output.AsSpan(HeaderAuthDataLength, TagSizeBytes);
            var cipherSpan = output.AsSpan(HeaderTotalLength, compressed.Length);

            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, compressed, cipherSpan, tagSpan, headerAad);

            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(compressed);
        }
    }

    internal static byte[] DecryptPayload(ReadOnlySpan<byte> packageBytes, string password)
        => DecryptPayloadWithVersion(packageBytes, password, out _);

    internal static byte[] DecryptPayloadWithVersion(ReadOnlySpan<byte> packageBytes, string password, out byte formatVersion)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Parola boş olamaz.", nameof(password));

        if (packageBytes.Length < HeaderTotalLength)
            throw new InvalidDataException("Geçersiz şifreli yedek dosyası: başlık boyutu yetersiz.");

        var headerAad = packageBytes[..HeaderAuthDataLength];
        if (!headerAad[..4].SequenceEqual(MagicBytes))
            throw new InvalidDataException("Geçersiz şifreli yedek dosyası: beklenmeyen dosya imzası (PFTB).");

        formatVersion = headerAad[4];
        if (formatVersion is not (LegacyFormatVersionV1 or FormatVersion))
            throw new InvalidDataException($"Desteklenmeyen yedek format sürümü: v{formatVersion}.");

        var iterations = BinaryPrimitives.ReadInt32BigEndian(headerAad.Slice(5, 4));
        if (iterations is < MinIterations or > MaxIterations)
            throw new InvalidDataException("Geçersiz anahtar türetme iterasyon sayısı.");

        var salt = headerAad.Slice(9, SaltSizeBytes);
        var nonce = headerAad.Slice(25, NonceSizeBytes);
        var tag = packageBytes.Slice(HeaderAuthDataLength, TagSizeBytes);
        var ciphertext = packageBytes[HeaderTotalLength..];

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var key = new byte[KeySizeBytes];
        var compressed = new byte[ciphertext.Length];

        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, key, iterations, HashAlgorithmName.SHA256);

            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, compressed, headerAad);

            return DecompressGZip(compressed);
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException(
                "Parola hatalı veya yedek dosyası değiştirilmiş/bozulmuş. Canlı veritabanına dokunulmadı.",
                ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(compressed);
        }
    }

    internal static void ValidateExportPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength)
            throw new ArgumentException($"Şifreli yedek parolası en az {MinPasswordLength} karakter olmalıdır.", nameof(password));
    }

    private static List<(string StoredFileName, string FullFilePath)> CollectAttachmentFiles(string snapshotDbPath, string attachmentsDir)
    {
        var files = new List<(string StoredFileName, string FullFilePath)>();
        if (!Directory.Exists(attachmentsDir))
            return files;

        var rootFull = Path.GetFullPath(attachmentsDir);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
            rootFull += Path.DirectorySeparatorChar;

        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = snapshotDbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            conn.Open();
            using var exists = conn.CreateCommand();
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='TransactionAttachments' LIMIT 1;";
            if (exists.ExecuteScalar() is null)
                return files;

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT StoredFileName FROM TransactionAttachments;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var stored = reader.GetString(0).Trim();
                if (!IsSafeSingleFileName(stored) || !AttachmentService.IsSupportedExtension(stored))
                    continue;

                var candidate = Path.GetFullPath(Path.Combine(attachmentsDir, stored));
                if (!candidate.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (File.Exists(candidate))
                    files.Add((stored, candidate));
            }
        }
        catch (SqliteException)
        {
            return files;
        }

        return files;
    }

    private static void ExtractAndVerifyV2Archive(
        byte[] zipBytes,
        string decryptedDbPath,
        string stagedAttachmentsDir,
        List<(string StoredFileName, string StagedPath)> stagedFiles)
    {
        using var zipStream = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);

        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidDataException("Yedek paketi eksik: manifest.json bulunamadı.");
        BackupManifestV2 manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<BackupManifestV2>(ms)
                ?? throw new InvalidDataException("Yedek paketi manifest.json çözümlenemedi.");
        }

        var dbEntry = archive.GetEntry(DbEntryName)
            ?? throw new InvalidDataException("Yedek paketi eksik: database.sqlite bulunamadı.");

        byte[] dbBytes;
        using (var dbStream = dbEntry.Open())
        {
            dbBytes = ReadBoundedEntryBytes(dbStream, MaxDecompressedBytes);
        }

        var actualDbSha = Convert.ToHexString(SHA256.HashData(dbBytes)).ToLowerInvariant();
        if (!string.Equals(actualDbSha, manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Veritabanı SHA-256 doğrulaması başarısız. Arşiv bozulmuş olabilir.");

        File.WriteAllBytes(decryptedDbPath, dbBytes);
        CryptographicOperations.ZeroMemory(dbBytes);

        if (manifest.Attachments.Count > 0)
            Directory.CreateDirectory(stagedAttachmentsDir);

        foreach (var item in manifest.Attachments)
        {
            if (!IsSafeSingleFileName(item.StoredFileName) || !AttachmentService.IsSupportedExtension(item.StoredFileName))
                throw new UnauthorizedAccessException($"Güvenlik ihlali: Geçersiz ek dosya adı ({item.StoredFileName}).");

            var entry = archive.GetEntry($"attachments/{item.StoredFileName}")
                ?? throw new InvalidDataException($"Ek dosya yedek arşivinde eksik: {item.StoredFileName}");

            byte[] attBytes;
            using (var attStream = entry.Open())
            {
                attBytes = ReadBoundedEntryBytes(attStream, AttachmentService.MaxFileSizeBytes);
            }

            var actualAttSha = Convert.ToHexString(SHA256.HashData(attBytes)).ToLowerInvariant();
            if (!string.Equals(actualAttSha, item.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Ek dosya SHA-256 doğrulaması başarısız: {item.StoredFileName}");

            var stagedPath = Path.Combine(stagedAttachmentsDir, item.StoredFileName);
            File.WriteAllBytes(stagedPath, attBytes);
            stagedFiles.Add((item.StoredFileName, stagedPath));
        }
    }

    private static bool IsSafeSingleFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        var trimmed = name.Trim();
        return !trimmed.Contains("..", StringComparison.Ordinal)
            && trimmed.IndexOfAny(['/', '\\', ':']) < 0
            && !Path.IsPathRooted(trimmed)
            && string.Equals(trimmed, Path.GetFileName(trimmed), StringComparison.Ordinal);
    }

    private static byte[] ReadBoundedEntryBytes(Stream stream, long maxBytes)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[65536];
        long total = 0;
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
                break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("Arşiv girdisi izin verilen boyut sınırını aşıyor.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static byte[] CompressGZip(ReadOnlySpan<byte> input)
    {
        using var outputStream = new MemoryStream();
        using (var gzip = new GZipStream(outputStream, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(input);
        }
        return outputStream.ToArray();
    }

    private static byte[] DecompressGZip(byte[] compressed)
    {
        using var inputStream = new MemoryStream(compressed, writable: false);
        using var gzip = new GZipStream(inputStream, CompressionMode.Decompress);
        using var outputStream = new MemoryStream();
        var buffer = new byte[81920];
        long totalRead = 0;

        while (true)
        {
            var read = gzip.Read(buffer, 0, buffer.Length);
            if (read <= 0)
                break;

            totalRead += read;
            if (totalRead > MaxDecompressedBytes)
                throw new InvalidDataException("Yedek paketi izin verilen maksimum boyutu aşıyor.");

            outputStream.Write(buffer, 0, read);
        }

        CryptographicOperations.ZeroMemory(buffer);
        return outputStream.ToArray();
    }

    private static void VerifySqliteSnapshot(string sqlitePath)
    {
        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = sqlitePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            conn.Open();

            using var integrity = conn.CreateCommand();
            integrity.CommandText = "PRAGMA integrity_check;";
            var integrityResult = Convert.ToString(integrity.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Çözülen SQLite veritabanı bütünlük kontrolünden (PRAGMA integrity_check) geçemedi.");

            using var hasTransactions = conn.CreateCommand();
            hasTransactions.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='Transactions' LIMIT 1;";
            if (hasTransactions.ExecuteScalar() is null)
                throw new InvalidDataException("Çözülen veritabanında zorunlu Transactions tablosu bulunamadı.");
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException($"Çözülen dosya geçerli bir SQLite veritabanı değil: {ex.Message}", ex);
        }
    }
}
