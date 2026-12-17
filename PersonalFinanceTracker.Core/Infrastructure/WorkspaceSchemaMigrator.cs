using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Applies schema migrations only to explicitly-created test databases. This is deliberately
/// not called by the application startup path.
/// </summary>
internal sealed class WorkspaceSchemaMigrator
{
    internal const int CurrentVersion = 4;
    internal const int WorkspaceVersion = 1;
    internal const int AccountsVersion = 2;
    internal const int DefaultWorkspaceId = 1;

    private readonly TransactionWriteStore _backupProvider;

    internal WorkspaceSchemaMigrator(FinanceDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (!database.IsTestDatabase)
            throw new InvalidOperationException("Şema geçişleri bu aşamada yalnızca geçici test veritabanlarında çalıştırılabilir.");

        _backupProvider = new TransactionWriteStore(database);
        Database = database;
    }

    internal WorkspaceSchemaMigrator(FinanceDatabase database, WorkspaceMigrationApproval approval)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(approval);
        if (!string.Equals(database.PathName, approval.DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Geçiş onayı başka bir veritabanı yolu için verilmiş.");

        _backupProvider = new TransactionWriteStore(database);
        Database = database;
    }

    private FinanceDatabase Database { get; }

    internal WorkspaceMigrationResult MigrateForTest(Action? beforeCommitForTest = null)
    {
        if (!Database.IsTestDatabase)
            throw new InvalidOperationException("Test geçişi yalnızca açıkça belirtilmiş geçici test veritabanında çalışabilir.");
        return MigrateCore(null, beforeCommitForTest);
    }

    internal WorkspaceMigrationResult MigrateForApprovedApply(
        WorkspaceMigrationApproval approval,
        string verifiedBackupPath,
        Action? beforeCommitForTest = null)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (!string.Equals(Database.PathName, approval.DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Geçiş onayı başka bir veritabanı yolu için verilmiş.");
        ArgumentException.ThrowIfNullOrWhiteSpace(verifiedBackupPath);
        return MigrateCore(verifiedBackupPath, beforeCommitForTest);
    }

    internal void RestoreApprovedBackupAfterValidationFailure(WorkspaceMigrationApproval approval, string verifiedBackupPath)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (!string.Equals(Database.PathName, approval.DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Geçiş onayı başka bir veritabanı yolu için verilmiş.");
        RestoreVerifiedBackup(verifiedBackupPath);
    }

    private WorkspaceMigrationResult MigrateCore(string? verifiedBackupPath, Action? beforeCommitForTest)
    {
        if (!File.Exists(Database.PathName))
            throw new FileNotFoundException("Geçiş için mevcut bir SQLite dosyası gerekli; yeni dosya oluşturulmadı.", Database.PathName);

        int versionBefore;
        WorkspaceFinanceSnapshot initialSnapshot;
        using (var versionConnection = Database.OpenReadOnly())
        {
            versionBefore = GetVersion(versionConnection, transaction: null);
            if (versionBefore == CurrentVersion)
            {
                var snapshot = ReadSnapshot(versionConnection, transaction: null);
                return new WorkspaceMigrationResult(versionBefore, versionBefore, DefaultWorkspaceId, null, snapshot, snapshot, true);
            }
            if (versionBefore is < 0 or > CurrentVersion)
                throw new InvalidOperationException($"Veritabanı şema sürümü {versionBefore} desteklenmiyor.");

            initialSnapshot = ReadSnapshot(versionConnection, transaction: null);
        }

        // The timestamped, integrity-checked SQLite online backup exists before any schema write.
        var backupPath = verifiedBackupPath ?? _backupProvider.CreateVerifiedBackupForWrite();
        WorkspaceFinanceSnapshot backupSnapshot;
        using (var backup = Database.OpenBackupReadOnly(backupPath))
        {
            EnsureIntegrity(backup, transaction: null);
            backupSnapshot = ReadSnapshot(backup, transaction: null);
            if (backupSnapshot != initialSnapshot)
                throw new InvalidDataException("Geçiş öncesi yedek, kaynak veritabanıyla aynı finansal özeti içermiyor.");
        }

        WorkspaceFinanceSnapshot before;
        using (var connection = Database.OpenReadWrite())
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            try
            {
                var currentVersion = GetVersion(connection, transaction);
                if (currentVersion != versionBefore)
                    throw new InvalidOperationException($"Yedek alınırken şema değişti ({versionBefore} -> {currentVersion}). Geçiş durduruldu.");

                if (versionBefore == 0)
                {
                    EnsureLegacySchema(connection, transaction);
                    ApplyVersionOne(connection, transaction);
                }
                else if (versionBefore == WorkspaceVersion)
                {
                    EnsureWorkspaceSchema(connection, transaction);
                    ApplyVersionTwo(connection, transaction);
                }
                else if (versionBefore == AccountsVersion)
                {
                    EnsureWorkspaceSchema(connection, transaction);
                    ApplyVersionThree(connection, transaction);
                }
                else if (versionBefore == 3)
                {
                    EnsureWorkspaceSchema(connection, transaction);
                    ApplyVersionFour(connection, transaction);
                }
                else
                {
                    throw new InvalidOperationException($"Veritabanı şema sürümü {versionBefore} için yükseltme adımı bulunamadı.");
                }
                before = ReadSnapshot(connection, transaction);
                if (before != backupSnapshot)
                    throw new InvalidDataException("Veritabanı yedek alındıktan sonra değişti. Geçiş başlatılmadı.");
                ValidateWorkspaceAssignments(connection, transaction, versionBefore == 0);
                EnsureIntegrity(connection, transaction);

                var versionAfter = versionBefore + 1;
                using (var versionCommand = connection.CreateCommand())
                {
                    versionCommand.Transaction = transaction;
                    versionCommand.CommandText = $"PRAGMA user_version = {versionAfter};";
                    versionCommand.ExecuteNonQuery();
                }

                beforeCommitForTest?.Invoke();
                transaction.Commit();
            }
            catch
            {
                try { transaction.Rollback(); }
                catch (SqliteException) { /* Keep the original migration error. */ }
                throw;
            }
        }

        WorkspaceFinanceSnapshot after;
        try
        {
            using var verifyConnection = Database.OpenReadOnly();
            EnsureIntegrity(verifyConnection, transaction: null);
            after = ReadSnapshot(verifyConnection, transaction: null);
            if (before != after)
                throw new InvalidDataException("Geçiş sonrası finansal kayıt sayıları veya toplamları değişti.");
        }
        catch (Exception validationError)
        {
            try
            {
                RestoreVerifiedBackup(backupPath);
            }
            catch (Exception restoreError)
            {
                throw new AggregateException("Geçiş doğrulaması başarısız oldu ve doğrulanmış yedek geri yüklenemedi.", validationError, restoreError);
            }

            throw;
        }

        return new WorkspaceMigrationResult(versionBefore, versionBefore + 1, DefaultWorkspaceId, backupPath, before, after, false);
    }

    private void RestoreVerifiedBackup(string backupPath)
    {
        using var source = Database.OpenBackupReadOnly(backupPath);
        using var destination = Database.OpenReadWrite();
        source.BackupDatabase(destination);
        EnsureIntegrity(destination, transaction: null);
    }

    private static void EnsureLegacySchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        var present = new[]
        {
            TableExists(connection, transaction, "Transactions"),
            TableExists(connection, transaction, "MonthlyBudgets"),
            TableExists(connection, transaction, "SavingsGoals")
        };

        if (present.All(value => !value))
        {
            Execute(connection, transaction, """
                CREATE TABLE Transactions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Type TEXT NOT NULL CHECK (Type IN ('Gelir', 'Gider')),
                    Description TEXT NOT NULL,
                    Amount TEXT NOT NULL,
                    Category TEXT NOT NULL,
                    TransactionDate TEXT NOT NULL
                );
                CREATE TABLE MonthlyBudgets (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Category TEXT NOT NULL,
                    Year INTEGER NOT NULL,
                    Month INTEGER NOT NULL CHECK (Month BETWEEN 1 AND 12),
                    LimitAmount TEXT NOT NULL,
                    UNIQUE (Category, Year, Month)
                );
                CREATE TABLE SavingsGoals (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    TargetAmount TEXT NOT NULL,
                    SavedAmount TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                """);
            return;
        }

        if (present.Any(value => !value))
            throw new InvalidDataException("Eski veritabanı şeması beklenen işlem, bütçe ve hedef tablolarının yalnızca bir kısmını içeriyor.");
    }

    private static void ApplyVersionOne(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, """
            CREATE TABLE Workspaces (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                Type TEXT NOT NULL CHECK (Type IN ('Personal', 'Business')),
                CreatedAt TEXT NOT NULL
            );
            INSERT INTO Workspaces (Id, Name, Type, CreatedAt)
            VALUES (1, 'Kişisel', 'Personal', $createdAt);
            ALTER TABLE Transactions ADD COLUMN WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0);
            ALTER TABLE SavingsGoals ADD COLUMN WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0);
            """, ("$createdAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)));

        var budgetIndexes = ReadExplicitIndexDefinitions(connection, transaction, "MonthlyBudgets");
        Execute(connection, transaction, """
            CREATE TABLE MonthlyBudgets_WorkspaceMigration (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Category TEXT NOT NULL,
                Year INTEGER NOT NULL,
                Month INTEGER NOT NULL CHECK (Month BETWEEN 1 AND 12),
                LimitAmount TEXT NOT NULL,
                WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0),
                UNIQUE (WorkspaceId, Category, Year, Month)
            );
            INSERT INTO MonthlyBudgets_WorkspaceMigration
                (Id, Category, Year, Month, LimitAmount, WorkspaceId)
            SELECT Id, Category, Year, Month, LimitAmount, 1 FROM MonthlyBudgets;
            DROP TABLE MonthlyBudgets;
            ALTER TABLE MonthlyBudgets_WorkspaceMigration RENAME TO MonthlyBudgets;
            """);

        foreach (var indexSql in budgetIndexes)
            Execute(connection, transaction, indexSql);
    }

    private static void EnsureWorkspaceSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var table in new[] { "Workspaces", "Transactions", "MonthlyBudgets", "SavingsGoals" })
            if (!TableExists(connection, transaction, table))
                throw new InvalidDataException($"Şema 1 eksik: {table} tablosu bulunamadı.");
        foreach (var (table, column) in new[]
        {
            ("Transactions", "WorkspaceId"), ("MonthlyBudgets", "WorkspaceId"), ("SavingsGoals", "WorkspaceId")
        })
            if (!ColumnExists(connection, transaction, table, column))
                throw new InvalidDataException($"Şema 1 eksik: {table}.{column} alanı bulunamadı.");
    }

