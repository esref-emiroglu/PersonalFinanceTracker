using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record PortfolioSnapshot(
    int WorkspaceId,
    DateTime SnapshotDate,
    string BaseCurrency,
    decimal TotalMarketValue,
    decimal TotalCost,
    decimal UnrealizedProfitLoss,
    decimal RealizedProfitLoss,
    decimal TotalDividends,
    DateTime UpdatedAtUtc);

/// <summary>
/// Persists daily portfolio valuation and cost snapshots in SQLite without altering PRAGMA user_version.
/// </summary>
internal sealed class PortfolioSnapshotStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;
    private readonly int _workspaceId;

    public PortfolioSnapshotStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public PortfolioSnapshotStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal PortfolioSnapshotStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<PortfolioSnapshot> LoadHistory(int limit = 60)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "PortfolioSnapshots"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT WorkspaceId, SnapshotDate, BaseCurrency, TotalMarketValue, TotalCost,
                   UnrealizedProfitLoss, RealizedProfitLoss, TotalDividends, UpdatedAt
            FROM PortfolioSnapshots
            WHERE WorkspaceId = $workspaceId
            ORDER BY SnapshotDate DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);
        command.Parameters.AddWithValue("$limit", limit);

        var items = new List<PortfolioSnapshot>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new PortfolioSnapshot(
                reader.GetInt32(0),
                DateTime.ParseExact(reader.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(2),
                ParseDecimal(reader.GetString(3), "Portföy değeri"),
                ParseDecimal(reader.GetString(4), "Portföy maliyeti"),
                ParseDecimal(reader.GetString(5), "Gerçekleşmemiş kâr/zarar"),
                ParseDecimal(reader.GetString(6), "Gerçekleşen kâr/zarar"),
                ParseDecimal(reader.GetString(7), "Toplam temettü"),
                DateTime.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        items.Reverse();
        return items;
    }

    internal void UpsertSnapshot(PortfolioSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        var baseCurrency = string.IsNullOrWhiteSpace(snapshot.BaseCurrency)
            ? "TRY"
            : snapshot.BaseCurrency.Trim().ToUpperInvariant();
        if (baseCurrency.Length != 3 || !baseCurrency.All(char.IsAsciiLetter))
            throw new ArgumentException("Baz para birimi 3 harfli ASCII kod olmalıdır.", nameof(snapshot));

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO PortfolioSnapshots (
                    WorkspaceId, SnapshotDate, BaseCurrency, TotalMarketValue, TotalCost,
                    UnrealizedProfitLoss, RealizedProfitLoss, TotalDividends, UpdatedAt
                )
                VALUES (
                    $workspaceId, $snapshotDate, $baseCurrency, $marketValue, $totalCost,
                    $unrealizedPl, $realizedPl, $dividends, $updatedAt
                )
                ON CONFLICT(WorkspaceId, SnapshotDate) DO UPDATE SET
                    BaseCurrency = excluded.BaseCurrency,
                    TotalMarketValue = excluded.TotalMarketValue,
                    TotalCost = excluded.TotalCost,
                    UnrealizedProfitLoss = excluded.UnrealizedProfitLoss,
                    RealizedProfitLoss = excluded.RealizedProfitLoss,
                    TotalDividends = excluded.TotalDividends,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            command.Parameters.AddWithValue("$workspaceId", _workspaceId);
            command.Parameters.AddWithValue("$snapshotDate", snapshot.SnapshotDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$baseCurrency", baseCurrency);
            command.Parameters.AddWithValue("$marketValue", snapshot.TotalMarketValue.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$totalCost", snapshot.TotalCost.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$unrealizedPl", snapshot.UnrealizedProfitLoss.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$realizedPl", snapshot.RealizedProfitLoss.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$dividends", snapshot.TotalDividends.ToString(CultureInfo.InvariantCulture));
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
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı. Portföy anlık görüntüsü kaydedilmedi.");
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
            CREATE TABLE IF NOT EXISTS PortfolioSnapshots (
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                SnapshotDate TEXT NOT NULL,
                BaseCurrency TEXT NOT NULL CHECK (length(BaseCurrency) = 3),
                TotalMarketValue TEXT NOT NULL,
                TotalCost TEXT NOT NULL,
                UnrealizedProfitLoss TEXT NOT NULL,
                RealizedProfitLoss TEXT NOT NULL,
                TotalDividends TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (WorkspaceId, SnapshotDate)
            );
            CREATE INDEX IF NOT EXISTS IX_PortfolioSnapshots_Workspace_Date
                ON PortfolioSnapshots (WorkspaceId, SnapshotDate DESC);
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
