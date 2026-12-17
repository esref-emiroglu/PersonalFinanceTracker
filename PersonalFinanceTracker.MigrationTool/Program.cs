using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Cryptography;
using PersonalFinanceTracker.Core;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.MigrationTool;

internal static class MigrationToolRunner
{
    internal static int Run(string[] args)
    {
        try
        {
            var mode = args.Length == 0 ? "preview" : args[0].ToLowerInvariant();
            var path = ReadOption(args, "--database") ?? FinanceDatabase.DefaultPath;
            switch (mode)
            {
                case "preview":
                    RunPreview(path);
                    return 0;
                case "prepare":
                    RunPrepare(path);
                    return 0;
                case "verify":
                    RunVerify(path, ReadOption(args, "--backup") ?? throw new ArgumentException("verify için --backup yolu zorunludur."));
                    return 0;
                case "apply":
                    RunApply(path);
                    return 0;
                default:
                    Console.Error.WriteLine("Kullanım: preview [--database <tam-yol>] | prepare [--database <tam-yol>] | apply --database <tam-yol> | verify --database <tam-yol> --backup <eski-yedek>");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"İŞLEM DURDURULDU: {ex}");
            return 1;
        }
    }

    private static void RunPreview(string path)
    {
        path = Path.GetFullPath(path);
        var sourceStateBefore = CaptureFileState(path);
        var source = FinanceDatabase.ForReadOnlySource(path);
        var before = ReadReport(source, requireLegacy: true);
        PrintReport("GERÇEK VERİTABANI / SALT OKUNUR ÖNİZLEME", path, before);

        var rehearsalRoot = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-MigrationPreview", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rehearsalRoot);
        var rehearsalPath = Path.Combine(rehearsalRoot, "transactions-preview.db");
        if (PathsEqual(path, rehearsalPath)) throw new InvalidOperationException("Önizleme kopyası kaynak dosyayla aynı dosya olamaz.");

        using (var sourceConnection = source.OpenReadOnly())
        {
            using var target = FinanceDatabase.ForTest(rehearsalPath, rehearsalRoot).CreateTestDatabase();
            sourceConnection.BackupDatabase(target);
        }

        var rehearsal = FinanceDatabase.ForTest(rehearsalPath, rehearsalRoot);
        var copied = ReadReport(rehearsal, requireLegacy: true);
        if (!Equivalent(before, copied)) throw new InvalidDataException("Önizleme kopyası kaynak veritabanıyla eşleşmiyor.");
        var initialVersion = copied.SchemaVersion;
        var migration = MigrateTestCopy(rehearsal);
        var after = ReadReport(rehearsal, requireLegacy: false);
        if (!Equivalent(before, after)) throw new InvalidDataException("Geçiş provasında kayıtlar veya finansal toplamlar değişti.");
        if (CaptureFileState(path) != sourceStateBefore)
            throw new InvalidDataException("Önizleme sırasında kaynak DB, WAL veya SHM dosyalarının durumu değişti.");

        Console.WriteLine();
        Console.WriteLine("GEÇİŞ PROVASI: BAŞARILI");
        Console.WriteLine($"Test kopyası: {rehearsalPath}");
        Console.WriteLine($"Şema: {initialVersion} -> {migration.VersionAfter}");
        Console.WriteLine("Kayıt sayıları ve finansal toplamlar geçiş öncesi/sonrası aynı.");
        Console.WriteLine("Kaynak DB/WAL/SHM SHA-256 ve varlık durumu değişmedi.");
    }

