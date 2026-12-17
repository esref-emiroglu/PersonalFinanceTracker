using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record BudgetWriteRecord(int Id, string Category, int Year, int Month, decimal LimitAmount);

internal sealed class BudgetWriteStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;
    private readonly int _workspaceId;

    public BudgetWriteStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public BudgetWriteStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal BudgetWriteStore(FinanceDatabase database) : this(database, WorkspaceSchemaMigrator.DefaultWorkspaceId) { }

    internal BudgetWriteStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database);
    }

    public int Add(BudgetWriteRecord budget)
    {
        Validate(budget, requireId: false);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var db = _database.OpenReadWrite();
        var scoped = _database.SupportsWorkspaceSchema();
        EnsureNoDuplicate(db, budget, excludedId: null, _workspaceId, scoped);

        using var cmd = db.CreateCommand();
        cmd.CommandText = scoped
            ? "INSERT INTO MonthlyBudgets (Category, Year, Month, LimitAmount, WorkspaceId) VALUES ($category, $year, $month, $limit, $workspaceId); SELECT last_insert_rowid();"
            : "INSERT INTO MonthlyBudgets (Category, Year, Month, LimitAmount) VALUES ($category, $year, $month, $limit); SELECT last_insert_rowid();";
        AddParameters(cmd, budget);
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        try
        {
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException("Bu kategori için seçilen ayda zaten bir bütçe bulunuyor.", ex);
        }
    }

    public void Update(BudgetWriteRecord budget)
    {
        Validate(budget, requireId: true);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var db = _database.OpenReadWrite();
        var scoped = _database.SupportsWorkspaceSchema();
        EnsureNoDuplicate(db, budget, budget.Id, _workspaceId, scoped);

        using var cmd = db.CreateCommand();
        cmd.CommandText = scoped
            ? "UPDATE MonthlyBudgets SET Category = $category, Year = $year, Month = $month, LimitAmount = $limit WHERE Id = $id AND WorkspaceId = $workspaceId;"
            : "UPDATE MonthlyBudgets SET Category = $category, Year = $year, Month = $month, LimitAmount = $limit WHERE Id = $id;";
        AddParameters(cmd, budget);
        cmd.Parameters.AddWithValue("$id", budget.Id);
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        try
        {
            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Düzenlenecek bütçe veritabanında bulunamadı.");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException("Bu kategori için seçilen ayda zaten bir bütçe bulunuyor.", ex);
        }
    }

    public void Delete(int id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id), "Bütçe kimliği geçersiz.");
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var db = _database.OpenReadWrite();
        using var cmd = db.CreateCommand();
        var scoped = _database.SupportsWorkspaceSchema();
        cmd.CommandText = scoped
            ? "DELETE FROM MonthlyBudgets WHERE Id = $id AND WorkspaceId = $workspaceId;"
            : "DELETE FROM MonthlyBudgets WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Silinecek bütçe veritabanında bulunamadı.");
    }

    private static void EnsureNoDuplicate(SqliteConnection db, BudgetWriteRecord budget, int? excludedId, int workspaceId, bool scoped)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = scoped
            ? "SELECT 1 FROM MonthlyBudgets WHERE Year = $year AND Month = $month AND WorkspaceId = $workspaceId AND trim(Category) = $category COLLATE NOCASE AND ($excludedId IS NULL OR Id <> $excludedId) LIMIT 1;"
            : "SELECT 1 FROM MonthlyBudgets WHERE Year = $year AND Month = $month AND trim(Category) = $category COLLATE NOCASE AND ($excludedId IS NULL OR Id <> $excludedId) LIMIT 1;";
        cmd.Parameters.AddWithValue("$year", budget.Year);
        cmd.Parameters.AddWithValue("$month", budget.Month);
        cmd.Parameters.AddWithValue("$category", budget.Category.Trim());
        cmd.Parameters.AddWithValue("$excludedId", excludedId.HasValue ? excludedId.Value : DBNull.Value);
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
        if (cmd.ExecuteScalar() is not null)
            throw new InvalidOperationException("Bu kategori için seçilen ayda zaten bir bütçe bulunuyor.");
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var db = _database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. Bütçe kaydedilmedi.");
    }

    private static void Validate(BudgetWriteRecord budget, bool requireId)
    {
        ArgumentNullException.ThrowIfNull(budget);
        if (requireId && budget.Id <= 0) throw new ArgumentOutOfRangeException(nameof(budget), "Bütçe kimliği geçersiz.");
        if (string.IsNullOrWhiteSpace(budget.Category)) throw new ArgumentException("Bütçe kategorisi boş olamaz.", nameof(budget));
        if (budget.LimitAmount <= 0) throw new ArgumentOutOfRangeException(nameof(budget), "Bütçe limiti sıfırdan büyük olmalıdır.");
        if (budget.Year < 1 || budget.Year > 9999 || budget.Month is < 1 or > 12)
            throw new ArgumentException("Bütçe dönemi geçersiz.", nameof(budget));
    }

    private static void AddParameters(SqliteCommand cmd, BudgetWriteRecord budget)
    {
        cmd.Parameters.AddWithValue("$category", budget.Category.Trim());
        cmd.Parameters.AddWithValue("$year", budget.Year);
        cmd.Parameters.AddWithValue("$month", budget.Month);
        cmd.Parameters.AddWithValue("$limit", budget.LimitAmount.ToString(CultureInfo.InvariantCulture));
    }
}
