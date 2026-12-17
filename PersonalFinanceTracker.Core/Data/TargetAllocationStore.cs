using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal enum PortfolioStrategyClass
{
    Stock,
    Fund,
    GoldCommodity,
    Currency,
    Crypto,
    Cash
}

internal static class PortfolioStrategyClasses
{
    internal static IReadOnlyList<PortfolioStrategyClass> All { get; } =
    [
        PortfolioStrategyClass.Stock,
        PortfolioStrategyClass.Fund,
        PortfolioStrategyClass.GoldCommodity,
        PortfolioStrategyClass.Currency,
        PortfolioStrategyClass.Crypto,
        PortfolioStrategyClass.Cash
    ];

    internal static IReadOnlyList<TargetAllocationEntry> DefaultTargets { get; } =
    [
        new(PortfolioStrategyClass.Stock, 35m),
        new(PortfolioStrategyClass.Fund, 20m),
        new(PortfolioStrategyClass.GoldCommodity, 20m),
        new(PortfolioStrategyClass.Cash, 15m),
        new(PortfolioStrategyClass.Currency, 5m),
        new(PortfolioStrategyClass.Crypto, 5m)
    ];

    internal static string ToLabel(PortfolioStrategyClass assetClass) => assetClass switch
    {
        PortfolioStrategyClass.Stock => "Hisse Senedi",
        PortfolioStrategyClass.Fund => "Yatırım Fonu",
        PortfolioStrategyClass.GoldCommodity => "Altın / Emtia",
        PortfolioStrategyClass.Currency => "Döviz",
        PortfolioStrategyClass.Crypto => "Kripto",
        PortfolioStrategyClass.Cash => "Nakit / Sabit Getiri",
        _ => "Diğer"
    };

    internal static PortfolioStrategyClass MapInvestmentAsset(InvestmentAssetType type) => type switch
    {
        InvestmentAssetType.Stock => PortfolioStrategyClass.Stock,
        InvestmentAssetType.Fund => PortfolioStrategyClass.Fund,
        InvestmentAssetType.GoldCommodity => PortfolioStrategyClass.GoldCommodity,
        InvestmentAssetType.Currency => PortfolioStrategyClass.Currency,
        InvestmentAssetType.Crypto => PortfolioStrategyClass.Crypto,
        InvestmentAssetType.FixedIncome => PortfolioStrategyClass.Cash,
        _ => PortfolioStrategyClass.Cash
    };
}

internal sealed record TargetAllocationEntry(
    PortfolioStrategyClass AssetClass,
    decimal TargetPercent);

/// <summary>
/// Persists target portfolio allocation percentages in SQLite without altering PRAGMA user_version.
/// </summary>
internal sealed class TargetAllocationStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly TransactionWriteStore _backupProvider;

    public TargetAllocationStore() : this(FinanceDatabase.ForApplication(), WorkspaceSchemaMigrator.DefaultWorkspaceId) { }
    public TargetAllocationStore(int workspaceId) : this(FinanceDatabase.ForApplication(), workspaceId) { }

    internal TargetAllocationStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupProvider = new TransactionWriteStore(database, workspaceId);
    }

    internal IReadOnlyList<TargetAllocationEntry> LoadTargets()
    {
        if (!File.Exists(_database.PathName))
            return PortfolioStrategyClasses.DefaultTargets;

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "TargetAllocations"))
            return PortfolioStrategyClasses.DefaultTargets;

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AssetClass, TargetPercent
            FROM TargetAllocations
            WHERE WorkspaceId = $workspaceId;
            """;
        command.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var loaded = new Dictionary<PortfolioStrategyClass, decimal>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Enum.TryParse<PortfolioStrategyClass>(reader.GetString(0), ignoreCase: true, out var cls)
                && decimal.TryParse(reader.GetString(1), NumberStyles.Number, CultureInfo.InvariantCulture, out var pct))
            {
                loaded[cls] = pct;
            }
        }

        if (loaded.Count == 0)
            return PortfolioStrategyClasses.DefaultTargets;

        return PortfolioStrategyClasses.All
            .Select(c => new TargetAllocationEntry(c, loaded.TryGetValue(c, out var pct) ? pct : 0m))
            .ToList();
    }

    internal void SaveTargets(IReadOnlyList<TargetAllocationEntry> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var normalized = NormalizeAndValidate(targets);
        EnsureWorkspaceExists();
        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            foreach (var entry in normalized)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    INSERT INTO TargetAllocations (WorkspaceId, AssetClass, TargetPercent, UpdatedAt)
                    VALUES ($workspaceId, $assetClass, $targetPercent, $updatedAt)
                    ON CONFLICT(WorkspaceId, AssetClass) DO UPDATE SET
                        TargetPercent = excluded.TargetPercent,
                        UpdatedAt = excluded.UpdatedAt;
                    """;
                cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
                cmd.Parameters.AddWithValue("$assetClass", entry.AssetClass.ToString());
                cmd.Parameters.AddWithValue("$targetPercent", entry.TargetPercent.ToString(CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$updatedAt", now);
                cmd.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal static IReadOnlyList<TargetAllocationEntry> NormalizeAndValidate(IReadOnlyList<TargetAllocationEntry> targets)
    {
        var map = PortfolioStrategyClasses.All.ToDictionary(c => c, _ => 0m);
        foreach (var entry in targets)
        {
            if (!Enum.IsDefined(entry.AssetClass))
                throw new ArgumentOutOfRangeException(nameof(targets), "Geçersiz varlık sınıfı.");
            if (entry.TargetPercent < 0m || entry.TargetPercent > 100m)
                throw new ArgumentOutOfRangeException(nameof(targets), "Hedef ağırlık %0 ile %100 arasında olmalıdır.");
            map[entry.AssetClass] = decimal.Round(entry.TargetPercent, 2);
        }

        var sum = map.Values.Sum();
        if (Math.Abs(sum - 100m) > 0.01m)
            throw new ArgumentException($"Hedef varlık dağılımı toplamı %100 olmalıdır (mevcut toplam: %{sum:0.##}).", nameof(targets));

        return PortfolioStrategyClasses.All
            .Select(c => new TargetAllocationEntry(c, map[c]))
            .ToList();
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı.");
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
            CREATE TABLE IF NOT EXISTS TargetAllocations (
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                AssetClass TEXT NOT NULL,
                TargetPercent TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (WorkspaceId, AssetClass)
            );
            """;
        command.ExecuteNonQuery();
    }
}