    private static void RunApply(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("Belirtilen mevcut veritabanı bulunamadı.", path);
        EnsureNoDatabaseUsers(path);
        var database = FinanceDatabase.ForReadOnlySource(path);
        var preflight = ReadReport(database, requireLegacy: true);
        PrintReport("APPLY ÖN KONTROLÜ", path, preflight);
        Console.WriteLine("WAL: " + (File.Exists(path + "-wal") ? "var" : "yok") + " | SHM: " + (File.Exists(path + "-shm") ? "var" : "yok"));

        var backupPath = new TransactionWriteStore(database).CreateVerifiedBackupForWrite();
        var backupReport = ReadReport(FinanceDatabase.ForReadOnlySource(backupPath), requireLegacy: true);
        if (!Equivalent(preflight, backupReport)) throw new InvalidDataException("Yedek doğrulaması kaynak veritabanıyla eşleşmedi; APPLY yapılmadı.");
        Console.WriteLine($"Doğrulanmış kalıcı yedek: {backupPath}");
        Console.WriteLine("Gerçek APPLY için tam olarak aşağıdaki ifadeyi yazın:");
        var expected = $"MIGRATE {path}";
        Console.WriteLine(expected);
        Console.Write("> ");
        var approvalText = Console.ReadLine();
        if (!string.Equals(approvalText, expected, StringComparison.Ordinal))
        {
            Console.WriteLine("Onay verilmedi. Veritabanı değiştirilmedi; oluşturulan yedek korundu.");
            return;
        }

        var approval = WorkspaceMigrationApproval.Create(path, approvalText);
        var result = ExecuteWithRestoreOnFailure(database, approval, backupPath, () =>
        {
            var migration = MigrateApproved(database, approval, backupPath);
            var after = ReadReport(database, requireLegacy: false);
            if (!Equivalent(preflight, after))
                throw new InvalidDataException("Geçiş sonrası tam veri karşılaştırması başarısız oldu.");
            return migration;
        });
        Console.WriteLine($"APPLY BAŞARILI. Şema {result.VersionBefore} -> {result.VersionAfter}; yedek: {backupPath}");
    }

    internal static T ExecuteWithRestoreOnFailure<T>(
        FinanceDatabase database,
        WorkspaceMigrationApproval approval,
        string verifiedBackupPath,
        Func<T> migrationAndValidation)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentException.ThrowIfNullOrWhiteSpace(verifiedBackupPath);
        ArgumentNullException.ThrowIfNull(migrationAndValidation);

