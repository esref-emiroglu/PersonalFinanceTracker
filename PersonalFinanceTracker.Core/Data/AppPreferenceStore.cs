using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

public enum AppThemeMode
{
    Dark = 0,
    Light = 1,
    System = 2
}

internal sealed record AppSettings(
    string BaseCurrency,
    bool AutoBackupBeforeWrite,
    int DefaultForecastMonths,
    string DateFormat,
    bool MinimizeToTrayOnClose = false,
    bool DailySilentBackupEnabled = false,
    AppThemeMode ThemeMode = AppThemeMode.Dark,
    string LanguageCode = "tr-TR",
    int MarketAutoRefreshMinutes = 0)
{
    internal static AppSettings Default { get; } = new("TRY", true, 6, "dd.MM.yyyy", false, false, AppThemeMode.Dark, "tr-TR", 0);
    internal static IReadOnlyList<string> SupportedBaseCurrencies { get; } = ["TRY", "USD", "EUR", "GBP"];
    internal static IReadOnlyList<string> SupportedLanguages { get; } = ["tr-TR", "en-US"];
    internal static IReadOnlyList<int> SupportedMarketAutoRefreshMinutes { get; } = [0, 5, 15];
}

/// <summary>
/// Persists application-level user preferences in SQLite without altering PRAGMA user_version.
/// </summary>
internal sealed class AppPreferenceStore
{
    private const string KeyBaseCurrency = "BaseCurrency";
    private const string KeyAutoBackup = "AutoBackupBeforeWrite";
    private const string KeyForecastMonths = "DefaultForecastMonths";
    private const string KeyDateFormat = "DateFormat";
    private const string KeyMinimizeToTray = "MinimizeToTrayOnClose";
    private const string KeyDailySilentBackup = "DailySilentBackupEnabled";
    private const string KeyThemeMode = "ThemeMode";
    private const string KeyLanguageCode = "LanguageCode";
    private const string KeyMarketAutoRefreshMinutes = "MarketAutoRefreshMinutes";

    private readonly FinanceDatabase _database;

    public AppPreferenceStore() : this(FinanceDatabase.ForApplication()) { }

    internal AppPreferenceStore(FinanceDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    internal AppSettings Load()
    {
        if (!File.Exists(_database.PathName))
            return AppSettings.Default;

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "AppPreferences"))
            return AppSettings.Default;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Key, Value FROM AppPreferences;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            values[reader.GetString(0)] = reader.GetString(1);
        }

        var defaults = AppSettings.Default;
        var baseCurrency = values.TryGetValue(KeyBaseCurrency, out var cur) && cur.Trim().Length == 3
            ? cur.Trim().ToUpperInvariant()
            : defaults.BaseCurrency;
        var autoBackup = values.TryGetValue(KeyAutoBackup, out var autoRaw)
            && bool.TryParse(autoRaw, out var parsedAuto)
            ? parsedAuto
            : defaults.AutoBackupBeforeWrite;
        var forecastMonths = values.TryGetValue(KeyForecastMonths, out var monthsRaw)
            && int.TryParse(monthsRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMonths)
            && parsedMonths is >= 3 and <= 24
            ? parsedMonths
            : defaults.DefaultForecastMonths;
        var dateFormat = values.TryGetValue(KeyDateFormat, out var fmt) && !string.IsNullOrWhiteSpace(fmt)
            ? fmt.Trim()
            : defaults.DateFormat;
        var minimizeToTray = values.TryGetValue(KeyMinimizeToTray, out var trayRaw)
            && bool.TryParse(trayRaw, out var parsedTray)
            ? parsedTray
            : defaults.MinimizeToTrayOnClose;
        var dailyBackup = values.TryGetValue(KeyDailySilentBackup, out var dailyRaw)
            && bool.TryParse(dailyRaw, out var parsedDaily)
            ? parsedDaily
            : defaults.DailySilentBackupEnabled;
        var themeMode = values.TryGetValue(KeyThemeMode, out var themeRaw)
            && Enum.TryParse<AppThemeMode>(themeRaw, ignoreCase: true, out var parsedTheme)
            && Enum.IsDefined(parsedTheme)
            ? parsedTheme
            : defaults.ThemeMode;
        var languageCode = values.TryGetValue(KeyLanguageCode, out var langRaw)
            && string.Equals(langRaw.Trim(), "en-US", StringComparison.OrdinalIgnoreCase)
            ? "en-US"
            : defaults.LanguageCode;
        var marketAutoRefreshMinutes = values.TryGetValue(KeyMarketAutoRefreshMinutes, out var refreshRaw)
            && int.TryParse(refreshRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRefresh)
            && parsedRefresh is 0 or 5 or 15
            ? parsedRefresh
            : defaults.MarketAutoRefreshMinutes;

        return new AppSettings(baseCurrency, autoBackup, forecastMonths, dateFormat, minimizeToTray, dailyBackup, themeMode, languageCode, marketAutoRefreshMinutes);
    }

    internal void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var currency = (settings.BaseCurrency ?? string.Empty).Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsLetter))
            throw new ArgumentException("Baz para birimi 3 harfli ISO kodu olmalıdır (ör. TRY, USD, EUR).", nameof(settings));
        if (settings.DefaultForecastMonths is < 3 or > 24)
            throw new ArgumentOutOfRangeException(nameof(settings), "Projeksiyon süresi 3 ile 24 ay arasında olmalıdır.");
        var dateFormat = (settings.DateFormat ?? string.Empty).Trim();
        if (dateFormat.Length == 0)
            throw new ArgumentException("Tarih biçimi boş olamaz.", nameof(settings));

        new TransactionWriteStore(_database).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            using (var ddl = connection.CreateCommand())
            {
                ddl.Transaction = transaction;
                ddl.CommandText = """
                    CREATE TABLE IF NOT EXISTS AppPreferences (
                        Key TEXT PRIMARY KEY,
                        Value TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL
                    );
                    """;
                ddl.ExecuteNonQuery();
            }

            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            Upsert(connection, transaction, KeyBaseCurrency, currency, now);
            Upsert(connection, transaction, KeyAutoBackup, settings.AutoBackupBeforeWrite ? "true" : "false", now);
            Upsert(connection, transaction, KeyForecastMonths, settings.DefaultForecastMonths.ToString(CultureInfo.InvariantCulture), now);
            Upsert(connection, transaction, KeyDateFormat, dateFormat, now);
            Upsert(connection, transaction, KeyMinimizeToTray, settings.MinimizeToTrayOnClose ? "true" : "false", now);
            Upsert(connection, transaction, KeyDailySilentBackup, settings.DailySilentBackupEnabled ? "true" : "false", now);
            Upsert(connection, transaction, KeyThemeMode, settings.ThemeMode.ToString(), now);
            Upsert(connection, transaction, KeyLanguageCode, NormalizeLanguageCode(settings.LanguageCode), now);
            Upsert(connection, transaction, KeyMarketAutoRefreshMinutes, (settings.MarketAutoRefreshMinutes is 5 or 15 ? settings.MarketAutoRefreshMinutes : 0).ToString(CultureInfo.InvariantCulture), now);

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private static string NormalizeLanguageCode(string? raw)
        => string.Equals(raw?.Trim(), "en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : "tr-TR";

    private static void Upsert(SqliteConnection connection, SqliteTransaction transaction, string key, string value, string nowUtc)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO AppPreferences (Key, Value, UpdatedAtUtc)
            VALUES ($key, $value, $now)
            ON CONFLICT(Key) DO UPDATE SET
                Value = excluded.Value,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$now", nowUtc);
        command.ExecuteNonQuery();
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }
}
