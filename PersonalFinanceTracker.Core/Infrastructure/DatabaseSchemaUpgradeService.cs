using System.Globalization;
using System.IO;

namespace PersonalFinanceTracker.Core;

public sealed record DatabaseSchemaUpgradeResult(
    bool WasUpgraded,
    int VersionBefore,
    int VersionAfter,
    string? PreUpgradeBackupPath,
    string StatusMessage);

/// <summary>
/// Safely upgrades older local SQLite databases (schema v0–v3) to the current schema version (v4)
/// after creating an integrity-checked backup and verifying financial snapshot parity.
/// </summary>
internal static class DatabaseSchemaUpgradeService
{
    internal static DatabaseSchemaUpgradeResult EnsureUpToDate(FinanceDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);

        if (!File.Exists(database.PathName))
        {
            return new DatabaseSchemaUpgradeResult(
                WasUpgraded: false,
                VersionBefore: 0,
                VersionAfter: 0,
                PreUpgradeBackupPath: null,
                StatusMessage: "Veritabanı dosyası henüz mevcut değil.");
        }

        int versionBefore;
        using (var readConnection = database.OpenReadOnly())
        {
            using var versionCommand = readConnection.CreateCommand();
            versionCommand.CommandText = "PRAGMA user_version;";
            versionBefore = Convert.ToInt32(versionCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        if (versionBefore == WorkspaceSchemaMigrator.CurrentVersion)
        {
            return new DatabaseSchemaUpgradeResult(
                WasUpgraded: false,
                VersionBefore: versionBefore,
                VersionAfter: versionBefore,
                PreUpgradeBackupPath: null,
                StatusMessage: $"Veritabanı şeması güncel (v{versionBefore}).");
        }

        if (versionBefore < 0 || versionBefore > WorkspaceSchemaMigrator.CurrentVersion)
        {
            throw new InvalidDataException(
                $"Veritabanı şema sürümü {versionBefore} desteklenmiyor (beklenen 0..{WorkspaceSchemaMigrator.CurrentVersion}).");
        }

        var fullPath = Path.GetFullPath(database.PathName);
        var backupPath = new TransactionWriteStore(database).CreateVerifiedBackupForWrite();
        var approval = WorkspaceMigrationApproval.Create(fullPath, $"MIGRATE {fullPath}");

        var currentVersion = versionBefore;
        try
        {
            while (currentVersion < WorkspaceSchemaMigrator.CurrentVersion)
            {
                var stepResult = new WorkspaceSchemaMigrator(database, approval)
                    .MigrateForApprovedApply(approval, backupPath);

                if (stepResult.VersionAfter <= currentVersion)
                    throw new InvalidOperationException("Şema yükseltme adımı ilerleme sağlayamadı.");

                currentVersion = stepResult.VersionAfter;
            }

            using var verifyConnection = database.OpenReadOnly();
            using (var integrity = verifyConnection.CreateCommand())
            {
                integrity.CommandText = "PRAGMA integrity_check;";
                var status = Convert.ToString(integrity.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Yükseltme sonrası bütünlük denetimi başarısız: {status}");
            }

            using (var postVersion = verifyConnection.CreateCommand())
            {
                postVersion.CommandText = "PRAGMA user_version;";
                currentVersion = Convert.ToInt32(postVersion.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            if (currentVersion != WorkspaceSchemaMigrator.CurrentVersion)
                throw new InvalidDataException($"Beklenen şema v{WorkspaceSchemaMigrator.CurrentVersion}, okunan v{currentVersion}.");
        }
        catch (Exception upgradeError)
        {
            try
            {
                new WorkspaceSchemaMigrator(database, approval)
                    .RestoreApprovedBackupAfterValidationFailure(approval, backupPath);
            }
            catch (Exception restoreError)
            {
                throw new AggregateException(
                    "Otomatik şema yükseltme başarısız oldu ve doğrulanmış ön-yedek geri yüklenemedi.",
                    upgradeError,
                    restoreError);
            }

            throw new InvalidOperationException(
                $"Veritabanı şeması v{versionBefore} -> v{WorkspaceSchemaMigrator.CurrentVersion} yükseltilemedi; verileriniz güvenlik yedeğinden birebir geri yüklendi.\n\n{upgradeError.Message}",
                upgradeError);
        }

        return new DatabaseSchemaUpgradeResult(
            WasUpgraded: true,
            VersionBefore: versionBefore,
            VersionAfter: currentVersion,
            PreUpgradeBackupPath: backupPath,
            StatusMessage: $"Veritabanı şeması otomatik olarak v{versionBefore} -> v{currentVersion} sürümüne yükseltildi.");
    }
}