    private static void ApplyVersionTwo(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, """
            CREATE TABLE FinancialAccounts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL REFERENCES Workspaces(Id) ON DELETE RESTRICT,
                Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 100),
                AccountType TEXT NOT NULL CHECK (AccountType IN ('Cash', 'Bank', 'CreditCard')),
                BankName TEXT NULL,
                CurrencyCode TEXT NOT NULL DEFAULT 'TRY' CHECK (length(CurrencyCode) = 3),
                OpeningBalance TEXT NOT NULL DEFAULT '0',
                CreditLimit TEXT NOT NULL DEFAULT '0',
                OpeningDebt TEXT NOT NULL DEFAULT '0',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                IsArchived INTEGER NOT NULL DEFAULT 0 CHECK (IsArchived IN (0, 1))
            );
            CREATE INDEX IX_FinancialAccounts_Workspace_Archived
                ON FinancialAccounts (WorkspaceId, IsArchived, AccountType);
            ALTER TABLE Transactions ADD COLUMN AccountId INTEGER NULL REFERENCES FinancialAccounts(Id) ON DELETE RESTRICT;
            CREATE INDEX IX_Transactions_AccountId ON Transactions (AccountId);
            CREATE TRIGGER TR_Transactions_AccountWorkspace_Insert
            BEFORE INSERT ON Transactions
            WHEN NEW.AccountId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM FinancialAccounts a WHERE a.Id = NEW.AccountId AND a.WorkspaceId = NEW.WorkspaceId
            )
            BEGIN SELECT RAISE(ABORT, 'Transaction account must belong to the same workspace'); END;
            CREATE TRIGGER TR_Transactions_AccountWorkspace_Update
            BEFORE UPDATE OF AccountId, WorkspaceId ON Transactions
            WHEN NEW.AccountId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM FinancialAccounts a WHERE a.Id = NEW.AccountId AND a.WorkspaceId = NEW.WorkspaceId
            )
            BEGIN SELECT RAISE(ABORT, 'Transaction account must belong to the same workspace'); END;
            """);
    }

    private static void ApplyVersionThree(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!TableExists(connection, transaction, "FinancialAccounts")
            || !ColumnExists(connection, transaction, "Transactions", "AccountId"))
            throw new InvalidDataException("Şema 2 eksik: hesap tablosu veya işlem hesabı bağlantısı bulunamadı.");

        Execute(connection, transaction, """
            CREATE TABLE AccountMovements (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL REFERENCES Workspaces(Id) ON DELETE RESTRICT,
                MovementType TEXT NOT NULL CHECK (MovementType IN ('Transfer', 'CreditCardPayment')),
                SourceAccountId INTEGER NOT NULL REFERENCES FinancialAccounts(Id) ON DELETE RESTRICT,
                TargetAccountId INTEGER NOT NULL REFERENCES FinancialAccounts(Id) ON DELETE RESTRICT,
                Amount TEXT NOT NULL,
                CurrencyCode TEXT NOT NULL CHECK (length(CurrencyCode) = 3),
                MovementDate TEXT NOT NULL,
                Description TEXT NOT NULL CHECK (length(trim(Description)) BETWEEN 1 AND 200),
                IdempotencyKey TEXT NOT NULL,
                IsCancelled INTEGER NOT NULL DEFAULT 0 CHECK (IsCancelled IN (0, 1)),
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                CancelledAt TEXT NULL,
                CHECK (SourceAccountId <> TargetAccountId),
                UNIQUE (WorkspaceId, IdempotencyKey)
            );
            CREATE INDEX IX_AccountMovements_Workspace_Date
                ON AccountMovements (WorkspaceId, MovementDate DESC, Id DESC);
            CREATE INDEX IX_AccountMovements_Source_Active
                ON AccountMovements (SourceAccountId, IsCancelled);
            CREATE INDEX IX_AccountMovements_Target_Active
                ON AccountMovements (TargetAccountId, IsCancelled);
            CREATE TRIGGER TR_AccountMovements_Validate_Insert
            BEFORE INSERT ON AccountMovements
            WHEN NOT EXISTS (
                SELECT 1 FROM FinancialAccounts s
                JOIN FinancialAccounts t ON t.Id = NEW.TargetAccountId
                WHERE s.Id = NEW.SourceAccountId
                  AND s.WorkspaceId = NEW.WorkspaceId AND t.WorkspaceId = NEW.WorkspaceId
                  AND s.IsArchived = 0 AND t.IsArchived = 0
                  AND s.CurrencyCode = t.CurrencyCode AND s.CurrencyCode = NEW.CurrencyCode
                  AND s.AccountType IN ('Cash', 'Bank')
                  AND ((NEW.MovementType = 'Transfer' AND t.AccountType IN ('Cash', 'Bank'))
                    OR (NEW.MovementType = 'CreditCardPayment' AND t.AccountType = 'CreditCard'))
            )
            BEGIN SELECT RAISE(ABORT, 'Account movement account, workspace, currency or type is invalid'); END;
            CREATE TRIGGER TR_AccountMovements_Validate_Update
            BEFORE UPDATE OF WorkspaceId, MovementType, SourceAccountId, TargetAccountId, CurrencyCode ON AccountMovements
            WHEN NOT EXISTS (
                SELECT 1 FROM FinancialAccounts s
                JOIN FinancialAccounts t ON t.Id = NEW.TargetAccountId
                WHERE s.Id = NEW.SourceAccountId
                  AND s.WorkspaceId = NEW.WorkspaceId AND t.WorkspaceId = NEW.WorkspaceId
                  AND s.IsArchived = 0 AND t.IsArchived = 0
                  AND s.CurrencyCode = t.CurrencyCode AND s.CurrencyCode = NEW.CurrencyCode
                  AND s.AccountType IN ('Cash', 'Bank')
                  AND ((NEW.MovementType = 'Transfer' AND t.AccountType IN ('Cash', 'Bank'))
                    OR (NEW.MovementType = 'CreditCardPayment' AND t.AccountType = 'CreditCard'))
            )
            BEGIN SELECT RAISE(ABORT, 'Account movement account, workspace, currency or type is invalid'); END;
            """);
    }

    private static void ApplyVersionFour(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!TableExists(connection, transaction, "FinancialAccounts")
            || !ColumnExists(connection, transaction, "Transactions", "AccountId"))
            throw new InvalidDataException("Şema 3 eksik: hesap tablosu veya işlem hesabı bağlantısı bulunamadı.");

        Execute(connection, transaction, """
            CREATE TABLE RecurringPlans (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL REFERENCES Workspaces(Id) ON DELETE RESTRICT,
                Name TEXT NOT NULL CHECK(length(trim(Name)) BETWEEN 1 AND 100),
                Type TEXT NOT NULL CHECK(Type IN ('Gelir','Gider')),
                Amount TEXT NOT NULL CHECK(CAST(Amount AS REAL) > 0),
                Category TEXT NOT NULL CHECK(length(trim(Category)) BETWEEN 1 AND 100),
                AccountId INTEGER NULL REFERENCES FinancialAccounts(Id) ON DELETE RESTRICT,
                StartDate TEXT NOT NULL,
                Frequency TEXT NOT NULL CHECK(Frequency IN ('Daily','Weekly','Monthly','Yearly')),
                EndDate TEXT NULL,
                Description TEXT NOT NULL DEFAULT '',
                IsActive INTEGER NOT NULL DEFAULT 1 CHECK(IsActive IN (0,1)),
                IsCancelled INTEGER NOT NULL DEFAULT 0 CHECK(IsCancelled IN (0,1)),
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                CHECK(EndDate IS NULL OR EndDate >= StartDate)
            );
            CREATE INDEX IX_RecurringPlans_Workspace_Active ON RecurringPlans(WorkspaceId, IsActive, StartDate);
            CREATE TRIGGER TR_RecurringPlans_Validate_Insert
            BEFORE INSERT ON RecurringPlans
            WHEN NEW.AccountId IS NOT NULL AND NOT EXISTS(
                SELECT 1 FROM FinancialAccounts a WHERE a.Id=NEW.AccountId AND a.WorkspaceId=NEW.WorkspaceId
                    AND a.IsArchived=0 AND a.CurrencyCode='TRY')
            BEGIN SELECT RAISE(ABORT, 'Recurring plan account must be active, same workspace and TRY'); END;
            CREATE TRIGGER TR_RecurringPlans_Validate_Update
            BEFORE UPDATE OF WorkspaceId,AccountId ON RecurringPlans
            WHEN NEW.AccountId IS NOT NULL AND NOT EXISTS(
                SELECT 1 FROM FinancialAccounts a WHERE a.Id=NEW.AccountId AND a.WorkspaceId=NEW.WorkspaceId
                    AND a.IsArchived=0 AND a.CurrencyCode='TRY')
            BEGIN SELECT RAISE(ABORT, 'Recurring plan account must be active, same workspace and TRY'); END;
            CREATE TABLE RecurringOccurrences (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL REFERENCES Workspaces(Id) ON DELETE RESTRICT,
                PlanId INTEGER NOT NULL REFERENCES RecurringPlans(Id) ON DELETE RESTRICT,
                ScheduledDate TEXT NOT NULL,
                DeferredUntil TEXT NULL,
                Status TEXT NOT NULL DEFAULT 'Pending' CHECK(Status IN ('Pending','Paid','Skipped')),
                Amount TEXT NOT NULL CHECK(CAST(Amount AS REAL) > 0),
                Type TEXT NOT NULL CHECK(Type IN ('Gelir','Gider')),
                Category TEXT NOT NULL,
                AccountId INTEGER NULL REFERENCES FinancialAccounts(Id) ON DELETE RESTRICT,
                Description TEXT NOT NULL,
                TransactionId INTEGER NULL REFERENCES Transactions(Id) ON DELETE SET NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                UNIQUE(WorkspaceId, PlanId, ScheduledDate)
            );
            CREATE INDEX IX_RecurringOccurrences_Workspace_Date ON RecurringOccurrences(WorkspaceId, ScheduledDate, Status);
            CREATE TRIGGER TR_RecurringOccurrences_Validate_Insert
            BEFORE INSERT ON RecurringOccurrences
            WHEN NOT EXISTS(SELECT 1 FROM RecurringPlans p WHERE p.Id=NEW.PlanId AND p.WorkspaceId=NEW.WorkspaceId)
              OR (NEW.AccountId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM FinancialAccounts a WHERE a.Id=NEW.AccountId AND a.WorkspaceId=NEW.WorkspaceId))
            BEGIN SELECT RAISE(ABORT, 'Recurring occurrence plan/account workspace is invalid'); END;
            CREATE TRIGGER TR_RecurringOccurrences_Validate_Paid
            BEFORE UPDATE OF Status,TransactionId ON RecurringOccurrences
            WHEN NEW.Status='Paid' AND NOT EXISTS(
                SELECT 1 FROM Transactions t WHERE t.Id=NEW.TransactionId AND t.WorkspaceId=NEW.WorkspaceId
                    AND t.Type=NEW.Type AND t.Category=NEW.Category AND t.AccountId IS NEW.AccountId)
            BEGIN SELECT RAISE(ABORT, 'Paid occurrence must reference its workspace transaction'); END;
            """);
    }

    private static IReadOnlyList<string> ReadExplicitIndexDefinitions(
        SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = $table AND sql IS NOT NULL ORDER BY name;";
        command.Parameters.AddWithValue("$table", table);
        using var reader = command.ExecuteReader();
        var definitions = new List<string>();
        while (reader.Read())
            definitions.Add(reader.GetString(0));
        return definitions;
    }

    private static WorkspaceFinanceSnapshot ReadSnapshot(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var transactionCount = 0;
        decimal income = 0m;
        decimal expense = 0m;
        var budgetCount = 0;
        decimal budgetLimit = 0m;
        var goalCount = 0;
        decimal targetTotal = 0m;
        decimal savedTotal = 0m;

        if (TableExists(connection, transaction, "Transactions"))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT Type, Amount FROM Transactions ORDER BY Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                transactionCount++;
                var amount = ParseStoredAmount(reader.GetString(1));
                if (reader.GetString(0) == "Gelir") income += amount;
                else if (reader.GetString(0) == "Gider") expense += amount;
                else throw new InvalidDataException("İşlem türü eski şemayla uyumlu değil.");
            }
        }

        if (TableExists(connection, transaction, "MonthlyBudgets"))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT LimitAmount FROM MonthlyBudgets ORDER BY Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                budgetCount++;
                budgetLimit += ParseStoredAmount(reader.GetString(0));
            }
        }

        if (TableExists(connection, transaction, "SavingsGoals"))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT TargetAmount, SavedAmount FROM SavingsGoals ORDER BY Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                goalCount++;
                targetTotal += ParseStoredAmount(reader.GetString(0));
                savedTotal += ParseStoredAmount(reader.GetString(1));
            }
        }

        return new WorkspaceFinanceSnapshot(transactionCount, income, expense, budgetCount, budgetLimit, goalCount, targetTotal, savedTotal);
    }

    private static decimal ParseStoredAmount(string value)
    {
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
            throw new InvalidDataException("Veritabanında sayı olarak okunamayan bir finans tutarı bulundu; geçiş iptal edildi.");
        return amount;
    }

    private static void ValidateWorkspaceAssignments(SqliteConnection connection, SqliteTransaction transaction, bool checkLegacyWorkspaceRows)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = checkLegacyWorkspaceRows ? """
            SELECT
                (SELECT COUNT(*) FROM Workspaces WHERE Id = 1 AND Name = 'Kişisel' AND Type = 'Personal'),
                (SELECT COUNT(*) FROM Transactions WHERE WorkspaceId <> 1),
                (SELECT COUNT(*) FROM MonthlyBudgets WHERE WorkspaceId <> 1),
                (SELECT COUNT(*) FROM SavingsGoals WHERE WorkspaceId <> 1);
            """ : "SELECT COUNT(*) FROM Workspaces WHERE Id = 1;";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) != 1 || (checkLegacyWorkspaceRows &&
            (reader.GetInt64(1) != 0 || reader.GetInt64(2) != 0 || reader.GetInt64(3) != 0)))
            throw new InvalidDataException("Kayıtlar varsayılan Kişisel çalışma alanına doğru bağlanamadı.");
    }

    private static void EnsureIntegrity(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA integrity_check;";
        var result = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SQLite bütünlük kontrolü başarısız oldu: {result}");
    }

    private static int GetVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static bool TableExists(SqliteConnection connection, SqliteTransaction? transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $table LIMIT 1;";
        command.Parameters.AddWithValue("$table", table);
        return command.ExecuteScalar() is not null;
    }

    private static bool ColumnExists(SqliteConnection connection, SqliteTransaction? transaction, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read()) if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }
}
