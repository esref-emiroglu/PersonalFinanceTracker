using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record FxAccountTransfer(
    int Id,
    int WorkspaceId,
    int SourceAccountId,
    int TargetAccountId,
    string SourceCurrency,
    string TargetCurrency,
    decimal SourceAmount,
    decimal TargetAmount,
    decimal ExchangeRate,
    DateTime TransferDate,
    string Description,
    bool IsCancelled,
    DateTime CreatedAtUtc);

internal sealed record FxAccountTransferInput(
    int SourceAccountId,
    int TargetAccountId,
    decimal SourceAmount,
    decimal TargetAmount,
    decimal ExchangeRate,
    DateTime TransferDate,
    string Description);

/// <summary>
/// Persists cross-currency transfers between accounts of different currencies in the lazy FxAccountTransfers
/// sidecar table without altering AccountMovements same-currency SQLite triggers or PRAGMA user_version.
/// </summary>
internal sealed class FxAccountTransferStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    internal FxAccountTransferStore(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    internal IReadOnlyList<FxAccountTransfer> Load(bool includeCancelled = false)
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "FxAccountTransfers"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = includeCancelled
            ? """
              SELECT Id, WorkspaceId, SourceAccountId, TargetAccountId, SourceCurrency, TargetCurrency,
                     SourceAmount, TargetAmount, ExchangeRate, TransferDate, Description, IsCancelled, CreatedAtUtc
              FROM FxAccountTransfers
              WHERE WorkspaceId = $workspaceId
              ORDER BY TransferDate DESC, Id DESC;
              """
            : """
              SELECT Id, WorkspaceId, SourceAccountId, TargetAccountId, SourceCurrency, TargetCurrency,
                     SourceAmount, TargetAmount, ExchangeRate, TransferDate, Description, IsCancelled, CreatedAtUtc
              FROM FxAccountTransfers
              WHERE WorkspaceId = $workspaceId AND IsCancelled = 0
              ORDER BY TransferDate DESC, Id DESC;
              """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var list = new List<FxAccountTransfer>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new FxAccountTransfer(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetString(5),
                decimal.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(8), CultureInfo.InvariantCulture),
                DateTime.ParseExact(reader.GetString(9), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(10),
                reader.GetInt32(11) != 0,
                DateTime.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return list;
    }

    internal int CreateTransfer(FxAccountTransferInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.SourceAccountId <= 0 || input.TargetAccountId <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "Kaynak ve hedef hesap seçilmelidir.");
        if (input.SourceAccountId == input.TargetAccountId)
            throw new ArgumentException("Kaynak ve hedef hesap farklı olmalıdır.", nameof(input));
        if (input.SourceAmount <= 0m || input.TargetAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Transfer tutarları sıfırdan büyük olmalıdır.");
        if (input.ExchangeRate <= 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Döviz kuru sıfırdan büyük olmalıdır.");
        if (string.IsNullOrWhiteSpace(input.Description))
            throw new ArgumentException("Açıklama boş olamaz.", nameof(input));

        var accounts = new FinancialAccountStore(_database, _workspaceId).Load(includeArchived: true);
        var source = accounts.FirstOrDefault(a => a.Id == input.SourceAccountId)
            ?? throw new InvalidOperationException("Kaynak hesap bu çalışma alanında bulunamadı.");
        var target = accounts.FirstOrDefault(a => a.Id == input.TargetAccountId)
            ?? throw new InvalidOperationException("Hedef hesap bu çalışma alanında bulunamadı.");

        if (source.IsArchived || target.IsArchived)
            throw new InvalidOperationException("Arşivlenmiş hesaplar arasında döviz transferi yapılamaz.");
        if (source.Type == FinancialAccountType.CreditCard || target.Type == FinancialAccountType.CreditCard)
            throw new InvalidOperationException("Çoklu para birimli transfer yalnızca kredi kartı dışındaki aktif hesaplar arasında yapılabilir.");
        if (string.Equals(source.CurrencyCode, target.CurrencyCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Aynı para birimindeki hesaplar için standart transfer ekranını kullanın.");

        var srcAmount = Math.Round(input.SourceAmount, 2, MidpointRounding.AwayFromZero);
        var dstAmount = Math.Round(input.TargetAmount, 2, MidpointRounding.AwayFromZero);
        if (source.Balance < srcAmount)
            throw new InvalidOperationException($"Kaynak hesapta yeterli bakiye yok. Mevcut: {source.Balance:N2} {source.CurrencyCode}");

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        EnsureTable(connection);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO FxAccountTransfers
            (WorkspaceId, SourceAccountId, TargetAccountId, SourceCurrency, TargetCurrency,
             SourceAmount, TargetAmount, ExchangeRate, TransferDate, Description, IsCancelled, CreatedAtUtc)
            VALUES
            ($workspaceId, $sourceId, $targetId, $srcCur, $dstCur,
             $srcAmount, $dstAmount, $rate, $date, $desc, 0, $createdUtc);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$sourceId", source.Id);
        cmd.Parameters.AddWithValue("$targetId", target.Id);
        cmd.Parameters.AddWithValue("$srcCur", source.CurrencyCode);
        cmd.Parameters.AddWithValue("$dstCur", target.CurrencyCode);
        cmd.Parameters.AddWithValue("$srcAmount", srcAmount.ToString("0.00", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$dstAmount", dstAmount.ToString("0.00", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$rate", Math.Round(input.ExchangeRate, 6, MidpointRounding.AwayFromZero).ToString("0.######", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$date", input.TransferDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$desc", input.Description.Trim());
        cmd.Parameters.AddWithValue("$createdUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal void CancelTransfer(int transferId)
    {
        if (transferId <= 0 || !File.Exists(_database.PathName))
            throw new ArgumentOutOfRangeException(nameof(transferId));

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        if (!TableExists(connection, "FxAccountTransfers"))
            throw new InvalidOperationException("Döviz transferi tablosu bulunamadı.");

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE FxAccountTransfers SET IsCancelled = 1 WHERE Id = $id AND WorkspaceId = $workspaceId AND IsCancelled = 0;";
        cmd.Parameters.AddWithValue("$id", transferId);
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("İptal edilecek aktif döviz transferi bulunamadı.");
    }

    private static void EnsureTable(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS FxAccountTransfers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL,
                SourceAccountId INTEGER NOT NULL,
                TargetAccountId INTEGER NOT NULL,
                SourceCurrency TEXT NOT NULL,
                TargetCurrency TEXT NOT NULL,
                SourceAmount TEXT NOT NULL,
                TargetAmount TEXT NOT NULL,
                ExchangeRate TEXT NOT NULL,
                TransferDate TEXT NOT NULL,
                Description TEXT NOT NULL,
                IsCancelled INTEGER NOT NULL DEFAULT 0,
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_FxAccountTransfers_Workspace
            ON FxAccountTransfers (WorkspaceId, IsCancelled, TransferDate);
            """;
        cmd.ExecuteNonQuery();
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }
}
