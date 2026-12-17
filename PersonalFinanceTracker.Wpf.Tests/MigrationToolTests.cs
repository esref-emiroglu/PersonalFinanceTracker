using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PersonalFinanceTracker.MigrationTool;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[CollectionDefinition("Migration tool console tests", DisableParallelization = true)]
public sealed class MigrationToolConsoleCollection { }

[Collection("Migration tool console tests")]
public sealed class MigrationToolTests
{
    private static readonly object ConsoleLock = new();

    [Fact]
    public void Preview_LeavesSourceUnchanged_AndMigratesAnIsolatedCopy()
    {
        using var fixture = new LegacyDatabaseFixture();
        var before = CaptureFileState(fixture.DatabasePath);
        var oldOut = Console.Out;
        var output = new StringWriter(CultureInfo.InvariantCulture);
        lock (ConsoleLock)
        {
            try { Console.SetOut(output); Assert.Equal(0, MigrationToolRunner.Run(["preview", "--database", fixture.DatabasePath])); }
            finally { Console.SetOut(oldOut); }
        }
        Assert.Equal(before, CaptureFileState(fixture.DatabasePath));
        Assert.Contains("GEÇİŞ PROVASI: BAŞARILI", output.ToString());
        Assert.Contains("Şema: 0 -> 4", output.ToString());
    }

