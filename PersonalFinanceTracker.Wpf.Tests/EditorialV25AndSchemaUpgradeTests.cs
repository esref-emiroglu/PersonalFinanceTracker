using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class EditorialV25AndSchemaUpgradeTests
{
    [Fact]
    public void EnsureUpToDate_UpgradesSchemaOneDatabaseToVersionFour_PreservingAllRowsAndVerifiedBackup()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.SchemaAutoV4", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions.db");
        Directory.CreateDirectory(root);

        try
        {
            // Build an authentic v1 workspace database (without Accounts, AccountMovements, RecurringPlans)
            var db = FinanceDatabase.ForTest(dbPath, root);
            using (var setup = db.CreateTestDatabase())
            {
                using var cmd = setup.CreateCommand();
                cmd.CommandText = """
                    PRAGMA user_version = 1;
                    CREATE TABLE Workspaces (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Name TEXT NOT NULL,
                        Type TEXT NOT NULL CHECK (Type IN ('Personal', 'Business')),
                        CreatedAt TEXT NOT NULL
                    );
                    INSERT INTO Workspaces (Id, Name, Type, CreatedAt) VALUES (1, 'Kişisel', 'Personal', '2026-01-01T00:00:00Z');
                    CREATE TABLE Transactions (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Type TEXT NOT NULL CHECK (Type IN ('Gelir', 'Gider')),
                        Description TEXT NOT NULL,
                        Amount TEXT NOT NULL,
                        Category TEXT NOT NULL,
                        TransactionDate TEXT NOT NULL,
                        WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0)
                    );
                    CREATE TABLE MonthlyBudgets (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Category TEXT NOT NULL,
                        Year INTEGER NOT NULL,
                        Month INTEGER NOT NULL CHECK (Month BETWEEN 1 AND 12),
                        LimitAmount TEXT NOT NULL,
                        WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0),
                        UNIQUE (WorkspaceId, Category, Year, Month)
                    );
                    CREATE TABLE SavingsGoals (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Name TEXT NOT NULL,
                        TargetAmount TEXT NOT NULL,
                        SavedAmount TEXT NOT NULL,
                        CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                        WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0)
                    );
                    INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId)
                    VALUES ('Gelir', 'Maaş', '45000.00', 'Maaş', '2026-12-01', 1),
                           ('Gider', 'Kira', '18000.00', 'Kira', '2026-12-05', 1);
                    INSERT INTO MonthlyBudgets (Category, Year, Month, LimitAmount, WorkspaceId)
                    VALUES ('Market', 2026, 12, '8500.00', 1);
                    INSERT INTO SavingsGoals (Name, TargetAmount, SavedAmount, WorkspaceId)
                    VALUES ('Acil Fon', '100000.00', '25000.00', 1);
                    """;
                cmd.ExecuteNonQuery();
            }

            Assert.True(db.SupportsWorkspaceSchema());
            Assert.False(db.SupportsAccountsSchema());
            Assert.False(db.SupportsRecurringSchema());

            var result = DatabaseSchemaUpgradeService.EnsureUpToDate(db);
            Assert.True(result.WasUpgraded);
            Assert.Equal(1, result.VersionBefore);
            Assert.Equal(WorkspaceSchemaMigrator.CurrentVersion, result.VersionAfter);
            Assert.NotNull(result.PreUpgradeBackupPath);
            Assert.True(File.Exists(result.PreUpgradeBackupPath));

            Assert.True(db.SupportsAccountsSchema());
            Assert.True(db.SupportsAccountMovementsSchema());
            Assert.True(db.SupportsRecurringSchema());

            var reader = new ReadOnlyFinanceStore(db, 1);
            var loaded = reader.Load();
            Assert.Equal(2, loaded.Transactions.Count);
            Assert.Equal(45000m, loaded.Transactions.Where(t => t.Type == "Gelir").Sum(t => t.Amount));
            Assert.Equal(18000m, loaded.Transactions.Where(t => t.Type == "Gider").Sum(t => t.Amount));
            Assert.Single(reader.LoadBudgets(2026, 12));
            Assert.Single(reader.LoadSavingsGoals());

            // Second invocation on already-v4 DB must be a zero-write no-op
            var backupsBefore = Directory.GetFiles(Path.Combine(root, "Backups"), "transactions-*.db").Length;
            var second = DatabaseSchemaUpgradeService.EnsureUpToDate(db);
            var backupsAfter = Directory.GetFiles(Path.Combine(root, "Backups"), "transactions-*.db").Length;
            Assert.False(second.WasUpgraded);
            Assert.Equal(4, second.VersionBefore);
            Assert.Equal(4, second.VersionAfter);
            Assert.Null(second.PreUpgradeBackupPath);
            Assert.Equal(backupsBefore, backupsAfter);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void SignedPrivacyAmountMultiConverter_FormatsSignedAmountsAndMasksInPrivacyMode()
    {
        var converter = new SignedPrivacyAmountMultiConverter();
        var tr = CultureInfo.GetCultureInfo("tr-TR");

        var income = converter.Convert([5000m, false, "Gelir"], typeof(string), null!, tr)?.ToString();
        var expense = converter.Convert([5000m, false, "Gider"], typeof(string), null!, tr)?.ToString();
        var masked = converter.Convert([5000m, true, "Gider"], typeof(string), null!, tr)?.ToString();

        Assert.Equal("+₺5.000,00", income);
        Assert.Equal("-₺5.000,00", expense);
        Assert.Equal("₺ ••••", masked);
    }

    [Fact]
    public void BulkAddTagMap_And_LoadDebtExposureSummary_MatchExactBatchAndSinglePassSemantics()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.AuditBatch", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);

        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            var writer = new TransactionWriteStore(db, 1);
            var ids = writer.AddBatchWithIds(
            [
                new FinanceTransaction(0, "Gider", "Batch A", 120m, "Market", DateTime.Today),
                new FinanceTransaction(0, "Gider", "Batch B", 250m, "Faturalar", DateTime.Today),
                new FinanceTransaction(0, "Gelir", "Batch C", 900m, "Ek Gelir", DateTime.Today)
            ]);

            var tagStore = new TransactionTagStore(db, 1);
            var backupsBefore = Directory.GetFiles(Path.Combine(root, "Backups"), "transactions-*.db").Length;
            var taggedCount = tagStore.BulkAddTagMap(new Dictionary<int, IReadOnlyList<string>>
            {
                [ids[0]] = ["market", "#MARKET", "günlük"],
                [ids[1]] = ["fatura"],
                [ids[2]] = ["ek-gelir", "prim"]
            });
            var backupsAfter = Directory.GetFiles(Path.Combine(root, "Backups"), "transactions-*.db").Length;

            Assert.Equal(3, taggedCount);
            Assert.Equal(backupsBefore + 1, backupsAfter); // Single verified backup for whole batch map!
            var loadedTags = tagStore.LoadAllTagsByTransaction();
            Assert.Equal(2, loadedTags[ids[0]].Count);
            Assert.Contains("#market", loadedTags[ids[0]], StringComparer.OrdinalIgnoreCase);
            Assert.Contains("#fatura", loadedTags[ids[1]], StringComparer.OrdinalIgnoreCase);
            Assert.Contains("#prim", loadedTags[ids[2]], StringComparer.OrdinalIgnoreCase);

            var loanStore = new LoanAndDebtStore(db, 1);
            loanStore.CreateLoan(new LoanInput("İhtiyaç Kredisi", "Banka A", LoanTypes.Need, "TRY", 120_000m, 3.2m, InterestRatePeriod.Monthly, 12, DateTime.Today.AddMonths(-2), DateTime.Today.AddMonths(-1), 1));
            loanStore.CreateDebt(new PersonalDebtInput(PersonalDebtDirection.Receivable, "Ali", "Alacak", "TRY", 5_000m, DateTime.Today));
            loanStore.CreateDebt(new PersonalDebtInput(PersonalDebtDirection.Payable, "Veli", "Borç", "EUR", 250m, DateTime.Today));

            var summary = loanStore.LoadDebtExposureSummary();
            Assert.Equal(loanStore.LoadActiveLoanRemainingByCurrency(), summary.ActiveLoanRemaining);
            Assert.Equal(loanStore.LoadOpenReceivablesByCurrency(), summary.OpenReceivables);
            Assert.Equal(loanStore.LoadOpenPayablesByCurrency(), summary.OpenPayables);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
