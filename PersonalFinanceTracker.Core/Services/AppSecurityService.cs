using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record AppSecurityStatus(
    bool IsLockEnabled,
    int IdleTimeoutMinutes,
    int FailedAttempts,
    DateTime? LockoutUntilUtc);

internal sealed record UnlockAttemptResult(
    bool Succeeded,
    bool IsLockedOut,
    TimeSpan RemainingLockout,
    int FailedAttempts,
    string Message);

/// <summary>
/// Manages PBKDF2-HMAC-SHA256 application lock credentials (in lazy sidecar table AppSecurity,
/// without altering PRAGMA user_version) and global shoulder-surfing Privacy Mode state.
/// </summary>
internal sealed class AppSecurityService
{
    internal const int DefaultPbkdf2Iterations = 600_000;
    internal const int MinSecretLength = 4;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private readonly FinanceDatabase _database;
    private readonly int _iterations;
    private readonly object _privacyGate = new();
    private bool _isPrivacyModeEnabled;

    internal AppSecurityService(FinanceDatabase database, int pbkdf2Iterations = DefaultPbkdf2Iterations)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (pbkdf2Iterations < 10_000)
            throw new ArgumentOutOfRangeException(nameof(pbkdf2Iterations));
        _iterations = pbkdf2Iterations;
    }

    internal bool IsPrivacyModeEnabled
    {
        get
        {
            lock (_privacyGate) return _isPrivacyModeEnabled;
        }
    }

    internal event Action? PrivacyModeChanged;

    internal bool TogglePrivacyMode()
    {
        bool next;
        lock (_privacyGate)
        {
            _isPrivacyModeEnabled = !_isPrivacyModeEnabled;
            next = _isPrivacyModeEnabled;
        }
        PrivacyModeChanged?.Invoke();
        return next;
    }

    internal void SetPrivacyMode(bool enabled)
    {
        bool changed;
        lock (_privacyGate)
        {
            changed = _isPrivacyModeEnabled != enabled;
            _isPrivacyModeEnabled = enabled;
        }
        if (changed)
            PrivacyModeChanged?.Invoke();
    }

    internal string Mask(string formattedValue, string? currencyCode = "TRY")
    {
        if (!IsPrivacyModeEnabled)
            return formattedValue;

        var symbol = CurrencySymbol(currencyCode);
        return $"{symbol} ••••";
    }

    internal string FormatMoney(decimal amount, string? currencyCode = "TRY", string format = "N2")
    {
        var code = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();
        if (IsPrivacyModeEnabled)
            return $"{CurrencySymbol(code)} ••••";

        return code == "TRY"
            ? $"{amount.ToString(format, Tr)} TL"
            : $"{amount.ToString(format, Tr)} {code}";
    }

    internal AppSecurityStatus LoadStatus()
    {
        if (!File.Exists(_database.PathName))
            return new AppSecurityStatus(false, 15, 0, null);

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "AppSecurity"))
            return new AppSecurityStatus(false, 15, 0, null);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT IsLockEnabled, IdleTimeoutMinutes, FailedAttempts, LockoutUntilUtc, PasswordHash, PasswordSalt FROM AppSecurity WHERE Id = 1;";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return new AppSecurityStatus(false, 15, 0, null);

        var hasCreds = !reader.IsDBNull(4) && !reader.IsDBNull(5);
        var enabled = reader.GetInt32(0) != 0 && hasCreds;
        var idleMinutes = Math.Max(0, reader.GetInt32(1));
        var failed = Math.Max(0, reader.GetInt32(2));
        DateTime? lockoutUntil = reader.IsDBNull(3)
            ? null
            : DateTime.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

        return new AppSecurityStatus(enabled, idleMinutes, failed, lockoutUntil);
    }

    internal void EnableOrChangeLock(string newSecret, int idleTimeoutMinutes = 15, string? currentSecret = null)
    {
        if (string.IsNullOrWhiteSpace(newSecret) || newSecret.Length < MinSecretLength)
            throw new ArgumentException($"PIN veya parola en az {MinSecretLength} karakter olmalıdır.", nameof(newSecret));
        if (idleTimeoutMinutes < 0)
            throw new ArgumentOutOfRangeException(nameof(idleTimeoutMinutes));

        var currentStatus = LoadStatus();
        if (currentStatus.IsLockEnabled)
        {
            if (string.IsNullOrEmpty(currentSecret))
                throw new InvalidOperationException("Mevcut kilidi değiştirmek için mevcut PIN veya parolanızı girin.");
            var check = VerifySecret(currentSecret);
            if (!check.Succeeded)
                throw new InvalidOperationException(check.Message);
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var secretBytes = Encoding.UTF8.GetBytes(newSecret);
        byte[]? hash = null;
        try
        {
            hash = Rfc2898DeriveBytes.Pbkdf2(secretBytes, salt, _iterations, HashAlgorithmName.SHA256, HashSize);
            var hashB64 = Convert.ToBase64String(hash);
            var saltB64 = Convert.ToBase64String(salt);

            using var connection = _database.OpenReadWrite();
            using var tx = connection.BeginTransaction(deferred: false);
            try
            {
                EnsureTableExists(connection, tx);
                UpsertRow(connection, tx, hashB64, saltB64, _iterations, enabled: true, idleTimeoutMinutes, failedAttempts: 0, lockoutUntilUtc: null);
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); } catch (SqliteException) { }
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
            CryptographicOperations.ZeroMemory(salt);
            if (hash is not null) CryptographicOperations.ZeroMemory(hash);
        }
    }

    internal void DisableLock(string currentSecret)
    {
        var currentStatus = LoadStatus();
        if (!currentStatus.IsLockEnabled)
            return;

        if (string.IsNullOrEmpty(currentSecret))
            throw new InvalidOperationException("Kilidi kaldırmak için mevcut PIN veya parolanızı girin.");

        var check = VerifySecret(currentSecret);
        if (!check.Succeeded)
            throw new InvalidOperationException(check.Message);

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, tx);
            UpsertRow(connection, tx, null, null, _iterations, enabled: false, currentStatus.IdleTimeoutMinutes, failedAttempts: 0, lockoutUntilUtc: null);
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void UpdateIdleTimeout(int idleTimeoutMinutes)
    {
        if (idleTimeoutMinutes < 0)
            throw new ArgumentOutOfRangeException(nameof(idleTimeoutMinutes));
        if (!File.Exists(_database.PathName))
            return;

        using var connection = _database.OpenReadWrite();
        using var tx = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, tx);
            using var existingCmd = connection.CreateCommand();
            existingCmd.Transaction = tx;
            existingCmd.CommandText = "SELECT COUNT(*) FROM AppSecurity WHERE Id = 1;";
            var exists = Convert.ToInt32(existingCmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;

            if (!exists)
            {
                UpsertRow(connection, tx, null, null, _iterations, enabled: false, idleTimeoutMinutes, failedAttempts: 0, lockoutUntilUtc: null);
            }
            else
            {
                using var updateCmd = connection.CreateCommand();
                updateCmd.Transaction = tx;
                updateCmd.CommandText = "UPDATE AppSecurity SET IdleTimeoutMinutes = $idle, UpdatedAtUtc = $now WHERE Id = 1;";
                updateCmd.Parameters.AddWithValue("$idle", idleTimeoutMinutes);
                updateCmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                updateCmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal UnlockAttemptResult VerifySecret(string candidate, DateTime? utcNow = null)
    {
        var now = (utcNow ?? DateTime.UtcNow).ToUniversalTime();
        if (!File.Exists(_database.PathName))
            return new UnlockAttemptResult(true, false, TimeSpan.Zero, 0, "Kilit etkin değil.");

        string? storedHashB64;
        string? storedSaltB64;
        int iterations;
        bool isEnabled;
        int failedAttempts;
        DateTime? lockoutUntil = null;

        using (var readConn = _database.OpenReadOnly())
        {
            if (!TableExists(readConn, "AppSecurity"))
                return new UnlockAttemptResult(true, false, TimeSpan.Zero, 0, "Kilit etkin değil.");

            using var cmd = readConn.CreateCommand();
            cmd.CommandText = "SELECT PasswordHash, PasswordSalt, Iterations, IsLockEnabled, FailedAttempts, LockoutUntilUtc FROM AppSecurity WHERE Id = 1;";
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return new UnlockAttemptResult(true, false, TimeSpan.Zero, 0, "Kilit etkin değil.");

            storedHashB64 = reader.IsDBNull(0) ? null : reader.GetString(0);
            storedSaltB64 = reader.IsDBNull(1) ? null : reader.GetString(1);
            iterations = reader.GetInt32(2);
            isEnabled = reader.GetInt32(3) != 0;
            failedAttempts = Math.Max(0, reader.GetInt32(4));
            if (!reader.IsDBNull(5))
                lockoutUntil = DateTime.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }

        if (!isEnabled || string.IsNullOrEmpty(storedHashB64) || string.IsNullOrEmpty(storedSaltB64))
            return new UnlockAttemptResult(true, false, TimeSpan.Zero, 0, "Kilit etkin değil.");

        if (lockoutUntil.HasValue && lockoutUntil.Value > now)
        {
            var remaining = lockoutUntil.Value - now;
            var secs = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
            return new UnlockAttemptResult(false, true, remaining, failedAttempts, $"Çok fazla hatalı deneme. Lütfen {secs} sn bekleyin.");
        }

        if (string.IsNullOrEmpty(candidate))
            return RecordFailure(failedAttempts, now);

        var salt = Convert.FromBase64String(storedSaltB64);
        var expectedHash = Convert.FromBase64String(storedHashB64);
        var candidateBytes = Encoding.UTF8.GetBytes(candidate);
        byte[]? actualHash = null;
        bool matched;
        try
        {
            actualHash = Rfc2898DeriveBytes.Pbkdf2(candidateBytes, salt, Math.Max(10_000, iterations), HashAlgorithmName.SHA256, expectedHash.Length);
            matched = CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(candidateBytes);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(expectedHash);
            if (actualHash is not null) CryptographicOperations.ZeroMemory(actualHash);
        }

        if (matched)
        {
            ResetFailureState();
            return new UnlockAttemptResult(true, false, TimeSpan.Zero, 0, "Kilit açıldı.");
        }

        return RecordFailure(failedAttempts, now);
    }

    private UnlockAttemptResult RecordFailure(int previousFailures, DateTime nowUtc)
    {
        var nextFailures = previousFailures + 1;
        var throttleSeconds = nextFailures switch
        {
            <= 2 => 0,
            3 => 5,
            4 => 15,
            _ => 30
        };
        DateTime? lockoutUntil = throttleSeconds > 0 ? nowUtc.AddSeconds(throttleSeconds) : null;

        using var conn = _database.OpenReadWrite();
        using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE AppSecurity SET FailedAttempts = $failed, LockoutUntilUtc = $lockout, UpdatedAtUtc = $now WHERE Id = 1;";
            cmd.Parameters.AddWithValue("$failed", nextFailures);
            cmd.Parameters.AddWithValue("$lockout", lockoutUntil.HasValue ? lockoutUntil.Value.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
            cmd.Parameters.AddWithValue("$now", nowUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }

        var message = throttleSeconds > 0
            ? $"PIN veya parola hatalı ({nextFailures}. deneme). Güvenlik için {throttleSeconds} sn bekleme uygulandı."
            : "PIN veya parola hatalı.";

        return new UnlockAttemptResult(
            false,
            throttleSeconds > 0,
            throttleSeconds > 0 ? TimeSpan.FromSeconds(throttleSeconds) : TimeSpan.Zero,
            nextFailures,
            message);
    }

    private void ResetFailureState()
    {
        using var conn = _database.OpenReadWrite();
        using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE AppSecurity SET FailedAttempts = 0, LockoutUntilUtc = NULL, UpdatedAtUtc = $now WHERE Id = 1;";
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private static string CurrencySymbol(string? currencyCode) => currencyCode?.Trim().ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        _ => "₺"
    };

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static void EnsureTableExists(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS AppSecurity (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                PasswordHash TEXT NULL,
                PasswordSalt TEXT NULL,
                Iterations INTEGER NOT NULL,
                IsLockEnabled INTEGER NOT NULL DEFAULT 0 CHECK (IsLockEnabled IN (0, 1)),
                IdleTimeoutMinutes INTEGER NOT NULL DEFAULT 15,
                FailedAttempts INTEGER NOT NULL DEFAULT 0,
                LockoutUntilUtc TEXT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private static void UpsertRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string? hashB64,
        string? saltB64,
        int iterations,
        bool enabled,
        int idleTimeoutMinutes,
        int failedAttempts,
        DateTime? lockoutUntilUtc)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO AppSecurity (Id, PasswordHash, PasswordSalt, Iterations, IsLockEnabled, IdleTimeoutMinutes, FailedAttempts, LockoutUntilUtc, UpdatedAtUtc)
            VALUES (1, $hash, $salt, $iter, $enabled, $idle, $failed, $lockout, $now)
            ON CONFLICT(Id) DO UPDATE SET
                PasswordHash = excluded.PasswordHash,
                PasswordSalt = excluded.PasswordSalt,
                Iterations = excluded.Iterations,
                IsLockEnabled = excluded.IsLockEnabled,
                IdleTimeoutMinutes = excluded.IdleTimeoutMinutes,
                FailedAttempts = excluded.FailedAttempts,
                LockoutUntilUtc = excluded.LockoutUntilUtc,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        cmd.Parameters.AddWithValue("$hash", (object?)hashB64 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$salt", (object?)saltB64 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$iter", iterations);
        cmd.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$idle", idleTimeoutMinutes);
        cmd.Parameters.AddWithValue("$failed", failedAttempts);
        cmd.Parameters.AddWithValue("$lockout", lockoutUntilUtc.HasValue ? lockoutUntilUtc.Value.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }
}
