using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record FinanceTransaction(int Id, string Type, string Description, decimal Amount, string Category, DateTime Date, int? AccountId = null);
internal sealed record Goal(int Id, string Name, decimal Target, decimal Saved);
internal sealed record DashboardData(List<FinanceTransaction> Transactions, List<Goal> Goals);
internal sealed record MonthlyBudget(int Id, string Category, decimal LimitAmount, decimal SpentAmount);

internal sealed class ReadOnlyFinanceStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    public ReadOnlyFinanceStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public ReadOnlyFinanceStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }
    internal ReadOnlyFinanceStore(FinanceDatabase database) : this(database, WorkspaceSchemaMigrator.DefaultWorkspaceId) { }

    internal ReadOnlyFinanceStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    public DashboardData Load()
    {
        using var db = _database.OpenReadOnly();
        var scoped = _database.SupportsWorkspaceSchema();
        var accounts = scoped && _database.SupportsAccountsSchema();
        var transactions = new List<FinanceTransaction>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = scoped
                ? $"SELECT Id, Type, Description, Amount, Category, TransactionDate{(accounts ? ", AccountId" : "")} FROM Transactions WHERE WorkspaceId = $workspaceId ORDER BY TransactionDate DESC, Id DESC;"
                : "SELECT Id, Type, Description, Amount, Category, TransactionDate FROM Transactions ORDER BY TransactionDate DESC, Id DESC;";
            AddWorkspaceParameter(command, scoped);
            using var reader = command.ExecuteReader();
            while (reader.Read()) transactions.Add(ReadTransaction(reader, accounts));
        }
        var goals = LoadGoals(db, _workspaceId, scoped);
        return new DashboardData(transactions, goals);
    }

    public List<FinanceTransaction> LoadTransactionsBetween(DateTime startInclusive, DateTime endInclusive)
    {
        if (endInclusive.Date < startInclusive.Date)
            throw new ArgumentException("Bitiş tarihi başlangıç tarihinden önce olamaz.", nameof(endInclusive));

        var scoped = _database.SupportsWorkspaceSchema();
        var accounts = scoped && _database.SupportsAccountsSchema();
        using var db = _database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = scoped
            ? $"SELECT Id, Type, Description, Amount, Category, TransactionDate{(accounts ? ", AccountId" : "")} FROM Transactions WHERE WorkspaceId = $workspaceId AND TransactionDate >= $start AND TransactionDate < $endExclusive ORDER BY TransactionDate, Id;"
            : """
              SELECT Id, Type, Description, Amount, Category, TransactionDate
              FROM Transactions
              WHERE TransactionDate >= $start AND TransactionDate < $endExclusive
              ORDER BY TransactionDate, Id;
              """;
        AddWorkspaceParameter(command, scoped);
        command.Parameters.AddWithValue("$start", startInclusive.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$endExclusive", endInclusive.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        var transactions = new List<FinanceTransaction>();
        while (reader.Read()) transactions.Add(ReadTransaction(reader, accounts));
        return transactions;
    }

    public List<Goal> LoadSavingsGoals()
    {
        using var db = _database.OpenReadOnly();
        return LoadGoals(db, _workspaceId, _database.SupportsWorkspaceSchema());
    }

    public List<MonthlyBudget> LoadBudgets(int year, int month)
        => LoadBudgets(year, month, preloadedSplits: null);

    public List<MonthlyBudget> LoadBudgets(
        int year,
        int month,
        IReadOnlyDictionary<int, IReadOnlyList<TransactionSplitItem>>? preloadedSplits)
    {
        using var db = _database.OpenReadOnly();
        var scoped = _database.SupportsWorkspaceSchema();
        var budgets = new List<(int Id, string Category, decimal Limit)>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = scoped
                ? "SELECT Id, Category, LimitAmount FROM MonthlyBudgets WHERE Year = $year AND Month = $month AND WorkspaceId = $workspaceId ORDER BY Category COLLATE NOCASE;"
                : "SELECT Id, Category, LimitAmount FROM MonthlyBudgets WHERE Year = $year AND Month = $month ORDER BY Category COLLATE NOCASE;";
            command.Parameters.AddWithValue("$year", year);
            command.Parameters.AddWithValue("$month", month);
            AddWorkspaceParameter(command, scoped);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                budgets.Add((reader.GetInt32(0), reader.GetString(1), decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
        }

        var result = new List<MonthlyBudget>(budgets.Count);
        if (budgets.Count == 0) return result;
        var categoryNames = budgets.Select(x => x.Category.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var spent = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var start = new DateTime(year, month, 1);
        var periodExpenses = new List<FinanceTransaction>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = scoped
                ? "SELECT Id, Description, Category, Amount, TransactionDate FROM Transactions WHERE Type = 'Gider' AND WorkspaceId = $workspaceId AND TransactionDate >= $start AND TransactionDate < $end;"
                : "SELECT Id, Description, Category, Amount, TransactionDate FROM Transactions WHERE Type = 'Gider' AND TransactionDate >= $start AND TransactionDate < $end;";
            AddWorkspaceParameter(command, scoped);
            command.Parameters.AddWithValue("$start", start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$end", start.AddMonths(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var amount = decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture);
                var date = DateTime.ParseExact(reader.GetString(4), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                periodExpenses.Add(new FinanceTransaction(
                    reader.GetInt32(0),
                    "Gider",
                    reader.GetString(1),
                    amount,
                    reader.GetString(2).Trim(),
                    date));
            }
        }

        var splitsByTx = preloadedSplits ?? new TransactionSplitStore(_database, _workspaceId).LoadAllByTransaction();
        foreach (var slice in TransactionSplitStore.ExpandForCategoryAnalytics(periodExpenses, splitsByTx))
        {
            if (!categoryNames.Contains(slice.Category)) continue;
            spent[slice.Category] = spent.GetValueOrDefault(slice.Category) + slice.Amount;
        }

        foreach (var budget in budgets)
            result.Add(new MonthlyBudget(budget.Id, budget.Category, budget.Limit, spent.GetValueOrDefault(budget.Category.Trim())));
        return result;
    }

    public List<string> LoadBudgetCategories()
    {
        using var db = _database.OpenReadOnly();
        var scoped = _database.SupportsWorkspaceSchema();
        using var command = db.CreateCommand();
        command.CommandText = scoped
            ? "SELECT Category FROM Transactions WHERE WorkspaceId = $workspaceId UNION SELECT Category FROM MonthlyBudgets WHERE WorkspaceId = $workspaceId ORDER BY Category COLLATE NOCASE;"
            : "SELECT Category FROM Transactions UNION SELECT Category FROM MonthlyBudgets ORDER BY Category COLLATE NOCASE;";
        AddWorkspaceParameter(command, scoped);
        using var reader = command.ExecuteReader();
        var categories = new List<string>();
        while (reader.Read())
        {
            var category = reader.GetString(0).Trim();
            if (category.Length > 0 && !categories.Contains(category, StringComparer.OrdinalIgnoreCase))
                categories.Add(category);
        }
        return categories;
    }

    private void AddWorkspaceParameter(SqliteCommand command, bool scoped)
    {
        if (scoped) command.Parameters.AddWithValue("$workspaceId", _workspaceId);
    }

    private static List<Goal> LoadGoals(SqliteConnection db, int workspaceId, bool scoped)
    {
        using var command = db.CreateCommand();
        command.CommandText = scoped
            ? "SELECT Id, Name, TargetAmount, SavedAmount FROM SavingsGoals WHERE WorkspaceId = $workspaceId ORDER BY Id DESC;"
            : "SELECT Id, Name, TargetAmount, SavedAmount FROM SavingsGoals ORDER BY Id DESC;";
        if (scoped) command.Parameters.AddWithValue("$workspaceId", workspaceId);
        using var reader = command.ExecuteReader();
        var goals = new List<Goal>();
        while (reader.Read())
            goals.Add(new Goal(reader.GetInt32(0), reader.GetString(1),
                decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture)));
        return goals;
    }

    private static FinanceTransaction ReadTransaction(SqliteDataReader reader, bool hasAccountId = false) =>
        new(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
            decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture), reader.GetString(4),
            DateTime.ParseExact(reader.GetString(5), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            hasAccountId && !reader.IsDBNull(6) ? reader.GetInt32(6) : null);
}
