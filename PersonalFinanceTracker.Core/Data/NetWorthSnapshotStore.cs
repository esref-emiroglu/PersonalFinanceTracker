using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record NetWorthSnapshot(
    int WorkspaceId,
    DateTime SnapshotDate,
    decimal CashAndBankTry,
    decimal InvestmentsTry,
    decimal CreditCardDebtTry,
    decimal ConsolidatedTryNetWorth,
    DateTime UpdatedAtUtc);

/// <summary>
/// Stores historical consolidated TRY net worth snapshots in SQLite without altering PRAGMA user_version.
/// </summary>
internal sealed class NetWorthSnapshotStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;
    private readonly int _workspaceId;

    public NetWorthSnapshotStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public NetWorthSnapshotStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal NetWorthSnapshotStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<NetWorthSnapshot> LoadHistory(int limit = 24)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "NetWorthSnapshots"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT WorkspaceId, SnapshotDate, CashAndBankTry, InvestmentsTry, CreditCardDebtTry, ConsolidatedTryNetWorth, UpdatedAt
            FROM NetWorthSnapshots
            WHERE WorkspaceId = $workspaceId
            ORDER BY SnapshotDate DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        command.Parameters.AddWithValue("$limit", limit);

        var items = new List<NetWorthSnapshot>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new NetWorthSnapshot(
                reader.GetInt32(0),
                DateTime.ParseExact(reader.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                ParseDecimal(reader.GetString(2), "Nakit/Banka"),
                ParseDecimal(reader.GetString(3), "Yatırımlar"),
                ParseDecimal(reader.GetString(4), "Kart Borcu"),
                ParseDecimal(reader.GetString(5), "Net Varlık"),
                DateTime.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        items.Reverse();
        return items;
    }

    internal void UpsertSnapshot(NetWorthSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO NetWorthSnapshots (
                    WorkspaceId, SnapshotDate, CashAndBankTry, InvestmentsTry, CreditCardDebtTry, ConsolidatedTryNetWorth, UpdatedAt
                )
                VALUES (
                    $workspaceId, $snapshotDate, $cash, $investments, $debt, $netWorth, $updatedAt
                )
                ON CONFLICT(WorkspaceId, SnapshotDate) DO UPDATE SET
                    CashAndBankTry = excluded.CashAndBankTry,
                    InvestmentsTry = excluded.InvestmentsTry,
                    CreditCardDebtTry = excluded.CreditCardDebtTry,
                    ConsolidatedTryNetWorth = excluded.ConsolidatedTryNetWorth,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            command.Parameters.AddWithValue("$snapshotDate", snapshot.SnapshotDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$cash", snapshot.CashAndBankTry.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$investments", snapshot.InvestmentsTry.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$debt", snapshot.CreditCardDebtTry.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$netWorth", snapshot.ConsolidatedTryNetWorth.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$updatedAt", now);
            command.ExecuteNonQuery();

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. Net varlık anlık görüntüsü kaydedilmedi.");
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }

    private static void EnsureTableExists(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS NetWorthSnapshots (
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                SnapshotDate TEXT NOT NULL,
                CashAndBankTry TEXT NOT NULL,
                InvestmentsTry TEXT NOT NULL,
                CreditCardDebtTry TEXT NOT NULL,
                ConsolidatedTryNetWorth TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (WorkspaceId, SnapshotDate)
            );
            CREATE INDEX IF NOT EXISTS IX_NetWorthSnapshots_Workspace_Date
                ON NetWorthSnapshots (WorkspaceId, SnapshotDate DESC);
            """;
        command.ExecuteNonQuery();
    }

    private static decimal ParseDecimal(string value, string field)
    {
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            throw new InvalidDataException($"{field} anlık görüntü değeri geçerli değil: {value}");
        return parsed;
    }
}
