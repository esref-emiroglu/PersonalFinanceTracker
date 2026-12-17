using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record SavingsGoalWriteRecord(int Id, string Name, decimal TargetAmount, decimal SavedAmount);

internal sealed class SavingsGoalWriteStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;
    private readonly int _workspaceId;

    public SavingsGoalWriteStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public SavingsGoalWriteStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal SavingsGoalWriteStore(FinanceDatabase database) : this(database, WorkspaceSchemaMigrator.DefaultWorkspaceId) { }

    internal SavingsGoalWriteStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database);
    }

    public int Add(SavingsGoalWriteRecord goal)
    {
        Validate(goal, requireId: false);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var db = _database.OpenReadWrite();
        var scoped = _database.SupportsWorkspaceSchema();
        using var command = db.CreateCommand();
        command.CommandText = scoped
            ? "INSERT INTO SavingsGoals (Name, TargetAmount, SavedAmount, WorkspaceId) VALUES ($name, $target, $saved, $workspaceId); SELECT last_insert_rowid();"
            : "INSERT INTO SavingsGoals (Name, TargetAmount, SavedAmount) VALUES ($name, $target, $saved); SELECT last_insert_rowid();";
        AddParameters(command, goal);
        if (scoped) command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void Update(SavingsGoalWriteRecord goal)
    {
        Validate(goal, requireId: true);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var db = _database.OpenReadWrite();
        var scoped = _database.SupportsWorkspaceSchema();
        using var command = db.CreateCommand();
        command.CommandText = scoped
            ? "UPDATE SavingsGoals SET Name = $name, TargetAmount = $target, SavedAmount = $saved WHERE Id = $id AND WorkspaceId = $workspaceId;"
            : "UPDATE SavingsGoals SET Name = $name, TargetAmount = $target, SavedAmount = $saved WHERE Id = $id;";
        AddParameters(command, goal);
        command.Parameters.AddWithValue("$id", goal.Id);
        if (scoped) command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Düzenlenecek birikim hedefi veritabanında bulunamadı.");
    }

    public void Delete(int id)
    {
        if (id <= 0)
            throw new ArgumentOutOfRangeException(nameof(id), "Hedef kimliği geçersiz.");

        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var db = _database.OpenReadWrite();
        using var command = db.CreateCommand();
        var scoped = _database.SupportsWorkspaceSchema();
        command.CommandText = scoped
            ? "DELETE FROM SavingsGoals WHERE Id = $id AND WorkspaceId = $workspaceId;"
            : "DELETE FROM SavingsGoals WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        if (scoped) command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Silinecek birikim hedefi veritabanında bulunamadı.");
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var db = _database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. Hedef kaydedilmedi.");
    }

    private static void Validate(SavingsGoalWriteRecord goal, bool requireId)
    {
        ArgumentNullException.ThrowIfNull(goal);
        if (requireId && goal.Id <= 0)
            throw new ArgumentOutOfRangeException(nameof(goal), "Hedef kimliği geçersiz.");
        if (string.IsNullOrWhiteSpace(goal.Name))
            throw new ArgumentException("Hedef adı boş olamaz.", nameof(goal));
        if (goal.TargetAmount <= 0)
            throw new ArgumentOutOfRangeException(nameof(goal), "Hedef tutarı sıfırdan büyük olmalıdır.");
        if (goal.SavedAmount < 0)
            throw new ArgumentOutOfRangeException(nameof(goal), "Mevcut birikim negatif olamaz.");
    }

    private static void AddParameters(SqliteCommand command, SavingsGoalWriteRecord goal)
    {
        command.Parameters.AddWithValue("$name", goal.Name.Trim());
        command.Parameters.AddWithValue("$target", goal.TargetAmount.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$saved", goal.SavedAmount.ToString(CultureInfo.InvariantCulture));
    }
}