        try
        {
            return migrationAndValidation();
        }
        catch (Exception migrationError)
        {
            try
            {
                new WorkspaceSchemaMigrator(database, approval)
                    .RestoreApprovedBackupAfterValidationFailure(approval, verifiedBackupPath);
            }
            catch (Exception restoreError)
            {
                throw new AggregateException(
                    "Migration başarısız oldu ve doğrulanmış yedeğin geri yüklenmesi de başarısız oldu.",
                    migrationError,
                    restoreError);
            }

            throw new InvalidOperationException(
                "Migration başarısız oldu; doğrulanmış yedek geri yüklendi.", migrationError);
        }
    }

    private static void RunPrepare(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("Gerçek veritabanı bulunamadı.", path);
        EnsureNoDatabaseUsers(path);

        var source = FinanceDatabase.ForReadOnlySource(path);
        var sourceStateBefore = CaptureFileState(path);
        var before = ReadReport(source, requireLegacy: true);
        PrintReport("YEDEK ÖNCESİ / SALT OKUNUR", path, before);
        PrintWalState(sourceStateBefore);

        var backupPath = new TransactionWriteStore(source).CreateVerifiedBackupForWrite();
        if (PathsEqual(path, backupPath) || !Path.GetFullPath(backupPath).StartsWith(
                Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "Backups")) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Kalıcı yedek gerçek DB'den ayrı Backups klasöründe değil.");
        var backupReport = ReadReport(FinanceDatabase.ForReadOnlySource(backupPath), requireLegacy: true);
        if (!Equivalent(before, backupReport)) throw new InvalidDataException("Kalıcı yedek kaynak veritabanıyla eşleşmiyor.");
        var backupInfo = new FileInfo(backupPath);
        var backupHash = HashFile(backupPath);

        var migrationRoot = CreateTemporaryRoot("MigrationFromBackup");
        var migrationCopyPath = Path.Combine(migrationRoot, "transactions-migration-test.db");
        CopyDatabaseOnline(backupPath, migrationCopyPath, migrationRoot);
        var migrationDb = FinanceDatabase.ForTest(migrationCopyPath, migrationRoot);
        var rehearsalBefore = ReadReport(migrationDb, requireLegacy: true);
        if (!Equivalent(backupReport, rehearsalBefore)) throw new InvalidDataException("Migration prova kopyası yedekle eşleşmiyor.");
        var migrationResult = MigrateTestCopy(migrationDb);
        var rehearsalAfter = ReadReport(migrationDb, requireLegacy: false);
        if (!Equivalent(rehearsalBefore, rehearsalAfter)) throw new InvalidDataException("Migration provasında kayıt veya finansal toplam değişti.");

        var restoreRoot = CreateTemporaryRoot("RestoreFromBackup");
        var restoredPath = Path.Combine(restoreRoot, "transactions-restore-test.db");
        CopyDatabaseOnline(backupPath, restoredPath, restoreRoot);
        var restored = ReadReport(FinanceDatabase.ForTest(restoredPath, restoreRoot), requireLegacy: true);
        if (!Equivalent(backupReport, restored)) throw new InvalidDataException("Geri yükleme provası yedekle eşleşmiyor.");

        var final = ReadReport(source, requireLegacy: true);
        var sourceStateAfter = CaptureFileState(path);
        if (!Equivalent(before, final) || sourceStateBefore != sourceStateAfter)
            throw new InvalidDataException("Hazırlık sırasında gerçek veritabanının mantıksal verisi veya dosya özeti değişti.");

        Console.WriteLine("\nKALICI YEDEK: DOĞRULANDI");
        Console.WriteLine($"Yedek yolu: {backupPath}");
        Console.WriteLine($"Yedek boyutu: {backupInfo.Length:N0} bayt");
        Console.WriteLine($"Yedek SHA-256: {backupHash}");
        Console.WriteLine("Yedek integrity_check: ok; kayıtlar ve toplamlar kaynakla aynı.");
        Console.WriteLine($"Yedekten migration provası: {rehearsalBefore.SchemaVersion} -> {migrationResult.VersionAfter}, başarılı.");
        Console.WriteLine($"Migration prova kopyası: {migrationCopyPath}");
        Console.WriteLine($"Geri yükleme provası: başarılı; test kopyası: {restoredPath}");
        Console.WriteLine("Gerçek veritabanı şema sürümü, kayıtları, toplamları ve ana/WAL/SHM dosya özetleri değişmedi.");
        Console.WriteLine("GERÇEK MIGRATION UYGULANMADI.");
    }

    private static void RunVerify(string path, string backupPath)
    {
        path = Path.GetFullPath(path);
        backupPath = Path.GetFullPath(backupPath);
        if (PathsEqual(path, backupPath)) throw new InvalidOperationException("Doğrulama yedeği hedef veritabanıyla aynı dosya olamaz.");
        var current = ReadReport(FinanceDatabase.ForReadOnlySource(path), requireLegacy: false);
        var before = ReadReport(FinanceDatabase.ForReadOnlySource(backupPath), requireLegacy: true);
        if (!Equivalent(before, current)) throw new InvalidDataException("Migration öncesi ve sonrası kayıt kimlikleri veya alanları farklı.");

        using var connection = FinanceDatabase.ForReadOnlySource(path).OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM Workspaces WHERE Id=1 AND Name='Kişisel' AND Type='Personal'),
                (SELECT COUNT(*) FROM Transactions WHERE WorkspaceId<>1),
                (SELECT COUNT(*) FROM MonthlyBudgets WHERE WorkspaceId<>1),
                (SELECT COUNT(*) FROM SavingsGoals WHERE WorkspaceId<>1),
                (SELECT COUNT(*) FROM Workspaces);
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) != 1 || reader.GetInt64(1) != 0 || reader.GetInt64(2) != 0
            || reader.GetInt64(3) != 0 || reader.GetInt64(4) != 1)
            throw new InvalidDataException("Varsayılan Kişisel çalışma alanı veya kayıt atamaları doğrulanamadı.");

        PrintReport("MIGRATION SONRASI / SALT OKUNUR DOĞRULAMA", path, current);
        Console.WriteLine("Varsayılan Kişisel çalışma alanı: mevcut; işlem/bütçe/hedef kayıtlarının tamamı bu alana bağlı.");
        Console.WriteLine("Yedek ile tüm eski kayıt kimlikleri ve finansal alanlar eşleşiyor.");
        Console.WriteLine("Migration sonrası doğrulama: BAŞARILI.");
    }

    private static string CreateTemporaryRoot(string suffix)
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-" + suffix, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void CopyDatabaseOnline(string sourcePath, string destinationPath, string testRoot)
    {
        if (PathsEqual(sourcePath, destinationPath)) throw new InvalidOperationException("Kaynak ve test kopyası aynı dosya olamaz.");
        var source = FinanceDatabase.ForReadOnlySource(sourcePath);
        using var sourceConnection = source.OpenReadOnly();
        using var destination = FinanceDatabase.ForTest(destinationPath, testRoot).CreateTestDatabase();
        sourceConnection.BackupDatabase(destination);
    }

    private static SourceFileState CaptureFileState(string path) => new(
        HashFile(path), HashOptionalFile(path + "-wal"), HashOptionalFile(path + "-shm"));
    private static string? HashOptionalFile(string path) => File.Exists(path) ? HashFile(path) : null;
    private static void PrintWalState(SourceFileState state) =>
        Console.WriteLine($"Ana DB SHA-256: {state.DatabaseHash}\nWAL: {(state.WalHash is null ? "yok" : state.WalHash)}\nSHM: {(state.ShmHash is null ? "yok" : state.ShmHash)}");

    private static bool IsApplicationRunning() => Process.GetProcesses().Any(process =>
    {
        try { return process.ProcessName.Equals("PersonalFinanceTracker", StringComparison.OrdinalIgnoreCase)
            || process.ProcessName.Equals("PersonalFinanceTracker.Wpf", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    });

    internal static void EnsureNoDatabaseUsers(string databasePath)
    {
        if (IsApplicationRunning())
            throw new InvalidOperationException("PersonalFinanceTracker uygulaması açık. Hiçbir uygulama zorla kapatılmadı; önce kendiniz kapatıp yeniden deneyin.");

        var resources = new[] { databasePath, databasePath + "-wal", databasePath + "-shm" }
            .Where(File.Exists).ToArray();
        var sessionKey = new StringBuilder(33);
        var result = RmStartSession(out var session, 0, sessionKey);
        if (result != 0) throw new IOException($"Veritabanı kullanım denetimi başlatılamadı (Restart Manager kodu {result}).");
        try
        {
            result = RmRegisterResources(session, (uint)resources.Length, resources, 0, null, 0, null);
            if (result != 0) throw new IOException($"Veritabanı dosya kullanım denetimi yapılamadı (kod {result}).");

            uint needed = 0, count = 0, rebootReasons = 0;
            result = RmGetList(session, out needed, ref count, null, ref rebootReasons);
            if (result == 234)
            {
                var processes = new RmProcessInfo[needed];
                count = needed;
                result = RmGetList(session, out needed, ref count, processes, ref rebootReasons);
                if (result != 0) throw new IOException($"Veritabanı kullanım durumu doğrulanamadı (kod {result}).");
                if (count > 0)
                    throw new InvalidOperationException("Veritabanını kullanan başka işlem(ler) açık: "
                        + string.Join(", ", processes.Take((int)count).Select(p => $"{p.Process.ProcessId}: {p.ApplicationName}"))
                        + ". Hiçbir işlem sonlandırılmadı.");
            }
            else if (result != 0)
            {
                throw new IOException($"Veritabanı kullanım durumu doğrulanamadı (kod {result}).");
            }
        }
        finally { RmEndSession(session); }
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint sessionHandle, int sessionFlags, StringBuilder sessionKey);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint sessionHandle, uint fileCount, string[] fileNames,
        uint applicationCount, [In] RmUniqueProcess[]? applications, uint serviceCount, string[]? serviceNames);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmGetList(uint sessionHandle, out uint processInfoNeeded, ref uint processInfoCount,
        [In, Out] RmProcessInfo[]? affectedApplications, ref uint rebootReasons);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint sessionHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess { internal int ProcessId; internal System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }
    private enum RmAppType { Unknown, MainWindow, OtherWindow, Service, Explorer, Console, Critical }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        internal RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string ApplicationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string ServiceShortName;
        internal RmAppType ApplicationType;
        internal uint AppStatus;
        internal uint TerminalSessionId;
        [MarshalAs(UnmanagedType.Bool)] internal bool Restartable;
    }

    private static MigrationReport ReadReport(FinanceDatabase database, bool requireLegacy)
    {
        using var connection = database.OpenReadOnly();
        var integrity = ScalarString(connection, "PRAGMA integrity_check;");
        if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SQLite integrity_check başarısız: {integrity}");
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (requireLegacy && version is not 0 and not 1) throw new InvalidDataException($"Yalnızca desteklenen şema 0 veya 1 kabul edilir; bulunan: {version}.");
        if (!requireLegacy && version != WorkspaceSchemaMigrator.CurrentVersion)
            throw new InvalidDataException($"Beklenen şema {WorkspaceSchemaMigrator.CurrentVersion}, bulunan {version}.");
        var present = ValidateLegacyTables(connection);
        var rows = new List<string>();
        if (present) {
            AddRows(connection, rows, "Transactions", "SELECT Id, Type, Description, Amount, Category, TransactionDate FROM Transactions ORDER BY Id;");
            AddRows(connection, rows, "MonthlyBudgets", "SELECT Id, Category, Year, Month, LimitAmount FROM MonthlyBudgets ORDER BY Id;");
            AddRows(connection, rows, "SavingsGoals", "SELECT Id, Name, TargetAmount, SavedAmount, CreatedAt FROM SavingsGoals ORDER BY Id;");
        }
        var report = BuildReport(rows);
        return report with { SchemaVersion = version, Integrity = integrity };
    }

    private static WorkspaceMigrationResult MigrateTestCopy(FinanceDatabase database)
    {
        WorkspaceMigrationResult? result = null;
        while (true)
        {
            int version;
            using (var connection = database.OpenReadOnly())
            using (var command = connection.CreateCommand()) { command.CommandText = "PRAGMA user_version;"; version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture); }
            if (version == WorkspaceSchemaMigrator.CurrentVersion)
                return result ?? new WorkspaceSchemaMigrator(database).MigrateForTest();
            result = new WorkspaceSchemaMigrator(database).MigrateForTest();
        }
    }

    private static WorkspaceMigrationResult MigrateApproved(FinanceDatabase database, WorkspaceMigrationApproval approval, string backupPath)
    {
        WorkspaceMigrationResult? result = null;
        while (true)
        {
            int version;
            using (var connection = database.OpenReadOnly())
            using (var command = connection.CreateCommand()) { command.CommandText = "PRAGMA user_version;"; version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture); }
            if (version == WorkspaceSchemaMigrator.CurrentVersion)
                return result ?? new WorkspaceSchemaMigrator(database, approval).MigrateForApprovedApply(approval, backupPath);
            result = new WorkspaceSchemaMigrator(database, approval).MigrateForApprovedApply(approval, backupPath);
        }
    }

    private static MigrationReport BuildReport(IReadOnlyList<string> rows)
    {
        var transactions = rows.Where(row => row.StartsWith("Transactions|", StringComparison.Ordinal)).ToArray();
        var budgets = rows.Where(row => row.StartsWith("MonthlyBudgets|", StringComparison.Ordinal)).ToArray();
        var goals = rows.Where(row => row.StartsWith("SavingsGoals|", StringComparison.Ordinal)).ToArray();
        decimal income = 0m, expenses = 0m, budgetTotal = 0m, targetTotal = 0m, savedTotal = 0m;
        foreach (var row in transactions)
        {
            var cols = row.Split('|'); var amount = decimal.Parse(cols[4], CultureInfo.InvariantCulture);
            if (cols[2] == "Gelir") income += amount; else if (cols[2] == "Gider") expenses += amount;
        }
        foreach (var row in budgets) budgetTotal += decimal.Parse(row.Split('|')[5], CultureInfo.InvariantCulture);
        foreach (var row in goals) { var c = row.Split('|'); targetTotal += decimal.Parse(c[3], CultureInfo.InvariantCulture); savedTotal += decimal.Parse(c[4], CultureInfo.InvariantCulture); }
        return new MigrationReport(0, "ok", transactions.Length, income, expenses, budgets.Length, budgetTotal, goals.Length, targetTotal, savedTotal, rows.ToArray());
    }

    private static void AddRows(SqliteConnection connection, ICollection<string> output, string table, string sql)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var values = new string[reader.FieldCount];
            for (var i = 0; i < values.Length; i++) values[i] = reader.IsDBNull(i) ? "<NULL>" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            output.Add(table + "|" + string.Join('|', values));
        }
    }

    private static bool ValidateLegacyTables(SqliteConnection connection)
    {
        var definitions = new[] {
            ("Transactions", new[] { "Id", "Type", "Description", "Amount", "Category", "TransactionDate" }),
            ("MonthlyBudgets", new[] { "Id", "Category", "Year", "Month", "LimitAmount" }),
            ("SavingsGoals", new[] { "Id", "Name", "TargetAmount", "SavedAmount", "CreatedAt" }) };
        var tablePresence = definitions.Select(item => Exists(connection, item.Item1)).ToArray();
        if (tablePresence.All(isPresent => !isPresent)) return false;
        if (tablePresence.Any(isPresent => !isPresent))
            throw new InvalidDataException("Desteklenmeyen eski şema: işlem, bütçe ve hedef tablolarının yalnızca bir kısmı bulunuyor.");

        foreach (var (table, required) in definitions)
        {
            using var info = connection.CreateCommand(); info.CommandText = $"PRAGMA table_info({table});";
            using var reader = info.ExecuteReader(); var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) actual.Add(reader.GetString(1));
            var missing = required.Where(column => !actual.Contains(column)).ToArray();
            if (missing.Length > 0) throw new InvalidDataException($"Desteklenmeyen eski şema: {table} kolonları eksik ({string.Join(", ", missing)}).");
        }
        return true;
    }

    private static bool Exists(SqliteConnection connection, string table)
    {
        using var exists = connection.CreateCommand(); exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name;"; exists.Parameters.AddWithValue("$name", table);
        return exists.ExecuteScalar() is not null;
    }

    private static object? Scalar(SqliteConnection connection, string sql) { using var command = connection.CreateCommand(); command.CommandText = sql; return command.ExecuteScalar(); }
    private static string ScalarString(SqliteConnection connection, string sql) => Convert.ToString(Scalar(connection, sql), CultureInfo.InvariantCulture) ?? "";
    private static string HashFile(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    private static bool PathsEqual(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    private static bool Equivalent(MigrationReport a, MigrationReport b) =>
        a.TransactionCount == b.TransactionCount && a.IncomeTotal == b.IncomeTotal && a.ExpenseTotal == b.ExpenseTotal
        && a.BudgetCount == b.BudgetCount && a.BudgetLimitTotal == b.BudgetLimitTotal
        && a.GoalCount == b.GoalCount && a.SavingsTargetTotal == b.SavingsTargetTotal && a.SavingsSavedTotal == b.SavingsSavedTotal
        && a.Rows.SequenceEqual(b.Rows, StringComparer.Ordinal);
    private static string? ReadOption(string[] args, string option) { var i = Array.IndexOf(args, option); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

    private static void PrintReport(string title, string path, MigrationReport report)
    {
        Console.WriteLine($"\n{title}\nDosya: {path}\nŞema sürümü: {report.SchemaVersion}\nBütünlük: {report.Integrity}");
        Console.WriteLine($"İşlemler: {report.TransactionCount} | Gelir: {report.IncomeTotal:N2} TL | Gider: {report.ExpenseTotal:N2} TL");
        Console.WriteLine($"Bütçeler: {report.BudgetCount} | Limit toplamı: {report.BudgetLimitTotal:N2} TL");
        Console.WriteLine($"Birikim hedefleri: {report.GoalCount} | Hedef: {report.SavingsTargetTotal:N2} TL | Biriken: {report.SavingsSavedTotal:N2} TL");
    }

    private sealed record MigrationReport(int SchemaVersion, string Integrity, int TransactionCount, decimal IncomeTotal,
        decimal ExpenseTotal, int BudgetCount, decimal BudgetLimitTotal, int GoalCount, decimal SavingsTargetTotal,
        decimal SavingsSavedTotal, IReadOnlyList<string> Rows);
    private sealed record SourceFileState(string DatabaseHash, string? WalHash, string? ShmHash);
}