    [Fact]
    public void ApplyWithoutExactConfirmation_DoesNotMigrateSource()
    {
        using var fixture = new LegacyDatabaseFixture();
        var before = Hash(fixture.DatabasePath);
        var oldOut = Console.Out; var oldIn = Console.In;
        lock (ConsoleLock)
        {
            try
            {
                Console.SetOut(new StringWriter(CultureInfo.InvariantCulture));
                Console.SetIn(new StringReader("onaylamıyorum\n"));
                Assert.Equal(0, MigrationToolRunner.Run(["apply", "--database", fixture.DatabasePath]));
            }
            finally { Console.SetOut(oldOut); Console.SetIn(oldIn); }
        }
        Assert.Equal(before, Hash(fixture.DatabasePath));
        Assert.Equal(0, GetVersion(fixture.DatabasePath));
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.Root, "Backups"), "transactions-*.db"));
    }

    [Fact]
    public void ApplyWithExactPathConfirmation_MigratesOnlyTheExplicitTemporaryDatabase()
    {
        using var fixture = new LegacyDatabaseFixture();
        var fullPath = Path.GetFullPath(fixture.DatabasePath);
        var oldOut = Console.Out; var oldIn = Console.In;
        lock (ConsoleLock)
        {
            try
            {
                Console.SetOut(new StringWriter(CultureInfo.InvariantCulture));
                Console.SetIn(new StringReader($"MIGRATE {fullPath}\n"));
                Assert.Equal(0, MigrationToolRunner.Run(["apply", "--database", fullPath]));
            }
            finally { Console.SetOut(oldOut); Console.SetIn(oldIn); }
        }

        Assert.Equal(4, GetVersion(fullPath));
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.Root, "Backups"), "transactions-*.db"));
        using var connection = OpenReadOnly(fullPath);
        using var command = connection.CreateCommand(); command.CommandText = "SELECT Id, Amount, WorkspaceId FROM Transactions ORDER BY Id;";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read()); Assert.Equal(7, reader.GetInt32(0)); Assert.Equal("1234.50", reader.GetString(1)); Assert.Equal(1, reader.GetInt32(2));
        Assert.True(reader.Read()); Assert.Equal(8, reader.GetInt32(0)); Assert.Equal(1, reader.GetInt32(2));
        Assert.False(reader.Read());
    }

    [Fact]
    public void MultiStepApplyFailure_RestoresSchemaZeroBackupAfterFirstStepCommitted()
    {
        using var fixture = new LegacyDatabaseFixture();
        var database = FinanceDatabase.ForReadOnlySource(fixture.DatabasePath);
        var before = ReadLegacyRows(fixture.DatabasePath);
        var backupPath = new TransactionWriteStore(database).CreateVerifiedBackupForWrite();
        var fullPath = Path.GetFullPath(fixture.DatabasePath);
        var approval = WorkspaceMigrationApproval.Create(fullPath, $"MIGRATE {fullPath}");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MigrationToolRunner.ExecuteWithRestoreOnFailure(database, approval, backupPath, () =>
            {
                var firstStep = new WorkspaceSchemaMigrator(database, approval)
                    .MigrateForApprovedApply(approval, backupPath);
                Assert.Equal(0, firstStep.VersionBefore);
                Assert.Equal(1, firstStep.VersionAfter);

                return new WorkspaceSchemaMigrator(database, approval)
                    .MigrateForApprovedApply(
                        approval,
                        backupPath,
                        () => throw new InvalidOperationException("Kontrollü ikinci adım hatası."));
            }));

        Assert.Contains("yedek geri yüklendi", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, ReadLegacyRows(fixture.DatabasePath));
        Assert.Equal(0, GetVersion(fixture.DatabasePath));
        using var restored = OpenReadOnly(fixture.DatabasePath);
        using (var integrity = restored.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar(), CultureInfo.InvariantCulture));
        }
        using (var foreignKeys = restored.CreateCommand())
        {
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var reader = foreignKeys.ExecuteReader();
            Assert.False(reader.Read());
        }
    }

    [Fact]
    public void OnlineBackup_IncludesCommittedRowsFromAnActiveWalFile()
    {
        using var fixture = new LegacyDatabaseFixture();
        using var writer = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.DatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        writer.Open();
        using (var journalMode = writer.CreateCommand())
        {
            journalMode.CommandText = "PRAGMA journal_mode=WAL;";
            Assert.Equal("wal", Convert.ToString(journalMode.ExecuteScalar(), CultureInfo.InvariantCulture));
        }
        using (var insert = writer.CreateCommand())
        {
            insert.CommandText = "INSERT INTO Transactions VALUES (9, 'Gelir', 'WAL içindeki kayıt', '88.25', 'Test', '2026-11-03');";
            insert.ExecuteNonQuery();
        }

        Assert.True(File.Exists(fixture.DatabasePath + "-wal"), "Test için aktif WAL dosyası oluşmadı.");
        var copyPath = Path.Combine(fixture.Root, "online-backup.db");
        var copy = FinanceDatabase.ForTest(copyPath, fixture.Root);
        using (var source = FinanceDatabase.ForReadOnlySource(fixture.DatabasePath).OpenReadOnly())
        using (var destination = copy.CreateTestDatabase())
            source.BackupDatabase(destination);

        using var backup = copy.OpenReadOnly();
        using var read = backup.CreateCommand();
        read.CommandText = "SELECT COUNT(*) FROM Transactions WHERE Id=9 AND Description='WAL içindeki kayıt' AND Amount='88.25';";
        Assert.Equal(1L, Convert.ToInt64(read.ExecuteScalar(), CultureInfo.InvariantCulture));
        using var integrity = backup.CreateCommand();
        integrity.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Apply_RejectsUnsupportedVersionBeforeBackup()
    {
        using var fixture = new LegacyDatabaseFixture();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.DatabasePath,
            Pooling = false
        }.ToString()))
        { connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA user_version=99;"; command.ExecuteNonQuery(); }
        var oldOut = Console.Out;
        lock (ConsoleLock)
        {
            try { Console.SetOut(new StringWriter(CultureInfo.InvariantCulture)); Assert.Equal(1, MigrationToolRunner.Run(["apply", "--database", fixture.DatabasePath])); }
            finally { Console.SetOut(oldOut); }
        }
        Assert.Empty(Directory.GetFiles(fixture.Root, "transactions-*.db", SearchOption.AllDirectories));
    }

    [Fact]
    public void Prepare_CreatesPersistentBackupAndVerifiesMigrationAndRestoreCopies()
    {
        using var fixture = new LegacyDatabaseFixture();
        var before = Hash(fixture.DatabasePath);
        var oldOut = Console.Out; var output = new StringWriter(CultureInfo.InvariantCulture);
        lock (ConsoleLock)
        {
            try { Console.SetOut(output); Assert.Equal(0, MigrationToolRunner.Run(["prepare", "--database", fixture.DatabasePath])); }
            finally { Console.SetOut(oldOut); }
        }
        Assert.Equal(before, Hash(fixture.DatabasePath));
        Assert.Contains("KALICI YEDEK: DOĞRULANDI", output.ToString());
        Assert.Contains("Geri yükleme provası: başarılı", output.ToString());
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.Root, "Backups"), "transactions-*.db"));
    }

    [Fact]
    public void Prepare_StopsWhenPersistentBackupCannotBeCreated()
    {
        using var fixture = new LegacyDatabaseFixture();
        var before = Hash(fixture.DatabasePath);
        File.WriteAllText(Path.Combine(fixture.Root, "Backups"), "block directory creation");
        var oldOut = Console.Out;
        lock (ConsoleLock)
        {
            try { Console.SetOut(new StringWriter(CultureInfo.InvariantCulture)); Assert.Equal(1, MigrationToolRunner.Run(["prepare", "--database", fixture.DatabasePath])); }
            finally { Console.SetOut(oldOut); }
        }
        Assert.Equal(before, Hash(fixture.DatabasePath));
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open(); return connection;
    }
    private static int GetVersion(string path) { using var connection = OpenReadOnly(path); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA user_version;"; return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture); }
    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    private static (string Database, string? Wal, string? Shm) CaptureFileState(string path) =>
        (Hash(path), File.Exists(path + "-wal") ? Hash(path + "-wal") : null, File.Exists(path + "-shm") ? Hash(path + "-shm") : null);

    private static string[] ReadLegacyRows(string path)
    {
        using var connection = OpenReadOnly(path);
        var rows = new System.Collections.Generic.List<string>();
        foreach (var sql in new[]
        {
            "SELECT Id, Type, Description, Amount, Category, TransactionDate FROM Transactions ORDER BY Id;",
            "SELECT Id, Category, Year, Month, LimitAmount FROM MonthlyBudgets ORDER BY Id;",
            "SELECT Id, Name, TargetAmount, SavedAmount, CreatedAt FROM SavingsGoals ORDER BY Id;"
        })
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var values = new string[reader.FieldCount];
                for (var index = 0; index < reader.FieldCount; index++)
                    values[index] = Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture) ?? "<null>";
                rows.Add(string.Join("|", values));
            }
        }
        return rows.ToArray();
    }

    private sealed class LegacyDatabaseFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.MigrationTool.Tests", Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(Root, "transactions.db");
        public LegacyDatabaseFixture()
        {
            Directory.CreateDirectory(Root);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE Transactions (Id INTEGER PRIMARY KEY, Type TEXT NOT NULL, Description TEXT NOT NULL, Amount TEXT NOT NULL, Category TEXT NOT NULL, TransactionDate TEXT NOT NULL);
                CREATE TABLE MonthlyBudgets (Id INTEGER PRIMARY KEY, Category TEXT NOT NULL, Year INTEGER NOT NULL, Month INTEGER NOT NULL, LimitAmount TEXT NOT NULL);
                CREATE TABLE SavingsGoals (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, TargetAmount TEXT NOT NULL, SavedAmount TEXT NOT NULL, CreatedAt TEXT NOT NULL);
                INSERT INTO Transactions VALUES (7, 'Gelir', 'Test geliri', '1234.50', 'Maaş', '2026-11-01');
                INSERT INTO Transactions VALUES (8, 'Gider', 'Test gider', '234.50', 'Market', '2026-11-02');
                INSERT INTO MonthlyBudgets VALUES (3, 'Market', 2026, 11, '5000');
                INSERT INTO SavingsGoals VALUES (4, 'Test hedef', '10000', '2500', '2026-11-01');
                PRAGMA user_version=0;
                """;
            command.ExecuteNonQuery();
        }
        public void Dispose() { try { Directory.Delete(Root, recursive: true); } catch (IOException) { } }
    }
}
