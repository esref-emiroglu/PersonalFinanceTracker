using System.IO;
using Microsoft.Data.Sqlite;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class UiPreviewDatabaseBuilderTests
{
    [Fact]
    public void Create_BuildsSchemaFourPreviewWithRepresentativeData()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-UiPreviewTest-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForReadOnlySource(path);
            using var connection = database.OpenReadOnly();
            Assert.Equal(4, ScalarInt(connection, "PRAGMA user_version;"));
            Assert.Equal(3, ScalarInt(connection, "SELECT COUNT(*) FROM FinancialAccounts;"));
            Assert.Equal(8, ScalarInt(connection, "SELECT COUNT(*) FROM Transactions;"));
            Assert.Equal(2, ScalarInt(connection, "SELECT COUNT(*) FROM MonthlyBudgets;"));
            Assert.Equal(1, ScalarInt(connection, "SELECT COUNT(*) FROM SavingsGoals;"));
            Assert.Equal(2, ScalarInt(connection, "SELECT COUNT(*) FROM AccountMovements;"));
            Assert.Equal(2, ScalarInt(connection, "SELECT COUNT(*) FROM RecurringPlans;"));
            Assert.Equal("ok", ScalarText(connection, "PRAGMA integrity_check;"));
            Assert.Equal(0, ScalarInt(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Create_WithIncludeInvestments_SeedsMultiCurrencyPortfolioWithoutBumpingSchemaVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-UiPreviewInvTest-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForReadOnlySource(path);
            using var connection = database.OpenReadOnly();
            Assert.Equal(4, ScalarInt(connection, "PRAGMA user_version;"));
            Assert.Equal(4, ScalarInt(connection, "SELECT COUNT(*) FROM Investments;"));
            Assert.Equal(3, ScalarInt(connection, "SELECT COUNT(*) FROM Investments WHERE CurrencyCode = 'TRY';"));
            Assert.Equal(1, ScalarInt(connection, "SELECT COUNT(*) FROM Investments WHERE CurrencyCode = 'USD';"));
            Assert.Equal("ok", ScalarText(connection, "PRAGMA integrity_check;"));
            Assert.Equal(0, ScalarInt(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Create_RejectsProductionDatabasePath()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-UiPreviewTest-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(() =>
            UiPreviewDatabaseBuilder.Create(FinanceDatabase.DefaultPath, root));
        Assert.False(Directory.Exists(root));
    }

    private static int ScalarInt(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string? ScalarText(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
