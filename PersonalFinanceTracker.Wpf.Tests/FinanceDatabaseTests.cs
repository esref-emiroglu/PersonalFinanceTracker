using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using PersonalFinanceTracker.MigrationTool;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class FinanceDatabaseTests : IDisposable
{
    private static readonly string TestRoot = Path.Combine(
        Path.GetTempPath(), "PersonalFinanceTracker.Wpf.Tests", Guid.NewGuid().ToString("N"));
    private readonly string? _previousTestRoot;
    private readonly string? _previousTestPath;

    static FinanceDatabaseTests()
    {
        Directory.CreateDirectory(TestRoot);
    }

    public FinanceDatabaseTests()
    {
        _previousTestRoot = Environment.GetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable);
        _previousTestPath = Environment.GetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable);
        Environment.SetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable, TestRoot);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable, _previousTestRoot);
        Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, _previousTestPath);
    }

    [Fact]
    public void TransactionCrud_UsesOnlyTheExplicitTestDatabase()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var db = fixture.Database;
        var writer = new TransactionWriteStore(db);
        var reader = new ReadOnlyFinanceStore(db);

        var id = writer.Add(new FinanceTransaction(0, "Gelir", "Test geliri", 1250.50m, "Maaş", new DateTime(2026, 10, 2)));
        var added = Assert.Single(reader.Load().Transactions);
        Assert.Equal(id, added.Id);
        Assert.Equal(1250.50m, added.Amount);

        writer.Update(added with { Description = "Düzenlenmiş gelir", Amount = 1500.25m });
        var updated = Assert.Single(reader.Load().Transactions);
        Assert.Equal("Düzenlenmiş gelir", updated.Description);
        Assert.Equal(1500.25m, updated.Amount);

        writer.Delete(id);
        Assert.Empty(reader.Load().Transactions);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db").Length);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void BudgetCrud_UsesUniqueIdAndPreservesMonthlyExpenseCalculation()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var db = fixture.Database;
        var budgetWriter = new BudgetWriteStore(db);
        var transactionWriter = new TransactionWriteStore(db);
        var reader = new ReadOnlyFinanceStore(db);

        transactionWriter.Add(new FinanceTransaction(0, "Gider", "Market harcaması", 250m, "Market", new DateTime(2026, 10, 5)));
        transactionWriter.Add(new FinanceTransaction(0, "Gelir", "Market adlı gelir", 999m, "Market", new DateTime(2026, 10, 6)));

        var id = budgetWriter.Add(new BudgetWriteRecord(0, "Market", 2026, 10, 1000m));
        var budget = Assert.Single(reader.LoadBudgets(2026, 10));
        Assert.Equal(id, budget.Id);
        Assert.Equal(250m, budget.SpentAmount);

        budgetWriter.Update(new BudgetWriteRecord(id, "Market", 2026, 10, 900m));
        Assert.Equal(900m, Assert.Single(reader.LoadBudgets(2026, 10)).LimitAmount);

        budgetWriter.Delete(id);
        Assert.Empty(reader.LoadBudgets(2026, 10));
        Assert.Equal(5, Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db").Length);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void EveryWriteCreatesAnIntegrityCheckedBackup()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var writer = new TransactionWriteStore(fixture.Database);

        writer.Add(new FinanceTransaction(0, "Gider", "Yedek testi", 10m, "Diğer", new DateTime(2026, 10, 1)));
        var backups = Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db");
        Assert.Single(backups);

        using var backup = fixture.Database.OpenBackupReadOnly(backups[0]);
        using var command = backup.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", command.ExecuteScalar());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void SavingsGoalCrud_PersistsByIdAndCreatesBackupBeforeEachWrite()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var store = new SavingsGoalWriteStore(fixture.Database);
        var reader = new ReadOnlyFinanceStore(fixture.Database);

        var id = store.Add(new SavingsGoalWriteRecord(0, "Acil durum fonu", 20000m, 2500.50m));
        var added = Assert.Single(reader.LoadSavingsGoals());
        Assert.Equal(id, added.Id);
        Assert.Equal("Acil durum fonu", added.Name);
        Assert.Equal(20000m, added.Target);
        Assert.Equal(2500.50m, added.Saved);

        store.Update(new SavingsGoalWriteRecord(id, "Finansal rezerv", 15000m, 5000m));
        var updated = Assert.Single(reader.LoadSavingsGoals());
        Assert.Equal(id, updated.Id);
        Assert.Equal("Finansal rezerv", updated.Name);
        Assert.Equal(15000m, updated.Target);
        Assert.Equal(5000m, updated.Saved);

        store.Delete(id);
        Assert.Empty(reader.LoadSavingsGoals());
        Assert.Equal(3, Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db").Length);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void SavingsGoalRead_ReturnsEmptyListWhenNoGoalsExist()
    {
        using var fixture = new TemporaryFinanceDatabase();
        Assert.Empty(new ReadOnlyFinanceStore(fixture.Database).LoadSavingsGoals());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-100,50")]
    public void SavingsGoalStore_RejectsZeroOrNegativeTarget(string input)
    {
        using var fixture = new TemporaryFinanceDatabase();
        Assert.True(TurkishAmountParser.TryParse(input, out var target));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SavingsGoalWriteStore(fixture.Database).Add(new SavingsGoalWriteRecord(0, "Test", target, 0m)));
        Assert.False(Directory.Exists(Path.Combine(fixture.DirectoryPath, "Backups")));
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void SavingsGoalStore_RejectsNegativeSavedAmountBeforeWrite()
    {
        using var fixture = new TemporaryFinanceDatabase();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SavingsGoalWriteStore(fixture.Database).Add(new SavingsGoalWriteRecord(0, "Test", 1000m, -1m)));
        Assert.False(Directory.Exists(Path.Combine(fixture.DirectoryPath, "Backups")));
    }

    [Fact]
    public void SavingsGoalCalculator_HandlesCompletionOverrunAndZeroTarget()
    {
        var completed = SavingsGoalCalculator.Calculate(1000m, 1000m);
        Assert.True(completed.IsComplete);
        Assert.False(completed.IsExceeded);
        Assert.Equal(100m, completed.Percentage);
        Assert.Equal(100d, completed.ProgressValue);
        Assert.Equal(0m, completed.Remaining);

        var exceeded = SavingsGoalCalculator.Calculate(1000m, 1250m);
        Assert.True(exceeded.IsComplete);
        Assert.True(exceeded.IsExceeded);
        Assert.Equal(125m, exceeded.Percentage);
        Assert.Equal(100d, exceeded.ProgressValue);
        Assert.Equal(0m, exceeded.Remaining);

        var invalid = SavingsGoalCalculator.Calculate(0m, 500m);
        Assert.Equal(0m, invalid.Percentage);
        Assert.Equal(0d, invalid.ProgressValue);
    }

    [Fact]
    public void SavingsGoalWrite_CreatesIntegrityCheckedBackup()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new SavingsGoalWriteStore(fixture.Database).Add(new SavingsGoalWriteRecord(0, "Yedek kontrolü", 500m, 25m));
        var backupPath = Assert.Single(Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db"));

        using var backup = fixture.Database.OpenBackupReadOnly(backupPath);
        using var command = backup.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", command.ExecuteScalar());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialReport_SeparatesIncomeAndExpenseAndCalculatesNetAndAverage()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var writer = new TransactionWriteStore(fixture.Database);
        writer.Add(new FinanceTransaction(0, "Gelir", "Maaş", 1000m, "Maaş", new DateTime(2026, 10, 5)));
        writer.Add(new FinanceTransaction(0, "Gider", "Market", 300m, "Market", new DateTime(2026, 10, 6)));
        writer.Add(new FinanceTransaction(0, "Gider", "Ulaşım", 200m, "Ulaşım", new DateTime(2026, 10, 7)));

        var rows = new ReadOnlyFinanceStore(fixture.Database).LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));
        var report = new FinancialReportService().Create(rows, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        Assert.Equal(1000m, report.Income);
        Assert.Equal(500m, report.Expense);
        Assert.Equal(500m, report.NetCashFlow);
        Assert.Equal(3, report.TransactionCount);
        Assert.Equal(500m, report.AverageTransactionAmount);
        Assert.Equal(2, report.Categories.Count);
        Assert.Equal(60m, report.Categories[0].Percentage);
        Assert.Equal("300,00 TL", report.Categories[0].ExpenseDisplay);
        Assert.Equal("60,0%", report.Categories[0].PercentageDisplay);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialReport_IncludesBothDateBoundariesAndGroupsEveryMonth()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var writer = new TransactionWriteStore(fixture.Database);
        writer.Add(new FinanceTransaction(0, "Gelir", "Dönem başı", 50m, "Diğer", new DateTime(2026, 10, 1)));
        writer.Add(new FinanceTransaction(0, "Gider", "Ay değişimi", 80m, "Market", new DateTime(2026, 11, 1)));
        writer.Add(new FinanceTransaction(0, "Gider", "Dönem sonu", 20m, "Market", new DateTime(2026, 11, 30)));
        writer.Add(new FinanceTransaction(0, "Gelir", "Aralık dışında", 100m, "Maaş", new DateTime(2026, 12, 1)));

        var reader = new ReadOnlyFinanceStore(fixture.Database);
        var rows = reader.LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 11, 30));
        var report = new FinancialReportService().Create(rows, new DateTime(2026, 10, 1), new DateTime(2026, 11, 30));

        Assert.Equal(3, rows.Count);
        Assert.Equal(-50m, report.NetCashFlow);
        Assert.Equal(2, report.Monthly.Count);
        Assert.Equal(new DateTime(2026, 10, 1), report.Monthly[0].Month);
        Assert.Equal(50m, report.Monthly[0].Income);
        Assert.Equal(0m, report.Monthly[0].Expense);
        Assert.Equal(100m, report.Monthly[1].Expense);
        Assert.Single(report.Categories);
        Assert.Equal(100m, report.Categories[0].Percentage);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialReport_EmptyPeriodReturnsZeroValuesAndMonthRows()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var from = new DateTime(2026, 8, 12);
        var to = new DateTime(2026, 9, 2);
        var rows = new ReadOnlyFinanceStore(fixture.Database).LoadTransactionsBetween(from, to);
        var report = new FinancialReportService().Create(rows, from, to);

        Assert.False(report.HasTransactions);
        Assert.Equal(0m, report.Income);
        Assert.Equal(0m, report.Expense);
        Assert.Equal(0m, report.NetCashFlow);
        Assert.Equal(0m, report.AverageTransactionAmount);
        Assert.Empty(report.Categories);
        Assert.Equal(2, report.Monthly.Count);
        Assert.All(report.Monthly, month => { Assert.Equal(0m, month.Income); Assert.Equal(0m, month.Expense); });
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialReport_UsesTransactionRowsOnlyNotGoalSavingsOrBudgetLimits()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new SavingsGoalWriteStore(fixture.Database).Add(new SavingsGoalWriteRecord(0, "Rezerv", 5000m, 2500m));
        new BudgetWriteStore(fixture.Database).Add(new BudgetWriteRecord(0, "Market", 2026, 10, 9000m));
        new TransactionWriteStore(fixture.Database).Add(new FinanceTransaction(0, "Gider", "Market alışverişi", 125m, "Market", new DateTime(2026, 10, 14)));

        var rows = new ReadOnlyFinanceStore(fixture.Database).LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));
        var report = new FinancialReportService().Create(rows, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        Assert.Equal(0m, report.Income);
        Assert.Equal(125m, report.Expense);
        Assert.Equal(1, report.TransactionCount);
        Assert.Equal(125m, Assert.Single(report.Categories).Expense);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialReport_UsesInvariantStoredTurkishAmountsCorrectly()
    {
        using var fixture = new TemporaryFinanceDatabase();
        Assert.True(TurkishAmountParser.TryParse("1.250,50", out var income));
        Assert.True(TurkishAmountParser.TryParse("500,25", out var expense));
        var writer = new TransactionWriteStore(fixture.Database);
        writer.Add(new FinanceTransaction(0, "Gelir", "Gelir", income, "Maaş", new DateTime(2026, 10, 5)));
        writer.Add(new FinanceTransaction(0, "Gider", "Gider", expense, "Market", new DateTime(2026, 10, 6)));

        var rows = new ReadOnlyFinanceStore(fixture.Database).LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));
        var report = new FinancialReportService().Create(rows, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        Assert.Equal(1250.50m, report.Income);
        Assert.Equal(500.25m, report.Expense);
        Assert.Equal(750.25m, report.NetCashFlow);
        Assert.Equal(875.375m, report.AverageTransactionAmount);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialReport_RejectsReversedDateRange()
    {
        var service = new FinancialReportService();
        Assert.Throws<ArgumentException>(() => service.Create([], new DateTime(2026, 10, 2), new DateTime(2026, 10, 1)));
    }

    [Fact]
    public void FinancialReport_DoesNotCountUnsupportedTransferType()
    {
        var rows = new[]
        {
            new FinanceTransaction(1, "Transfer", "Transfer", 400m, "Hesaplar", new DateTime(2026, 10, 10)),
            new FinanceTransaction(2, "Gelir", "Gelir", 100m, "Maaş", new DateTime(2026, 10, 10))
        };
        var report = new FinancialReportService().Create(rows, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        Assert.Equal(100m, report.Income);
        Assert.Equal(0m, report.Expense);
        Assert.Equal(1, report.TransactionCount);
    }

    [Fact]
    public void ReadOnlyConnection_DoesNotCreateMissingDatabase()
    {
        using var fixture = new TemporaryFinanceDatabase(createSchema: false);
        Assert.False(File.Exists(fixture.DatabasePath));

        Assert.Throws<FileNotFoundException>(() => new ReadOnlyFinanceStore(fixture.Database).Load());

        Assert.False(File.Exists(fixture.DatabasePath));
        AssertApplicationDatabaseIsBlocked();
    }

    [Theory]
    [InlineData("1.250,50", true, "1250.50")]
    [InlineData("500,00", true, "500.00")]
    [InlineData("0", true, "0")]
    [InlineData("-10,25", true, "-10.25")]
    [InlineData("500.00", false, "0")]
    [InlineData("abc", false, "0")]
    [InlineData("1.25.0", false, "0")]
    public void TurkishAmountParser_ValidatesTurkishNumberInput(string input, bool expected, string expectedAmount)
    {
        var parsed = TurkishAmountParser.TryParse(input, out var amount);
        Assert.Equal(expected, parsed);
        Assert.Equal(decimal.Parse(expectedAmount, CultureInfo.InvariantCulture), amount);
    }

    [Fact]
    public void ApplicationDatabaseFactory_IsBlockedInsideTestProcess()
    {
        Assert.Throws<InvalidOperationException>(() => FinanceDatabase.ForApplication());
    }

    [Fact]
    public void ApplicationDatabaseFactory_UsesOnlyAnExplicitExistingTestPath()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var priorPath = Environment.GetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, fixture.DatabasePath);
            var selected = FinanceDatabase.ForApplication();
            Assert.True(selected.IsTestDatabase);
            Assert.Equal(Path.GetFullPath(fixture.DatabasePath), selected.PathName);

            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable,
                Path.Combine(fixture.DirectoryPath, "missing.db"));
            var missing = Assert.Throws<FileNotFoundException>(() => FinanceDatabase.ForApplication());
            Assert.Contains("gerçek veritabanına geri dönülmedi", missing.Message);

            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, DefaultApplicationPath());
            Assert.Throws<InvalidOperationException>(() => FinanceDatabase.ForApplication());
        }
        finally
        {
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, priorPath);
        }
    }

    [Fact]
    public void ApplicationDatabaseFactory_RejectsTestRootWithoutExplicitFilePath()
    {
        var priorPath = Environment.GetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, null);
            Assert.Throws<InvalidOperationException>(() => FinanceDatabase.ForApplication());
        }
        finally
        {
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, priorPath);
        }
    }

    [RehearsalFact]
    [Trait("Category", "RealDatabaseRehearsal")]
    public void ExplicitRealDatabaseRehearsal_UsesOnlyAnOnlineBackupAndIsolatedWorkspaceCrud()
    {
        var sourcePath = Environment.GetEnvironmentVariable("PFT_REHEARSAL_SOURCE_PATH");
        var rehearsalRoot = Environment.GetEnvironmentVariable("PFT_REHEARSAL_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(sourcePath));
        Assert.False(string.IsNullOrWhiteSpace(rehearsalRoot));

        var originalRoot = Environment.GetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable);
        var originalTestPath = Environment.GetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable);
        try
        {
            var source = FinanceDatabase.ForReadOnlySource(sourcePath);
            Assert.Equal("transactions.db", Path.GetFileName(source.PathName));
            Assert.EndsWith(Path.Combine("PersonalFinanceTracker", "transactions.db"), source.PathName, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(source.PathName), "Belirtilen gerçek veritabanı dosyası bulunamadı.");
            MigrationToolRunner.EnsureNoDatabaseUsers(source.PathName);

            var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var root = Path.GetFullPath(rehearsalRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Assert.StartsWith(tempRoot, root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(root), "Prova klasörü zaten mevcut; üzerine yazılmasına izin verilmedi.");
            Assert.False(File.Exists(root), "Prova hedefi beklenmeyen bir dosyayla çakışıyor.");

            var copyPath = Path.Combine(root, "transactions-rehearsal.db");
            Assert.False(string.Equals(source.PathName, Path.GetFullPath(copyPath), StringComparison.OrdinalIgnoreCase));
            var beforeVersion = ReadVersionAndIntegrity(source, out var sourceBefore);
            Assert.Equal(1, beforeVersion);
            AssertLegacySchemaDiagnostics(source);
            VerifyPreparedBackupIfSpecified(source, sourceBefore);
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable, root);

            var testDatabase = FinanceDatabase.ForTest(copyPath);
            Assert.True(testDatabase.IsTestDatabase);
            Assert.False(File.Exists(copyPath), "Hedef dosya önceden vardı; kopyalama iptal edildi.");
            using (var sourceConnection = source.OpenReadOnly())
            using (var destinationConnection = testDatabase.CreateTestDatabase())
                sourceConnection.BackupDatabase(destinationConnection);

            Assert.True(File.Exists(copyPath));
            using (var copied = testDatabase.OpenReadOnly())
            {
                using var integrity = copied.CreateCommand();
                integrity.CommandText = "PRAGMA integrity_check;";
                Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar(), CultureInfo.InvariantCulture));
            }
            var copiedVersion = ReadVersionAndIntegrity(testDatabase, out var copiedBefore);
            Assert.Equal(beforeVersion, copiedVersion);
            Assert.Equal(sourceBefore, copiedBefore);

            var migration = new WorkspaceSchemaMigrator(testDatabase).MigrateForTest();
            Assert.Equal(sourceBefore, migration.Before);
            Assert.Equal(migration.Before, migration.After);
            Assert.Equal(migration.VersionAfter, ReadVersionAndIntegrity(testDatabase, out var migratedSnapshot));
            Assert.Equal(sourceBefore, migratedSnapshot);

            // Application factory is now pinned to this exact existing copy; a missing copy must fail closed.
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, copyPath);
            var appDatabase = FinanceDatabase.ForApplication();
            Assert.True(appDatabase.IsTestDatabase);
            Assert.Equal(Path.GetFullPath(copyPath), appDatabase.PathName);
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, Path.Combine(root, "missing.db"));
            Assert.Throws<FileNotFoundException>(() => FinanceDatabase.ForApplication());
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, source.PathName);
            Assert.Throws<InvalidOperationException>(() => FinanceDatabase.ForApplication());
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, copyPath);

            var workspaceStore = new WorkspaceStore(appDatabase);
            var businessId = workspaceStore.Create("Prova işletme", WorkspaceType.Business);
            var personalReader = new ReadOnlyFinanceStore(appDatabase, WorkspaceSchemaMigrator.DefaultWorkspaceId);
            var businessReader = new ReadOnlyFinanceStore(appDatabase, businessId);
            var personalCounts = (personalReader.Load().Transactions.Count, personalReader.LoadBudgets(2026, 11).Count, personalReader.LoadSavingsGoals().Count);

            var transactionWriter = new TransactionWriteStore(appDatabase, businessId);
            var budgetWriter = new BudgetWriteStore(appDatabase, businessId);
            var goalWriter = new SavingsGoalWriteStore(appDatabase, businessId);
            var transactionId = transactionWriter.Add(new FinanceTransaction(0, "Gider", "Geçici prova kaydı", 12.50m, "Prova", new DateTime(2026, 11, 6)));
            transactionWriter.Update(new FinanceTransaction(transactionId, "Gelir", "Geçici prova kaydı güncel", 20m, "Prova", new DateTime(2026, 11, 6)));
            Assert.Single(businessReader.Load().Transactions);
            Assert.Equal(personalCounts.Item1, personalReader.Load().Transactions.Count);
            transactionWriter.Delete(transactionId);

            var budgetId = budgetWriter.Add(new BudgetWriteRecord(0, "Prova", 2026, 11, 100m));
            budgetWriter.Update(new BudgetWriteRecord(budgetId, "Prova", 2026, 11, 125m));
            Assert.Single(businessReader.LoadBudgets(2026, 11));
            Assert.Equal(personalCounts.Item2, personalReader.LoadBudgets(2026, 11).Count);
            budgetWriter.Delete(budgetId);

            var goalId = goalWriter.Add(new SavingsGoalWriteRecord(0, "Geçici prova hedefi", 100m, 10m));
            goalWriter.Update(new SavingsGoalWriteRecord(goalId, "Geçici prova hedefi güncel", 200m, 25m));
            Assert.Single(businessReader.LoadSavingsGoals());
            Assert.Equal(personalCounts.Item3, personalReader.LoadSavingsGoals().Count);
            goalWriter.Delete(goalId);
            Assert.Empty(businessReader.Load().Transactions);
            Assert.Empty(businessReader.LoadBudgets(2026, 11));
            Assert.Empty(businessReader.LoadSavingsGoals());

            // Confirm the actual source is still the same version and has the same aggregate snapshot.
            Assert.Equal(beforeVersion, ReadVersionAndIntegrity(source, out var sourceAfter));
            Assert.Equal(sourceBefore, sourceAfter);
            AssertLegacySchemaDiagnostics(source);

            Console.WriteLine($"REHEARSAL_SOURCE={source.PathName}");
            Console.WriteLine($"REHEARSAL_COPY={copyPath}");
            Console.WriteLine($"REHEARSAL_VERSION={beforeVersion}->{migration.VersionAfter}");
            Console.WriteLine($"REHEARSAL_BEFORE={FormatSnapshot(sourceBefore)}");
            Console.WriteLine($"REHEARSAL_AFTER={FormatSnapshot(migration.After)}");
            Console.WriteLine("REHEARSAL_COPY_INTEGRITY=ok; WORKSPACE_CRUD=pass; SOURCE_UNCHANGED=pass");
        }
        finally
        {
            Environment.SetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable, originalRoot);
            Environment.SetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable, originalTestPath);
        }
    }

    private static int ReadVersionAndIntegrity(FinanceDatabase database, out WorkspaceFinanceSnapshot snapshot)
    {
        using var connection = database.OpenReadOnly();
        using (var integrity = connection.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar(), CultureInfo.InvariantCulture));
        }
        using var version = connection.CreateCommand();
        version.CommandText = "PRAGMA user_version;";
        var schemaVersion = Convert.ToInt32(version.ExecuteScalar(), CultureInfo.InvariantCulture);
        snapshot = ReadAggregateSnapshot(connection);
        return schemaVersion;
    }

    private static void AssertLegacySchemaDiagnostics(FinanceDatabase database)
    {
        using var connection = database.OpenReadOnly();
        using (var foreignKeys = connection.CreateCommand())
        {
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var reader = foreignKeys.ExecuteReader();
            Assert.False(reader.Read(), "Gerçek veritabanında foreign key ihlali bulundu.");
        }

        using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Workspaces'),
                    (SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='FinancialAccounts'),
                    (SELECT COUNT(*) FROM Workspaces);
                """;
            using var reader = schema.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(1L, reader.GetInt64(0));
            Assert.Equal(0L, reader.GetInt64(1));
            Assert.Equal(1L, reader.GetInt64(2));
            Console.WriteLine($"LEGACY_WORKSPACES={reader.GetInt64(2)}; LEGACY_FOREIGN_KEY_VIOLATIONS=0; ACCOUNT_ID_COLUMN=absent");
        }

        using (var columns = connection.CreateCommand())
        {
            columns.CommandText = "PRAGMA table_info(Transactions);";
            using var reader = columns.ExecuteReader();
            var hasAccountId = false;
            while (reader.Read())
                hasAccountId |= string.Equals(reader.GetString(1), "AccountId", StringComparison.OrdinalIgnoreCase);
            Assert.False(hasAccountId, "Şema 1'de beklenmeyen AccountId kolonu bulundu.");
        }
    }

    private static void VerifyPreparedBackupIfSpecified(FinanceDatabase source, WorkspaceFinanceSnapshot sourceSnapshot)
    {
        var backupPath = Environment.GetEnvironmentVariable("PFT_PREPARE_BACKUP_PATH");
        if (string.IsNullOrWhiteSpace(backupPath))
            return;

        var fullBackupPath = Path.GetFullPath(backupPath);
        Assert.True(File.Exists(fullBackupPath), "Belirtilen kalıcı yedek bulunamadı.");
        Assert.False(string.Equals(source.PathName, fullBackupPath, StringComparison.OrdinalIgnoreCase));
        var backup = FinanceDatabase.ForReadOnlySource(fullBackupPath);
        Assert.Equal(1, ReadVersionAndIntegrity(backup, out var backupSnapshot));
        Assert.Equal(sourceSnapshot, backupSnapshot);
        AssertLegacySchemaDiagnostics(backup);

        using var stream = File.OpenRead(fullBackupPath);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        Console.WriteLine($"PREPARED_BACKUP={fullBackupPath}; BYTES={new FileInfo(fullBackupPath).Length}; SHA256={hash}; SCHEMA=1; SNAPSHOT_MATCH=pass");
    }

    private static WorkspaceFinanceSnapshot ReadAggregateSnapshot(SqliteConnection connection)
    {
        var transactionCount = 0;
        decimal income = 0m, expense = 0m;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Type, Amount FROM Transactions ORDER BY Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                transactionCount++;
                var amount = decimal.Parse(reader.GetString(1), NumberStyles.Number, CultureInfo.InvariantCulture);
                if (reader.GetString(0) == "Gelir") income += amount;
                else if (reader.GetString(0) == "Gider") expense += amount;
                else throw new InvalidDataException("Kaynakta desteklenmeyen işlem türü var.");
            }
        }
        var budgetCount = 0;
        decimal budgetTotal = 0m;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT LimitAmount FROM MonthlyBudgets ORDER BY Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read()) { budgetCount++; budgetTotal += decimal.Parse(reader.GetString(0), NumberStyles.Number, CultureInfo.InvariantCulture); }
        }
        var goalCount = 0;
        decimal targetTotal = 0m, savedTotal = 0m;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT TargetAmount, SavedAmount FROM SavingsGoals ORDER BY Id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                goalCount++;
                targetTotal += decimal.Parse(reader.GetString(0), NumberStyles.Number, CultureInfo.InvariantCulture);
                savedTotal += decimal.Parse(reader.GetString(1), NumberStyles.Number, CultureInfo.InvariantCulture);
            }
        }
        return new WorkspaceFinanceSnapshot(transactionCount, income, expense, budgetCount, budgetTotal, goalCount, targetTotal, savedTotal);
    }

    private static string FormatSnapshot(WorkspaceFinanceSnapshot snapshot) =>
        $"transactions={snapshot.TransactionCount}; income={snapshot.IncomeTotal}; expenses={snapshot.ExpenseTotal}; " +
        $"budgets={snapshot.BudgetCount}/{snapshot.BudgetLimitTotal}; goals={snapshot.SavingsGoalCount}/{snapshot.SavingsTargetTotal}/{snapshot.SavingsSavedTotal}";

    private static string DefaultApplicationPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PersonalFinanceTracker", "transactions.db");

    [Theory]
    [InlineData("0")]
    [InlineData("-1,25")]
    public void BudgetWriteStore_RejectsNonPositiveLimitsBeforeAnyWrite(string input)
    {
        using var fixture = new TemporaryFinanceDatabase();
        Assert.True(TurkishAmountParser.TryParse(input, out var amount));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new BudgetWriteStore(fixture.Database).Add(new BudgetWriteRecord(0, "Market", 2026, 10, amount)));

        Assert.False(Directory.Exists(Path.Combine(fixture.DirectoryPath, "Backups")));
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigration_PreservesLegacyRecordsAndAssignsPersonalWorkspace()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);

        var result = migrator.MigrateForTest();

        Assert.Equal(0, result.VersionBefore);
        Assert.Equal(1, result.VersionAfter);
        Assert.Equal(WorkspaceSchemaMigrator.DefaultWorkspaceId, result.DefaultWorkspaceId);
        Assert.False(result.WasAlreadyCurrent);
        Assert.NotNull(result.VerifiedBackupPath);
        Assert.Equal(result.Before, result.After);
        Assert.Equal(new WorkspaceFinanceSnapshot(2, 5000m, 2450.50m, 1, 3000m, 1, 10000m, 1250.25m), result.After);

        using var db = fixture.Database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM Workspaces WHERE Id = 1 AND Name = 'Kişisel' AND Type = 'Personal'),
                (SELECT COUNT(*) FROM Transactions WHERE WorkspaceId = 1),
                (SELECT COUNT(*) FROM MonthlyBudgets WHERE WorkspaceId = 1),
                (SELECT COUNT(*) FROM SavingsGoals WHERE WorkspaceId = 1),
                (SELECT Id FROM Transactions WHERE Description = 'Eski maaş'),
                (SELECT Id FROM MonthlyBudgets WHERE Category = 'Market'),
                (SELECT Id FROM SavingsGoals WHERE Name = 'Acil rezerv');
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(2L, reader.GetInt64(1));
        Assert.Equal(1L, reader.GetInt64(2));
        Assert.Equal(1L, reader.GetInt64(3));
        Assert.Equal(7L, reader.GetInt64(4));
        Assert.Equal(11L, reader.GetInt64(5));
        Assert.Equal(15L, reader.GetInt64(6));

        using (var transactions = db.CreateCommand())
        {
            transactions.CommandText = "SELECT Id, Type, Description, Amount, Category, TransactionDate, WorkspaceId FROM Transactions ORDER BY Id;";
            using var rows = transactions.ExecuteReader();
            Assert.True(rows.Read());
            Assert.Equal(7, rows.GetInt32(0));
            Assert.Equal("Gelir", rows.GetString(1));
            Assert.Equal("Eski maaş", rows.GetString(2));
            Assert.Equal("5000", rows.GetString(3));
            Assert.Equal("Maaş", rows.GetString(4));
            Assert.Equal("2026-01-01", rows.GetString(5));
            Assert.Equal(1, rows.GetInt32(6));
            Assert.True(rows.Read());
            Assert.Equal(8, rows.GetInt32(0));
            Assert.Equal("Gider", rows.GetString(1));
            Assert.Equal("Eski market", rows.GetString(2));
            Assert.Equal("2450.50", rows.GetString(3));
            Assert.Equal("Market", rows.GetString(4));
            Assert.Equal("2026-01-02", rows.GetString(5));
            Assert.Equal(1, rows.GetInt32(6));
            Assert.False(rows.Read());
        }
        using (var budget = db.CreateCommand())
        {
            budget.CommandText = "SELECT Id, Category, Year, Month, LimitAmount, WorkspaceId FROM MonthlyBudgets;";
            using var row = budget.ExecuteReader();
            Assert.True(row.Read());
            Assert.Equal(11, row.GetInt32(0));
            Assert.Equal("Market", row.GetString(1));
            Assert.Equal(2026, row.GetInt32(2));
            Assert.Equal(1, row.GetInt32(3));
            Assert.Equal("3000", row.GetString(4));
            Assert.Equal(1, row.GetInt32(5));
        }
        using (var goal = db.CreateCommand())
        {
            goal.CommandText = "SELECT Id, Name, TargetAmount, SavedAmount, CreatedAt, WorkspaceId FROM SavingsGoals;";
            using var row = goal.ExecuteReader();
            Assert.True(row.Read());
            Assert.Equal(15, row.GetInt32(0));
            Assert.Equal("Acil rezerv", row.GetString(1));
            Assert.Equal("10000", row.GetString(2));
            Assert.Equal("1250.25", row.GetString(3));
            Assert.Equal("2026-01-03", row.GetString(4));
            Assert.Equal(1, row.GetInt32(5));
        }
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigration_IsIdempotentAndDoesNotCreateAnotherBackup()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);
        migrator.MigrateForTest();
        var backupsBefore = Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db");

        var second = migrator.MigrateForTest();
        Assert.Equal(1, second.VersionBefore);
        Assert.Equal(2, second.VersionAfter);
        Assert.False(second.WasAlreadyCurrent);
        var backupsAfterVersionTwo = Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db");
        Assert.Equal(backupsBefore.Length + 1, backupsAfterVersionTwo.Length);

        var third = migrator.MigrateForTest();
        Assert.Equal(2, third.VersionBefore);
        Assert.Equal(3, third.VersionAfter);
        Assert.False(third.WasAlreadyCurrent);
        var backupsAfterVersionThree = Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db");
        Assert.Equal(backupsAfterVersionTwo.Length + 1, backupsAfterVersionThree.Length);

        var fourth = migrator.MigrateForTest();
        Assert.Equal(3, fourth.VersionBefore);
        Assert.Equal(4, fourth.VersionAfter);
        var fifth = migrator.MigrateForTest();
        Assert.True(fifth.WasAlreadyCurrent);
        Assert.Equal(4, fifth.VersionBefore);
        Assert.Equal(4, fifth.VersionAfter);
        Assert.Null(fifth.VerifiedBackupPath);
        Assert.Equal(backupsAfterVersionThree.Length + 1, Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db").Length);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void AccountsMigration_FromWorkspaceSchemaOnePreservesLegacyFinanceAndAddsNullableAccountLink()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);
        migrator.MigrateForTest();
        var v1 = migrator.MigrateForTest();
        Assert.Equal(1, v1.VersionBefore);
        Assert.Equal(2, v1.VersionAfter);
        Assert.Equal(v1.Before, v1.After);
        using var connection = fixture.Database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*), SUM(CASE WHEN AccountId IS NULL THEN 1 ELSE 0 END) FROM Transactions;";
        using var reader = command.ExecuteReader(); Assert.True(reader.Read());
        Assert.Equal(2L, reader.GetInt64(0)); Assert.Equal(2L, reader.GetInt64(1));
        using var version = connection.CreateCommand(); version.CommandText = "PRAGMA user_version;";
        Assert.Equal(2L, Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture));
        Assert.True(fixture.Database.SupportsAccountsSchema());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void AccountMovementsMigration_FromSchemaTwoCreatesLedgerWithoutChangingLegacyFinance()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);
        migrator.MigrateForTest();
        migrator.MigrateForTest();
        var before = ReadVersionAndIntegrity(fixture.Database, out var snapshotBefore);
        Assert.Equal(2, before);
        var result = migrator.MigrateForTest();
        Assert.Equal(2, result.VersionBefore);
        Assert.Equal(3, result.VersionAfter);
        Assert.Equal(result.Before, result.After);
        Assert.Equal(snapshotBefore, result.After);
        Assert.True(fixture.Database.SupportsAccountsSchema());
        Assert.True(fixture.Database.SupportsAccountMovementsSchema());

        using (var connection = fixture.Database.OpenReadOnly())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*),SUM(CASE WHEN AccountId IS NULL THEN 1 ELSE 0 END) FROM Transactions;";
            using var reader = command.ExecuteReader(); Assert.True(reader.Read());
            Assert.Equal(2L, reader.GetInt64(0)); Assert.Equal(2L, reader.GetInt64(1));
            using var foreignKeys = connection.CreateCommand(); foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var foreignRows = foreignKeys.ExecuteReader(); Assert.False(foreignRows.Read());
        }
        var recurring = migrator.MigrateForTest();
        Assert.Equal(3, recurring.VersionBefore);
        Assert.Equal(4, recurring.VersionAfter);
        Assert.True(fixture.Database.SupportsRecurringSchema());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void AccountTransfer_UpdatesBothBalancesAtomicallyButNotIncomeExpense_AndCanBeEditedOrCancelled()
    {
        using var fixture = new TemporaryFinanceDatabase();
        MigrateToVersionThree(fixture.Database);
        var accounts = new FinancialAccountStore(fixture.Database, 1);
        var bankId = accounts.Create(new FinancialAccountInput("Banka", FinancialAccountType.Bank, "Test Bankası", "TRY", 50000m, 0m, 0m));
        var cashId = accounts.Create(new FinancialAccountInput("Nakit", FinancialAccountType.Cash, null, "TRY", 5000m, 0m, 0m));
        var secondBankId = accounts.Create(new FinancialAccountInput("İkinci banka", FinancialAccountType.Bank, "Başka Banka", "TRY", 2000m, 0m, 0m));
        var movementStore = new AccountMovementStore(fixture.Database, 1);
        var input = new AccountMovementInput(AccountMovementType.Transfer, bankId, cashId, 10000m, "TRY", new DateTime(2026, 11, 10), "Banka hesabından nakde", Guid.NewGuid().ToString("N"));

        var id = movementStore.Create(input);
        var after = accounts.Load();
        var bank = Assert.Single(after, x => x.Id == bankId);
        var cash = Assert.Single(after, x => x.Id == cashId);
        Assert.Equal(40000m, bank.Balance);
        Assert.Equal(15000m, cash.Balance);
        Assert.Equal(57000m, after.Where(x => x.Type != FinancialAccountType.CreditCard && x.CurrencyCode == "TRY").Sum(x => x.Balance));
        Assert.Equal(0m, bank.Income + cash.Income);
        Assert.Equal(0m, bank.Expense + cash.Expense);
        Assert.Single(movementStore.Load());
        Assert.Empty(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions);
        AssertApplicationDatabaseIsBlocked();

        var edit = input with { SourceAccountId = cashId, TargetAccountId = secondBankId, Amount = 4000m, Description = "Nakit ikinci bankaya" };
        movementStore.Update(id, edit);
        after = accounts.Load();
        Assert.Equal(50000m, Assert.Single(after, x => x.Id == bankId).Balance);
        Assert.Equal(1000m, Assert.Single(after, x => x.Id == cashId).Balance);
        Assert.Equal(6000m, Assert.Single(after, x => x.Id == secondBankId).Balance);
        Assert.Equal(0m, new FinancialReportService().Create([], new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)).Income);

        movementStore.Cancel(id);
        after = accounts.Load();
        Assert.Equal(50000m, Assert.Single(after, x => x.Id == bankId).Balance);
        Assert.Equal(5000m, Assert.Single(after, x => x.Id == cashId).Balance);
        Assert.Equal(2000m, Assert.Single(after, x => x.Id == secondBankId).Balance);
        Assert.True(Assert.Single(movementStore.Load()).IsCancelled);
        Assert.Empty(movementStore.Load(includeCancelled: false));
        Assert.Throws<InvalidOperationException>(() => movementStore.Cancel(id));
        Assert.Throws<InvalidOperationException>(() => accounts.Delete(cashId));
    }

    [Fact]
    public void CreditCardPayment_ChangesBankAndDebtWithoutChangingIncomeExpense_AndSupportsEditCancel()
    {
        using var fixture = new TemporaryFinanceDatabase();
        MigrateToVersionThree(fixture.Database);
        var accounts = new FinancialAccountStore(fixture.Database, 1);
        var bankId = accounts.Create(new FinancialAccountInput("Banka", FinancialAccountType.Bank, "Test Bankası", "TRY", 50000m, 0m, 0m));
        var cardId = accounts.Create(new FinancialAccountInput("Kart", FinancialAccountType.CreditCard, "Kart Bankası", "TRY", 0m, 100000m, 20000m));
        var transactions = new TransactionWriteStore(fixture.Database, 1);
        transactions.Add(new FinanceTransaction(0, "Gider", "Kart alışverişi", 3000m, "Market", new DateTime(2026, 11, 5), cardId));
        var movementStore = new AccountMovementStore(fixture.Database, 1);
        var input = new AccountMovementInput(AccountMovementType.CreditCardPayment, bankId, cardId, 5000m, "TRY", new DateTime(2026, 11, 10), "Kart ödemesi", Guid.NewGuid().ToString("N"));

        var id = movementStore.Create(input);
        var bank = Assert.Single(accounts.Load(), x => x.Id == bankId);
        var card = Assert.Single(accounts.Load(), x => x.Id == cardId);
        Assert.Equal(45000m, bank.Balance);
        Assert.Equal(18000m, card.Debt);
        Assert.Equal(82000m, card.AvailableCredit);
        var reportRows = new ReadOnlyFinanceStore(fixture.Database, 1).LoadTransactionsBetween(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));
        var report = new FinancialReportService().Create(reportRows, new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));
        Assert.Equal(0m, report.Income);
        Assert.Equal(3000m, report.Expense);

        Assert.Throws<InvalidOperationException>(() => movementStore.Create(input with { Amount = 23001m, IdempotencyKey = Guid.NewGuid().ToString("N") }));
        Assert.Single(movementStore.Load());
        movementStore.Update(id, input with { Amount = 7000m, Description = "Güncellenen ödeme" });
        bank = Assert.Single(accounts.Load(), x => x.Id == bankId);
        card = Assert.Single(accounts.Load(), x => x.Id == cardId);
        Assert.Equal(43000m, bank.Balance);
        Assert.Equal(16000m, card.Debt);
        Assert.Equal(84000m, card.AvailableCredit);

        movementStore.Cancel(id);
        bank = Assert.Single(accounts.Load(), x => x.Id == bankId);
        card = Assert.Single(accounts.Load(), x => x.Id == cardId);
        Assert.Equal(50000m, bank.Balance);
        Assert.Equal(23000m, card.Debt);
        Assert.Equal(77000m, card.AvailableCredit);
        Assert.Equal(3000m, report.Expense);
    }

    [Fact]
    public void AccountMovement_RejectsInvalidAccountsCurrenciesWorkspaceArchiveInsufficientFundsAndDuplicateKey()
    {
        using var fixture = new TemporaryFinanceDatabase();
        MigrateToVersionThree(fixture.Database);
        var accounts = new FinancialAccountStore(fixture.Database, 1);
        var emptyBank = accounts.Create(new FinancialAccountInput("Boş banka", FinancialAccountType.Bank, "Banka", "TRY", 0m, 0m, 0m));
        var cash = accounts.Create(new FinancialAccountInput("Nakit", FinancialAccountType.Cash, null, "TRY", 1000m, 0m, 0m));
        var usd = accounts.Create(new FinancialAccountInput("Dolar", FinancialAccountType.Cash, null, "USD", 1000m, 0m, 0m));
        var card = accounts.Create(new FinancialAccountInput("Kart", FinancialAccountType.CreditCard, "Kart Bankası", "TRY", 0m, 5000m, 1000m));
        var businessId = new WorkspaceStore(fixture.Database).Create("İşletme", WorkspaceType.Business);
        var businessCash = new FinancialAccountStore(fixture.Database, businessId).Create(new FinancialAccountInput("İşletme nakit", FinancialAccountType.Cash, null, "TRY", 1000m, 0m, 0m));
        var store = new AccountMovementStore(fixture.Database, 1);

        AccountMovementInput Make(AccountMovementType type, int source, int target, decimal amount = 100m, string? key = null) =>
            new(type, source, target, amount, "TRY", new DateTime(2026, 11, 10), "Test hareket", key ?? Guid.NewGuid().ToString("N"));

        Assert.Throws<ArgumentException>(() => store.Create(Make(AccountMovementType.Transfer, cash, cash)));
        Assert.Throws<InvalidOperationException>(() => store.Create(Make(AccountMovementType.Transfer, cash, businessCash)));
        Assert.Throws<InvalidOperationException>(() => store.Create(Make(AccountMovementType.Transfer, cash, usd)));
        Assert.Throws<InvalidOperationException>(() => store.Create(Make(AccountMovementType.Transfer, emptyBank, cash)));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(Make(AccountMovementType.Transfer, cash, emptyBank, 0m)));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(Make(AccountMovementType.Transfer, cash, emptyBank, -1m)));
        Assert.Throws<InvalidOperationException>(() => store.Create(Make(AccountMovementType.CreditCardPayment, cash, card, 1001m)));
        Assert.Throws<InvalidOperationException>(() => store.Create(Make(AccountMovementType.Transfer, card, cash)));

        accounts.SetArchived(emptyBank, true);
        Assert.Throws<InvalidOperationException>(() => store.Create(Make(AccountMovementType.Transfer, cash, emptyBank)));
        accounts.SetArchived(emptyBank, false);

        var uniqueKey = Guid.NewGuid().ToString("N");
        store.Create(Make(AccountMovementType.Transfer, cash, emptyBank, 100m, uniqueKey));
        Assert.Throws<InvalidOperationException>(() => store.Create(Make(AccountMovementType.Transfer, cash, emptyBank, 100m, uniqueKey)));
        Assert.Single(store.Load(includeCancelled: false));
        using var connection = fixture.Database.OpenReadOnly();
        using var fk = connection.CreateCommand(); fk.CommandText = "PRAGMA foreign_key_check;";
        using var rows = fk.ExecuteReader(); Assert.False(rows.Read());
    }

    [Fact]
    public void FinancialAccounts_AreWorkspaceScopedAndBalancesReflectLinkedTransactions()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        var personal = new FinancialAccountStore(fixture.Database, 1);
        var cashId = personal.Create(new FinancialAccountInput("Cüzdan", FinancialAccountType.Cash, null, "TRY", 500m, 0m, 0m));
        var cardId = personal.Create(new FinancialAccountInput("Banka Kartı", FinancialAccountType.CreditCard, "Örnek Banka", "TRY", 0m, 10000m, 1200m));
        var txStore = new TransactionWriteStore(fixture.Database, 1);
        var incomeId = txStore.Add(new FinanceTransaction(0, "Gelir", "Nakit gelir", 200m, "Diğer", new DateTime(2026, 11, 2), cashId));
        txStore.Add(new FinanceTransaction(0, "Gider", "Nakit gider", 75m, "Market", new DateTime(2026, 11, 3), cashId));
        var cardExpenseId = txStore.Add(new FinanceTransaction(0, "Gider", "Kart harcaması", 300m, "Market", new DateTime(2026, 11, 4), cardId));

        var accounts = personal.Load();
        var cash = Assert.Single(accounts, a => a.Id == cashId);
        Assert.Equal(625m, cash.Balance);
        var card = Assert.Single(accounts, a => a.Id == cardId);
        Assert.Equal(1500m, card.Debt);
        Assert.Equal(8500m, card.AvailableCredit);

        txStore.Update(new FinanceTransaction(incomeId, "Gelir", "Nakit gelir düzeltildi", 250m, "Diğer", new DateTime(2026, 11, 2), cashId));
        Assert.Equal(675m, Assert.Single(personal.Load(), a => a.Id == cashId).Balance);
        txStore.Delete(cardExpenseId);
        Assert.Equal(1200m, Assert.Single(personal.Load(), a => a.Id == cardId).Debt);
        Assert.Throws<InvalidOperationException>(() => personal.Update(cashId,
            new FinancialAccountInput("Cüzdan", FinancialAccountType.Cash, null, "TRY", 501m, 0m, 0m)));
        Assert.Throws<ArgumentException>(() => personal.Create(
            new FinancialAccountInput("Geçersiz kart", FinancialAccountType.CreditCard, null, "TRY", 0m, 100m, 101m)));

        var usdId = personal.Create(new FinancialAccountInput("Döviz cüzdanı", FinancialAccountType.Cash, null, "USD", 100m, 0m, 0m));
        Assert.Equal("100,00 USD", Assert.Single(personal.Load(), a => a.Id == usdId).PrimaryValue);

        var businessId = new WorkspaceStore(fixture.Database).Create("Test işletmesi", WorkspaceType.Business);
        var business = new FinancialAccountStore(fixture.Database, businessId);
        Assert.Empty(business.Load());
        Assert.Throws<InvalidOperationException>(() => new TransactionWriteStore(fixture.Database, businessId)
            .Add(new FinanceTransaction(0, "Gelir", "Yabancı hesap", 10m, "Diğer", DateTime.Today, cashId)));

        personal.SetArchived(cashId, true);
        Assert.DoesNotContain(personal.Load(), a => a.Id == cashId);
        Assert.True(Assert.Single(personal.Load(includeArchived: true), a => a.Id == cashId).IsArchived);
        Assert.Throws<InvalidOperationException>(() => txStore.Add(
            new FinanceTransaction(0, "Gider", "Arşivli hesaba yeni kayıt", 1m, "Diğer", new DateTime(2026, 11, 5), cashId)));
        Assert.Contains(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions, x => x.Id == incomeId);
        personal.SetArchived(cashId, false);
        Assert.False(Assert.Single(personal.Load(), a => a.Id == cashId).IsArchived);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialAccountDelete_RemovesOnlyUnlinkedAccountInSelectedWorkspace()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();

        var personal = new FinancialAccountStore(fixture.Database, 1);
        var deletableId = personal.Create(new FinancialAccountInput("Geçici nakit", FinancialAccountType.Cash, null, "TRY", 0m, 0m, 0m));
        var linkedId = personal.Create(new FinancialAccountInput("İşlemli banka", FinancialAccountType.Bank, "Test Bankası", "TRY", 100m, 0m, 0m));
        var businessId = new WorkspaceStore(fixture.Database).Create("Silme testi işletmesi", WorkspaceType.Business);
        var business = new FinancialAccountStore(fixture.Database, businessId);
        var businessAccountId = business.Create(new FinancialAccountInput("İşletme hesabı", FinancialAccountType.Bank, "İşletme Bankası", "TRY", 200m, 0m, 0m));

        var transactions = new TransactionWriteStore(fixture.Database, 1);
        var transactionId = transactions.Add(new FinanceTransaction(0, "Gider", "Hesap geçmişi", 25m, "Diğer", new DateTime(2026, 11, 2), linkedId));

        var backupsBeforeDelete = Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db").Length;
        personal.Delete(deletableId);
        var backups = Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db");
        Assert.Equal(backupsBeforeDelete + 1, backups.Length);
        using (var backup = fixture.Database.OpenBackupReadOnly(backups.OrderBy(path => path, StringComparer.Ordinal).Last()))
        using (var backupIntegrity = backup.CreateCommand())
        {
            backupIntegrity.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", backupIntegrity.ExecuteScalar());
        }
        Assert.DoesNotContain(personal.Load(includeArchived: true), account => account.Id == deletableId);
        Assert.Throws<InvalidOperationException>(() => personal.Delete(linkedId));
        Assert.Contains(personal.Load(includeArchived: true), account => account.Id == linkedId);
        Assert.Throws<InvalidOperationException>(() => personal.Delete(businessAccountId));
        Assert.Contains(business.Load(includeArchived: true), account => account.Id == businessAccountId);
        Assert.Equal(transactionId, Assert.Single(new ReadOnlyFinanceStore(fixture.Database).Load().Transactions).Id);

        using var connection = fixture.Database.OpenReadOnly();
        using var integrity = connection.CreateCommand(); integrity.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", integrity.ExecuteScalar());
        using var foreignKeys = connection.CreateCommand(); foreignKeys.CommandText = "PRAGMA foreign_key_check;";
        using var violations = foreignKeys.ExecuteReader(); Assert.False(violations.Read());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void FinancialAccountCrud_ValidatesPersistsAndKeepsAccountAndTransactionHistorySeparate()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        var store = new FinancialAccountStore(fixture.Database, 1);

        Assert.Throws<ArgumentException>(() => store.Create(new FinancialAccountInput(" ", FinancialAccountType.Cash, null, "TRY", 0m, 0m, 0m)));
        Assert.Throws<ArgumentException>(() => store.Create(new FinancialAccountInput("Döviz", FinancialAccountType.Cash, null, "T1Y", 0m, 0m, 0m)));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(new FinancialAccountInput("Negatif bakiye", FinancialAccountType.Cash, null, "TRY", -1m, 0m, 0m)));
        Assert.Throws<ArgumentException>(() => store.Create(new FinancialAccountInput("Limit aşımı", FinancialAccountType.CreditCard, null, "TRY", 0m, 100m, 101m)));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(new FinancialAccountInput("Negatif limit", FinancialAccountType.CreditCard, null, "TRY", 0m, -1m, 0m)));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(new FinancialAccountInput("Negatif borç", FinancialAccountType.CreditCard, null, "TRY", 0m, 100m, -1m)));

        var cashId = store.Create(new FinancialAccountInput("Cüzdan", FinancialAccountType.Cash, null, "TRY", 5000m, 0m, 0m));
        var bankId = store.Create(new FinancialAccountInput("Maaş hesabı", FinancialAccountType.Bank, "İlk Banka", "TRY", 25000m, 0m, 0m));
        var cardId = store.Create(new FinancialAccountInput("Kart", FinancialAccountType.CreditCard, "Kart Bankası", "TRY", 0m, 100000m, 20000m));
        Assert.Equal(5000m, Assert.Single(store.Load(), x => x.Id == cashId).Balance);
        Assert.Equal(25000m, Assert.Single(store.Load(), x => x.Id == bankId).Balance);
        Assert.Equal(20000m, Assert.Single(store.Load(), x => x.Id == cardId).Debt);
        Assert.Equal(80000m, Assert.Single(store.Load(), x => x.Id == cardId).AvailableCredit);
        Assert.Equal(3, store.Load(includeArchived: true).Select(x => x.Id).Distinct().Count());

        store.Update(cashId, new FinancialAccountInput("Cüzdan", FinancialAccountType.Cash, null, "TRY", 6000m, 0m, 0m));
        Assert.Equal(6000m, Assert.Single(new FinancialAccountStore(fixture.Database, 1).Load(), x => x.Id == cashId).Balance);
        store.Update(cardId, new FinancialAccountInput("Kart", FinancialAccountType.CreditCard, "Kart Bankası", "TRY", 0m, 120000m, 20000m));
        Assert.Equal(100000m, Assert.Single(store.Load(), x => x.Id == cardId).AvailableCredit);

        store.Update(bankId, new FinancialAccountInput("Maaş hesabı güncel", FinancialAccountType.Bank, "Yeni Banka", "TRY", 25000m, 0m, 0m));
        var persisted = Assert.Single(new FinancialAccountStore(fixture.Database, 1).Load(), x => x.Id == bankId);
        Assert.Equal("Maaş hesabı güncel", persisted.Name);
        Assert.Equal("Yeni Banka", persisted.BankName);
        new TransactionWriteStore(fixture.Database, 1).Add(
            new FinanceTransaction(0, "Gelir", "Hesaba bağlı kayıt", 10m, "Diğer", new DateTime(2026, 11, 1), bankId));
        Assert.Throws<InvalidOperationException>(() => store.Update(bankId,
            new FinancialAccountInput("Farklı para", FinancialAccountType.Bank, "Yeni Banka", "USD", 25000m, 0m, 0m)));

        store.SetArchived(bankId, true);
        Assert.DoesNotContain(store.Load(), x => x.Id == bankId);
        Assert.True(Assert.Single(store.Load(includeArchived: true), x => x.Id == bankId).IsArchived);
        store.SetArchived(bankId, false);
        Assert.Contains(store.Load(), x => x.Id == bankId);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void LinkedTransactionLifecycle_RecalculatesBankAndCreditCardBalancesAndLeavesUnlinkedRowsOut()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        var workspaceId = 1;
        var accounts = new FinancialAccountStore(fixture.Database, workspaceId);
        var bankId = accounts.Create(new FinancialAccountInput("Banka", FinancialAccountType.Bank, "Test Bankası", "TRY", 50000m, 0m, 0m));
        var secondBankId = accounts.Create(new FinancialAccountInput("İkinci banka", FinancialAccountType.Bank, "Başka Banka", "TRY", 0m, 0m, 0m));
        var cardId = accounts.Create(new FinancialAccountInput("Kredi kartı", FinancialAccountType.CreditCard, "Kart Bankası", "TRY", 0m, 100000m, 20000m));
        var transactions = new TransactionWriteStore(fixture.Database, workspaceId);

        var incomeId = transactions.Add(new FinanceTransaction(0, "Gelir", "Maaş", 10000m, "Maaş", new DateTime(2026, 11, 1), bankId));
        Assert.Equal(60000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);
        var expenseId = transactions.Add(new FinanceTransaction(0, "Gider", "Fatura", 3000m, "Fatura", new DateTime(2026, 11, 2), bankId));
        Assert.Equal(57000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);
        transactions.Update(new FinanceTransaction(expenseId, "Gider", "Düzenlenmiş fatura", 5000m, "Fatura", new DateTime(2026, 11, 2), bankId));
        Assert.Equal(55000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);
        transactions.Delete(incomeId);
        Assert.Equal(45000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);
        transactions.Delete(expenseId);
        Assert.Equal(50000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);

        var unlinkedId = transactions.Add(new FinanceTransaction(0, "Gelir", "Hesapsız", 400m, "Diğer", new DateTime(2026, 11, 3)));
        Assert.Equal(50000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);
        var transferByEditId = transactions.Add(new FinanceTransaction(0, "Gelir", "Hesap değişimi", 1000m, "Diğer", new DateTime(2026, 11, 4), bankId));
        Assert.Equal(51000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);
        transactions.Update(new FinanceTransaction(transferByEditId, "Gelir", "Hesap değişimi", 1000m, "Diğer", new DateTime(2026, 11, 4), secondBankId));
        Assert.Equal(50000m, Assert.Single(accounts.Load(), x => x.Id == bankId).Balance);
        Assert.Equal(1000m, Assert.Single(accounts.Load(), x => x.Id == secondBankId).Balance);

        var cardExpenseId = transactions.Add(new FinanceTransaction(0, "Gider", "Kart harcaması", 5000m, "Market", new DateTime(2026, 11, 5), cardId));
        var card = Assert.Single(accounts.Load(), x => x.Id == cardId);
        Assert.Equal(25000m, card.Debt); Assert.Equal(75000m, card.AvailableCredit); Assert.Equal(0m, card.Balance);
        transactions.Update(new FinanceTransaction(cardExpenseId, "Gider", "Kart harcaması", 8000m, "Market", new DateTime(2026, 11, 5), cardId));
        card = Assert.Single(accounts.Load(), x => x.Id == cardId);
        Assert.Equal(28000m, card.Debt); Assert.Equal(72000m, card.AvailableCredit); Assert.Equal(0m, card.Balance);
        transactions.Delete(cardExpenseId);
        card = Assert.Single(accounts.Load(), x => x.Id == cardId);
        Assert.Equal(20000m, card.Debt); Assert.Equal(80000m, card.AvailableCredit);

        var dashboard = new ReadOnlyFinanceStore(fixture.Database, workspaceId).Load();
        Assert.Equal(1400m, dashboard.Transactions.Where(x => x.Type == "Gelir").Sum(x => x.Amount));
        Assert.Equal(0m, dashboard.Transactions.Where(x => x.Type == "Gider").Sum(x => x.Amount));
        Assert.Contains(dashboard.Transactions, x => x.Id == unlinkedId && x.AccountId is null);
        var businessId = new WorkspaceStore(fixture.Database).Create("İşletme", WorkspaceType.Business);
        var businessAccount = new FinancialAccountStore(fixture.Database, businessId).Create(
            new FinancialAccountInput("İşletme hesabı", FinancialAccountType.Bank, "İşletme Bankası", "TRY", 0m, 0m, 0m));
        Assert.Throws<InvalidOperationException>(() => transactions.Add(
            new FinanceTransaction(0, "Gider", "Yanlış çalışma alanı", 1m, "Diğer", DateTime.Today, businessAccount)));
        var report = new FinancialReportService().Create(
            new ReadOnlyFinanceStore(fixture.Database, workspaceId).LoadTransactionsBetween(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)),
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));
        Assert.Equal(1400m, report.Income);
        Assert.Equal(0m, report.Expense);
        Assert.Equal(1400m, report.NetCashFlow);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceAndAccountsMigrations_RunFromLegacyVersionZeroThroughVersionTwoWithoutLosingRows()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);

        var toWorkspaceSchema = migrator.MigrateForTest();
        Assert.Equal(0, toWorkspaceSchema.VersionBefore);
        Assert.Equal(1, toWorkspaceSchema.VersionAfter);
        var toAccountSchema = migrator.MigrateForTest();
        Assert.Equal(1, toAccountSchema.VersionBefore);
        Assert.Equal(2, toAccountSchema.VersionAfter);
        Assert.Equal(toWorkspaceSchema.After, toAccountSchema.After);

        using var connection = fixture.Database.OpenReadOnly();
        using var version = connection.CreateCommand(); version.CommandText = "PRAGMA user_version;";
        Assert.Equal(2L, Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture));
        using var rows = connection.CreateCommand();
        rows.CommandText = "SELECT COUNT(*),SUM(CASE WHEN AccountId IS NULL THEN 1 ELSE 0 END) FROM Transactions;";
        using var reader = rows.ExecuteReader(); Assert.True(reader.Read());
        Assert.Equal(2L, reader.GetInt64(0)); Assert.Equal(2L, reader.GetInt64(1));
        using var integrity = connection.CreateCommand(); integrity.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", integrity.ExecuteScalar());
        using var foreignKeys = connection.CreateCommand(); foreignKeys.CommandText = "PRAGMA foreign_key_check;";
        using var violations = foreignKeys.ExecuteReader(); Assert.False(violations.Read());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigration_RestoresTheSameTemporaryDatabaseToSchemaOneFromVerifiedBackup()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);
        var versionOne = migrator.MigrateForTest();
        var versionTwo = migrator.MigrateForTest();
        Assert.Equal(1, versionOne.VersionAfter);
        Assert.Equal(2, versionTwo.VersionAfter);
        Assert.NotNull(versionTwo.VerifiedBackupPath);
        Assert.True(fixture.Database.SupportsAccountsSchema());

        new TransactionWriteStore(fixture.Database, 1).Add(
            new FinanceTransaction(0, "Gelir", "Yalnızca prova kaydı", 1m, "Test", new DateTime(2026, 11, 10)));

        var path = fixture.Database.PathName;
        var approval = WorkspaceMigrationApproval.Create(path, $"MIGRATE {path}");
        new WorkspaceSchemaMigrator(fixture.Database, approval)
            .RestoreApprovedBackupAfterValidationFailure(approval, versionTwo.VerifiedBackupPath!);

        using var connection = fixture.Database.OpenReadOnly();
        using var version = connection.CreateCommand(); version.CommandText = "PRAGMA user_version;";
        Assert.Equal(1L, Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture));
        Assert.False(fixture.Database.SupportsAccountsSchema());
        Assert.Equal(versionOne.After, ReadAggregateSnapshot(connection));
        using var workspace = connection.CreateCommand();
        workspace.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Workspaces';";
        Assert.Equal(1L, Convert.ToInt64(workspace.ExecuteScalar(), CultureInfo.InvariantCulture));
        using var accountColumn = connection.CreateCommand(); accountColumn.CommandText = "PRAGMA table_info(Transactions);";
        using (var columns = accountColumn.ExecuteReader())
        {
            var names = new List<string>();
            while (columns.Read()) names.Add(columns.GetString(1));
            Assert.DoesNotContain("AccountId", names);
        }
        using var integrity = connection.CreateCommand(); integrity.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", integrity.ExecuteScalar());
        using var foreignKeys = connection.CreateCommand(); foreignKeys.CommandText = "PRAGMA foreign_key_check;";
        using var violations = foreignKeys.ExecuteReader(); Assert.False(violations.Read());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigration_RollsBackAllSchemaChangesWhenMigrationFails()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);
        var migrator = new WorkspaceSchemaMigrator(fixture.Database);

        Assert.Throws<InvalidOperationException>(() => migrator.MigrateForTest(
            () => throw new InvalidOperationException("Test rollback")));

        using var db = fixture.Database.OpenReadOnly();
        using var versionCommand = db.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version;";
        Assert.Equal(0L, Convert.ToInt64(versionCommand.ExecuteScalar(), CultureInfo.InvariantCulture));
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Workspaces'),
                (SELECT COUNT(*) FROM pragma_table_info('Transactions') WHERE name='WorkspaceId'),
                (SELECT COUNT(*) FROM Transactions),
                (SELECT Id FROM MonthlyBudgets WHERE Category='Market');
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(0L, reader.GetInt64(0));
        Assert.Equal(0L, reader.GetInt64(1));
        Assert.Equal(2L, reader.GetInt64(2));
        Assert.Equal(11L, reader.GetInt64(3));
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.DirectoryPath, "Backups"), "transactions-*.db"));
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigration_CreatesVerifiedBackupAndChecksDatabaseIntegrity()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);

        var result = new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();

        Assert.NotNull(result.VerifiedBackupPath);
        using var backup = fixture.Database.OpenBackupReadOnly(result.VerifiedBackupPath!);
        using var backupCommand = backup.CreateCommand();
        backupCommand.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", backupCommand.ExecuteScalar());
        using var migrated = fixture.Database.OpenReadOnly();
        using var integrity = migrated.CreateCommand();
        integrity.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", integrity.ExecuteScalar());
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigration_StopsBeforeSchemaChangesWhenBackupCannotBeCreated()
    {
        using var fixture = new TemporaryFinanceDatabase();
        SeedLegacyFinanceRecords(fixture.Database);
        File.WriteAllText(Path.Combine(fixture.DirectoryPath, "Backups"), "backup path blocked");

        Assert.ThrowsAny<IOException>(() => new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest());

        using var db = fixture.Database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Workspaces';";
        Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
        using var version = db.CreateCommand();
        version.CommandText = "PRAGMA user_version;";
        Assert.Equal(0L, Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture));
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigration_SupportsAnEmptyDatabaseFile()
    {
        using var fixture = new TemporaryFinanceDatabase(createSchema: false);
        using (fixture.Database.CreateTestDatabase()) { }

        var result = new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();

        Assert.Equal(new WorkspaceFinanceSnapshot(0, 0m, 0m, 0, 0m, 0, 0m, 0m), result.Before);
        Assert.Equal(result.Before, result.After);
        using var db = fixture.Database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Workspaces WHERE Id=1 AND Name='Kişisel' AND Type='Personal';";
        Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceMigrator_CannotUseApplicationDatabaseDuringTests()
    {
        Assert.Throws<InvalidOperationException>(() => new WorkspaceSchemaMigrator(FinanceDatabase.ForApplication()));
    }

    [Fact]
    public void WorkspaceStore_CreatesListsFindsAndRenamesWorkspaces()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        var store = new WorkspaceStore(fixture.Database);

        var businessId = store.Create("Örnek İşletme", WorkspaceType.Business);
        var business = Assert.IsType<WorkspaceRecord>(store.FindById(businessId));
        Assert.Equal("Örnek İşletme", business.Name);
        Assert.Equal(WorkspaceType.Business, business.Type);
        Assert.Contains(store.LoadCatalog().Workspaces, workspace => workspace.Id == 1 && workspace.Type == WorkspaceType.Personal);
        Assert.Equal(2, store.LoadCatalog().Workspaces.Count);

        store.UpdateName(businessId, "Güncel İşletme");
        Assert.Equal("Güncel İşletme", store.FindById(businessId)?.Name);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void WorkspaceContext_SelectionChangesWorkspaceIdAndRaisesRefreshEvent()
    {
        var context = new WorkspaceContext();
        var changeCount = 0;
        context.Changed += () => changeCount++;
        var personal = new WorkspaceRecord(1, "Kişisel", WorkspaceType.Personal, DateTime.UtcNow);
        var business = new WorkspaceRecord(2, "İşletme", WorkspaceType.Business, DateTime.UtcNow);

        context.Load(new WorkspaceCatalog(true, [personal, business], ""));
        Assert.Equal(1, context.WorkspaceId);
        Assert.Equal("Kişisel", personal.TypeLabel);
        Assert.Equal(1, changeCount);

        context.Select(business);
        Assert.Equal(2, context.WorkspaceId);
        Assert.Equal("İşletme", business.TypeLabel);
        Assert.Equal(2, changeCount);

        context.Select(business);
        Assert.Equal(2, changeCount);
    }

    [Fact]
    public void WorkspaceScopedStores_IsolateTransactionsBudgetsGoalsDashboardAndReports()
    {
        using var fixture = new TemporaryFinanceDatabase();
        new WorkspaceSchemaMigrator(fixture.Database).MigrateForTest();
        var businessId = new WorkspaceStore(fixture.Database).Create("İşletme", WorkspaceType.Business);
        var personalTransactions = new TransactionWriteStore(fixture.Database, 1);
        var businessTransactions = new TransactionWriteStore(fixture.Database, businessId);
        var personalTransactionId = personalTransactions.Add(new FinanceTransaction(0, "Gelir", "Kişisel maaş", 5000m, "Maaş", new DateTime(2026, 10, 3)));
        var businessTransactionId = businessTransactions.Add(new FinanceTransaction(0, "Gider", "İşletme gideri", 1200m, "Market", new DateTime(2026, 10, 4)));

        var personalReader = new ReadOnlyFinanceStore(fixture.Database, 1);
        var businessReader = new ReadOnlyFinanceStore(fixture.Database, businessId);
        var personalDashboard = personalReader.Load();
        var businessDashboard = businessReader.Load();
        Assert.Equal("Kişisel maaş", Assert.Single(personalDashboard.Transactions).Description);
        Assert.Equal("İşletme gideri", Assert.Single(businessDashboard.Transactions).Description);
        Assert.Equal(5000m, personalDashboard.Transactions.Where(transaction => transaction.Type == "Gelir").Sum(transaction => transaction.Amount));
        Assert.Equal(0m, personalDashboard.Transactions.Where(transaction => transaction.Type == "Gider").Sum(transaction => transaction.Amount));
        Assert.Equal(0m, businessDashboard.Transactions.Where(transaction => transaction.Type == "Gelir").Sum(transaction => transaction.Amount));
        Assert.Equal(1200m, businessDashboard.Transactions.Where(transaction => transaction.Type == "Gider").Sum(transaction => transaction.Amount));
        Assert.Single(personalReader.LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)));
        Assert.Single(businessReader.LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)));
        Assert.Throws<InvalidOperationException>(() => personalTransactions.Update(
            new FinanceTransaction(businessTransactionId, "Gider", "Yanlış alan güncellemesi", 1m, "Market", new DateTime(2026, 10, 4))));
        Assert.Throws<InvalidOperationException>(() => personalTransactions.Delete(businessTransactionId));
        Assert.Equal("İşletme gideri", Assert.Single(businessReader.Load().Transactions).Description);
        Assert.Equal("Kişisel maaş", Assert.Single(personalReader.Load().Transactions).Description);

        var personalBudgets = new BudgetWriteStore(fixture.Database, 1);
        var businessBudgets = new BudgetWriteStore(fixture.Database, businessId);
        var personalBudgetId = personalBudgets.Add(new BudgetWriteRecord(0, "Market", 2026, 10, 2000m));
        var businessBudgetId = businessBudgets.Add(new BudgetWriteRecord(0, "Market", 2026, 10, 4000m));
        var personalCategories = personalReader.LoadBudgetCategories();
        var businessCategories = businessReader.LoadBudgetCategories();
        Assert.Contains("Market", personalCategories);
        Assert.Contains("Maaş", personalCategories);
        Assert.DoesNotContain("Maaş", businessCategories);
        Assert.Equal("Market", Assert.Single(businessCategories));
        Assert.Equal(2000m, Assert.Single(personalReader.LoadBudgets(2026, 10)).LimitAmount);
        Assert.Equal(0m, Assert.Single(personalReader.LoadBudgets(2026, 10)).SpentAmount);
        Assert.Equal(1200m, Assert.Single(businessReader.LoadBudgets(2026, 10)).SpentAmount);
        Assert.Throws<InvalidOperationException>(() => personalBudgets.Update(new BudgetWriteRecord(businessBudgetId, "İşletme Market", 2026, 10, 1m)));
        Assert.Throws<InvalidOperationException>(() => personalBudgets.Delete(businessBudgetId));
        Assert.Equal(4000m, Assert.Single(businessReader.LoadBudgets(2026, 10)).LimitAmount);
        Assert.Equal(2000m, Assert.Single(personalReader.LoadBudgets(2026, 10)).LimitAmount);

        var personalGoals = new SavingsGoalWriteStore(fixture.Database, 1);
        var businessGoals = new SavingsGoalWriteStore(fixture.Database, businessId);
        var personalGoalId = personalGoals.Add(new SavingsGoalWriteRecord(0, "Kişisel hedef", 10000m, 1000m));
        var businessGoalId = businessGoals.Add(new SavingsGoalWriteRecord(0, "İşletme rezervi", 50000m, 7000m));
        Assert.Equal("Kişisel hedef", Assert.Single(personalReader.LoadSavingsGoals()).Name);
        Assert.Equal("İşletme rezervi", Assert.Single(businessReader.LoadSavingsGoals()).Name);
        Assert.Equal("Kişisel hedef", Assert.Single(personalReader.Load().Goals).Name);
        Assert.Equal("İşletme rezervi", Assert.Single(businessReader.Load().Goals).Name);
        Assert.Throws<InvalidOperationException>(() => personalGoals.Update(new SavingsGoalWriteRecord(businessGoalId, "Yanlış hedef", 1m, 0m)));
        Assert.Throws<InvalidOperationException>(() => personalGoals.Delete(businessGoalId));
        Assert.Equal("İşletme rezervi", Assert.Single(businessReader.LoadSavingsGoals()).Name);

        var reportService = new FinancialReportService();
        var personalReport = reportService.Create(personalReader.LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)), new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));
        var businessReport = reportService.Create(businessReader.LoadTransactionsBetween(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)), new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));
        Assert.Equal(5000m, personalReport.Income);
        Assert.Equal(0m, personalReport.Expense);
        Assert.Equal(0m, businessReport.Income);
        Assert.Equal(1200m, businessReport.Expense);

        personalTransactions.Delete(personalTransactionId);
        personalBudgets.Delete(personalBudgetId);
        personalGoals.Delete(personalGoalId);
        Assert.Empty(personalReader.Load().Transactions);
        Assert.Single(businessReader.Load().Transactions);
        AssertApplicationDatabaseIsBlocked();
    }

    [Fact]
    public void LegacySchema_KeepsSingleWorkspaceBehaviorAndDisablesWorkspaceManagement()
    {
        using var fixture = new TemporaryFinanceDatabase();
        var store = new WorkspaceStore(fixture.Database);
        var catalog = store.LoadCatalog();

        Assert.False(catalog.IsWorkspaceFeatureEnabled);
        Assert.Single(catalog.Workspaces);
        Assert.Equal(WorkspaceType.Personal, catalog.Workspaces[0].Type);
        Assert.Contains("geçişi gerekir", catalog.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidOperationException>(() => store.Create("Yeni alan", WorkspaceType.Business));

        new TransactionWriteStore(fixture.Database).Add(new FinanceTransaction(0, "Gelir", "Eski şema işlemi", 80m, "Diğer", new DateTime(2026, 10, 10)));
        Assert.Equal("Eski şema işlemi", Assert.Single(new ReadOnlyFinanceStore(fixture.Database, 1).Load().Transactions).Description);
        Assert.Equal(0, GetUserVersion(fixture.Database));
        AssertApplicationDatabaseIsBlocked();
    }

    private static int GetUserVersion(FinanceDatabase database)
    {
        using var connection = database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void MigrateToVersionThree(FinanceDatabase database)
    {
        var migrator = new WorkspaceSchemaMigrator(database);
        while (GetUserVersion(database) < WorkspaceSchemaMigrator.CurrentVersion)
            migrator.MigrateForTest();
    }

    private static void SeedLegacyFinanceRecords(FinanceDatabase database)
    {
        using var connection = database.OpenReadWrite();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Transactions (Id, Type, Description, Amount, Category, TransactionDate)
            VALUES (7, 'Gelir', 'Eski maaş', '5000', 'Maaş', '2026-01-01');
            INSERT INTO Transactions (Id, Type, Description, Amount, Category, TransactionDate)
            VALUES (8, 'Gider', 'Eski market', '2450.50', 'Market', '2026-01-02');
            INSERT INTO MonthlyBudgets (Id, Category, Year, Month, LimitAmount)
            VALUES (11, 'Market', 2026, 1, '3000');
            INSERT INTO SavingsGoals (Id, Name, TargetAmount, SavedAmount, CreatedAt)
            VALUES (15, 'Acil rezerv', '10000', '1250.25', '2026-01-03');
            """;
        command.ExecuteNonQuery();
    }

    private static void AssertApplicationDatabaseIsBlocked()
    {
        // FinanceDatabase.ForApplication throws while this test-only root is set.
        Assert.Throws<InvalidOperationException>(() => FinanceDatabase.ForApplication());
    }

    private sealed class TemporaryFinanceDatabase : IDisposable
    {
        internal string DirectoryPath { get; } = Path.Combine(TestRoot, Guid.NewGuid().ToString("N"));
        internal string DatabasePath => Path.Combine(DirectoryPath, "test.db");
        internal FinanceDatabase Database => FinanceDatabase.ForTest(DatabasePath);

        internal TemporaryFinanceDatabase(bool createSchema = true)
        {
            Directory.CreateDirectory(DirectoryPath);
            if (createSchema)
                CreateSchema();
        }

        private void CreateSchema()
        {
            using var connection = Database.CreateTestDatabase();
            using var command = connection.CreateCommand();
            command.CommandText = """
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
                """;
            command.ExecuteNonQuery();
        }

        public void Dispose()
        {
            try { Directory.Delete(DirectoryPath, recursive: true); }
            catch (DirectoryNotFoundException) { }
        }
    }
}

public sealed class RehearsalFactAttribute : FactAttribute
{
    public RehearsalFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PFT_REHEARSAL_SOURCE_PATH"))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PFT_REHEARSAL_ROOT")))
            Skip = "Gerçek veritabanı provası yalnızca açıkça verilen kaynak ve geçici hedef yollarıyla çalışır.";
    }
}
