using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Persists cached FX rates in SQLite without modifying PRAGMA user_version.
/// </summary>
internal sealed class ExchangeRateStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;

    public ExchangeRateStore() : this(FinanceDatabase.ForApplication()) { }

    internal ExchangeRateStore(FinanceDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _backupProvider = new TransactionWriteStore(database);
    }

    internal IReadOnlyList<ExchangeRateQuote> LoadAll()
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "ExchangeRates"))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT BaseCurrency, TargetCurrency, Rate, Source, UpdatedAt
            FROM ExchangeRates
            ORDER BY BaseCurrency ASC, TargetCurrency ASC;
            """;

        var items = new List<ExchangeRateQuote>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!decimal.TryParse(reader.GetString(2), NumberStyles.Number, CultureInfo.InvariantCulture, out var rate)
                || rate <= 0m)
                throw new InvalidDataException($"Kur değeri geçerli değil: {reader.GetString(2)}");

            items.Add(new ExchangeRateQuote(
                reader.GetString(0),
                reader.GetString(1),
                rate,
                reader.GetString(3),
                DateTime.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return items;
    }

    internal int UpsertRates(IEnumerable<ExchangeRateQuote> rates)
    {
        ArgumentNullException.ThrowIfNull(rates);
        var normalized = new List<ExchangeRateQuote>();
        foreach (var quote in rates)
        {
            ArgumentNullException.ThrowIfNull(quote);
            var from = (quote.BaseCurrency ?? string.Empty).Trim().ToUpperInvariant();
            var to = (quote.TargetCurrency ?? string.Empty).Trim().ToUpperInvariant();
            if (from.Length != 3 || !from.All(char.IsAsciiLetter)
                || to.Length != 3 || !to.All(char.IsAsciiLetter))
                throw new ArgumentException("Kur para birimi kodları 3 harfli ASCII kod olmalıdır.", nameof(rates));
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Baz ve hedef para birimi aynı olamaz.", nameof(rates));
            if (quote.Rate <= 0m)
                throw new ArgumentOutOfRangeException(nameof(rates), "Döviz kuru sıfırdan büyük olmalıdır.");

            var source = string.IsNullOrWhiteSpace(quote.Source) ? "Manual" : quote.Source.Trim();
            if (source.Length > 60) source = source[..60];
            var updatedAt = quote.UpdatedAtUtc.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(quote.UpdatedAtUtc, DateTimeKind.Utc)
                : quote.UpdatedAtUtc.ToUniversalTime();

            normalized.Add(new ExchangeRateQuote(from, to, quote.Rate, source, updatedAt));
        }

        if (normalized.Count == 0)
            return 0;

        _backupProvider.CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var count = 0;
            foreach (var quote in normalized)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO ExchangeRates (BaseCurrency, TargetCurrency, Rate, Source, UpdatedAt)
                    VALUES ($base, $target, $rate, $source, $updatedAt)
                    ON CONFLICT(BaseCurrency, TargetCurrency) DO UPDATE SET
                        Rate = excluded.Rate,
                        Source = excluded.Source,
                        UpdatedAt = excluded.UpdatedAt;
                    """;
                command.Parameters.AddWithValue("$base", quote.BaseCurrency);
                command.Parameters.AddWithValue("$target", quote.TargetCurrency);
                command.Parameters.AddWithValue("$rate", quote.Rate.ToString(CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$source", quote.Source);
                command.Parameters.AddWithValue("$updatedAt", quote.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                command.ExecuteNonQuery();
                count++;
            }

            transaction.Commit();
            return count;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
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
            CREATE TABLE IF NOT EXISTS ExchangeRates (
                BaseCurrency TEXT NOT NULL CHECK (length(BaseCurrency) = 3),
                TargetCurrency TEXT NOT NULL CHECK (length(TargetCurrency) = 3),
                Rate TEXT NOT NULL,
                Source TEXT NOT NULL DEFAULT 'Manual',
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (BaseCurrency, TargetCurrency)
            );
            """;
        command.ExecuteNonQuery();
    }
}
