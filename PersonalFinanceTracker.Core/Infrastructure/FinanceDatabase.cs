using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>Centralizes the local database path and SQLite connection modes.</summary>
internal sealed class FinanceDatabase
{
    internal const string TestRootEnvironmentVariable = "PERSONAL_FINANCE_TRACKER_TEST_DB_ROOT";
    internal const string TestPathEnvironmentVariable = "PERSONAL_FINANCE_TRACKER_TEST_DB_PATH";

    private readonly string _path;
    private readonly bool _isTestDatabase;

    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PersonalFinanceTracker", "transactions.db");

    internal static bool TestDatabaseOverrideRequested =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TestRootEnvironmentVariable))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TestPathEnvironmentVariable));

    internal string PathName => _path;
    internal bool IsTestDatabase => _isTestDatabase;

    internal bool SupportsWorkspaceSchema()
    {
        if (!File.Exists(_path))
            return false;

        using var connection = OpenReadOnly();
        var version = ReadUserVersion(connection);
        return ValidateWorkspaceSchema(connection, version);
    }

    internal bool SupportsAccountsSchema()
    {
        if (!File.Exists(_path)) return false;
        using var connection = OpenReadOnly();
        var version = ReadUserVersion(connection);
        if (!ValidateWorkspaceSchema(connection, version) || version < WorkspaceSchemaMigrator.AccountsVersion)
            return false;
        return HasTable(connection, "FinancialAccounts")
            && HasColumn(connection, "Transactions", "AccountId");
    }

    internal bool SupportsAccountMovementsSchema()
    {
        if (!File.Exists(_path)) return false;
        using var connection = OpenReadOnly();
        var version = ReadUserVersion(connection);
        if (!ValidateWorkspaceSchema(connection, version) || version < 3)
            return false;
        return HasTable(connection, "FinancialAccounts")
            && HasColumn(connection, "Transactions", "AccountId")
            && HasTable(connection, "AccountMovements");
    }

    internal bool SupportsRecurringSchema()
    {
        if (!File.Exists(_path)) return false;
        using var connection = OpenReadOnly();
        var version = ReadUserVersion(connection);
        if (!ValidateWorkspaceSchema(connection, version) || version < 4)
            return false;
        return HasTable(connection, "FinancialAccounts")
            && HasColumn(connection, "Transactions", "AccountId")
            && HasTable(connection, "AccountMovements")
            && HasTable(connection, "RecurringPlans")
            && HasTable(connection, "RecurringOccurrences");
    }

    private static int ReadUserVersion(SqliteConnection connection)
    {
        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(versionCommand.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool ValidateWorkspaceSchema(SqliteConnection connection, int version)
    {
        if (version == 0)
            return false;
        if (version < WorkspaceSchemaMigrator.WorkspaceVersion || version > WorkspaceSchemaMigrator.CurrentVersion)
            throw new InvalidDataException($"Veritabanı şema sürümü {version} desteklenmiyor.");

        var isWorkspaceSchema = HasTable(connection, "Workspaces")
            && HasColumn(connection, "Transactions", "WorkspaceId")
            && HasColumn(connection, "MonthlyBudgets", "WorkspaceId")
            && HasColumn(connection, "SavingsGoals", "WorkspaceId");
        if (!isWorkspaceSchema)
            throw new InvalidDataException("Veritabanı sürümü çalışma alanlarını belirtiyor ancak gerekli tablolar veya kolonlar eksik.");
        return true;
    }

    private static bool HasTable(SqliteConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", name);
        return command.ExecuteScalar() is not null;
    }

    private static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private FinanceDatabase(string path, bool isTestDatabase)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
        _isTestDatabase = isTestDatabase;
    }

    internal static FinanceDatabase ForApplication()
    {
        var configuredRoot = Environment.GetEnvironmentVariable(TestRootEnvironmentVariable);
        var configuredPath = Environment.GetEnvironmentVariable(TestPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configuredRoot) || !string.IsNullOrWhiteSpace(configuredPath))
        {
            if (string.IsNullOrWhiteSpace(configuredRoot) || string.IsNullOrWhiteSpace(configuredPath))
                throw new InvalidOperationException("Test veritabanı için hem kök klasör hem dosya yolu açıkça belirtilmelidir.");

            var root = NormalizeRoot(configuredRoot);
            var fullPath = System.IO.Path.GetFullPath(configuredPath);
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                || string.Equals(fullPath, DefaultPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Test uygulaması yalnızca belirtilen geçici test veritabanını kullanabilir.");
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("Belirtilen test veritabanı bulunamadı; gerçek veritabanına geri dönülmedi.", fullPath);

            return new FinanceDatabase(fullPath, isTestDatabase: true);
        }

        return new FinanceDatabase(DefaultPath, isTestDatabase: false);
    }

    internal static FinanceDatabase ForTest(string path)
    {
        var configuredRoot = Environment.GetEnvironmentVariable(TestRootEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configuredRoot))
            throw new InvalidOperationException("Test veritabanı kök klasörü test tarafından tanımlanmadı.");

        return ForTest(path, configuredRoot);
    }

    internal static FinanceDatabase ForTest(string path, string permittedRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permittedRoot);

        var root = NormalizeRoot(permittedRoot);
        var fullPath = System.IO.Path.GetFullPath(path);
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fullPath, DefaultPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test veritabanı yalnızca geçici test klasöründe oluşturulabilir.");

        return new FinanceDatabase(fullPath, isTestDatabase: true);
    }

    internal static FinanceDatabase ForReadOnlySource(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new FinanceDatabase(path, isTestDatabase: false);
    }

    private static string NormalizeRoot(string path) => System.IO.Path.GetFullPath(path)
        .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
        + System.IO.Path.DirectorySeparatorChar;

    internal SqliteConnection CreateTestDatabase()
    {
        if (!_isTestDatabase)
            throw new InvalidOperationException("Yeni veritabanı dosyaları yalnızca geçici test veritabanlarında oluşturulabilir.");

        return Open(_path, SqliteOpenMode.ReadWriteCreate);
    }

    internal SqliteConnection OpenReadOnly()
    {
        if (!File.Exists(_path))
            throw new FileNotFoundException("Uygulamanın yerel veritabanı henüz bulunamadı.", _path);

        return Open(_path, SqliteOpenMode.ReadOnly);
    }

    internal SqliteConnection OpenReadWrite()
    {
        if (!File.Exists(_path))
            throw new FileNotFoundException("Veritabanı bulunamadı; yeni dosya oluşturulmadı.", _path);

        return Open(_path, SqliteOpenMode.ReadWrite);
    }

    internal SqliteConnection OpenBackupDestination(string path)
    {
        return Open(ValidateBackupPath(path), SqliteOpenMode.ReadWriteCreate);
    }

    internal SqliteConnection OpenBackupReadOnly(string path)
    {
        var backupPath = ValidateBackupPath(path);
        if (!File.Exists(backupPath))
            throw new FileNotFoundException("Yedek veritabanı bulunamadı.", backupPath);
        return Open(backupPath, SqliteOpenMode.ReadOnly);
    }

    private string ValidateBackupPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var backupDirectory = System.IO.Path.GetFullPath(System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(_path)!, "Backups"));
        var backupRoot = backupDirectory.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            + System.IO.Path.DirectorySeparatorChar;
        var fullPath = System.IO.Path.GetFullPath(path);
        if (!fullPath.StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Yedek dosyası yalnızca veritabanının Backups klasöründe açılabilir.");
        return fullPath;
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ToString());

        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
