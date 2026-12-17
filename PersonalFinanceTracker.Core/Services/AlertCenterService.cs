using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal enum AlertSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

internal enum AlertCategory
{
    CreditCardDue,
    RecurringDue,
    BudgetThreshold,
    PortfolioDrift,
    BackupStale,
    SpendingAnomaly,
    DiscoveredSubscription,
    LoanDue,
    DebtDue
}

internal sealed record ProactiveAlert(
    string AlertKey,
    AlertCategory Category,
    AlertSeverity Severity,
    string Title,
    string Message,
    string ActionLabel,
    string ActionKey,
    string TargetPage,
    DateTime GeneratedAtLocal,
    bool IsRead,
    DateTime? SnoozedUntilLocal);

internal sealed class AlertCenterService
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly BackupRestoreService _backupService;
    private readonly LocalizationService? _localization;

    internal AlertCenterService(
        FinanceDatabase database,
        int workspaceId,
        BackupRestoreService? backupService = null,
        LocalizationService? localization = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _backupService = backupService ?? new BackupRestoreService(database);
        _localization = localization;
    }

    private bool IsEnglish => _localization?.IsEnglish == true;

    internal IReadOnlyList<ProactiveAlert> EvaluateAlerts(DateTime? referenceLocal = null, bool includeSnoozed = false)
    {
        var nowLocal = referenceLocal ?? DateTime.Now;
        var today = nowLocal.Date;
        var states = LoadAlertStates();
        var alerts = new List<ProactiveAlert>();

        if (!File.Exists(_database.PathName))
            return alerts;

        // 1. Credit card statement due within 5 days or overdue
        if (_database.SupportsAccountsSchema())
        {
            var statements = new CreditCardStatementService(_database, _workspaceId).BuildAllCardSummaries(today);
            foreach (var card in statements.Where(s => s.ClosedStatementDebt > 0m))
            {
                var daysLeft = (card.Cycle.ClosedDueDate.Date - today).Days;
                if (daysLeft <= 5)
                {
                    var key = $"card-due:{card.AccountId}:{card.Cycle.ClosedDueDate:yyyyMMdd}";
                    var severity = daysLeft <= 1 ? AlertSeverity.Critical : AlertSeverity.Warning;
                    var timing = IsEnglish
                        ? (daysLeft < 0
                            ? $"{Math.Abs(daysLeft)} day(s) overdue"
                            : daysLeft == 0 ? "Due TODAY" : $"{daysLeft} day(s) left ({card.Cycle.ClosedDueDate:MM/dd})")
                        : (daysLeft < 0
                            ? $"{Math.Abs(daysLeft)} gün gecikti"
                            : daysLeft == 0 ? "Son ödeme günü BUGÜN" : $"{daysLeft} gün kaldı ({card.Cycle.ClosedDueDate:dd.MM})");
                    alerts.Add(CreateAlert(
                        key,
                        AlertCategory.CreditCardDue,
                        severity,
                        IsEnglish ? $"{card.AccountName} Statement" : $"{card.AccountName} Ekstresi",
                        IsEnglish
                            ? $"Closed statement debt {card.ClosedStatementDebt:N2} {card.CurrencyCode} · {timing}."
                            : $"Kesilmiş ekstre borcu {card.ClosedStatementDebt:N2} {card.CurrencyCode} · {timing}.",
                        IsEnglish ? "Pay Statement" : "Ekstre Öde",
                        "alert:pay-statement",
                        "accounts",
                        nowLocal,
                        states));
                }
            }
        }

        // 2. Due recurring income/expense plans
        if (_database.SupportsRecurringSchema())
        {
            var recurringStore = new RecurringPlanStore(_database, _workspaceId);
            var activePlans = recurringStore.LoadPlans().Where(p => p.IsActive && !p.IsCancelled).ToList();
            if (activePlans.Count > 0)
            {
                var start = activePlans.Min(p => p.StartDate);
                var dueItems = recurringStore.LoadOccurrences(start, today)
                    .Where(o => o.Status == RecurrenceOccurrenceStatus.Pending && o.EffectiveDate.Date <= today)
                    .ToList();
                if (dueItems.Count > 0)
                {
                    var maxOverdueDays = dueItems.Max(o => (today - o.EffectiveDate.Date).Days);
                    var severity = maxOverdueDays >= 3 ? AlertSeverity.Critical : AlertSeverity.Warning;
                    var totalDue = dueItems.Sum(o => o.Amount);
                    alerts.Add(CreateAlert(
                        $"recurring-due:{today:yyyyMMdd}",
                        AlertCategory.RecurringDue,
                        severity,
                        IsEnglish ? $"{dueItems.Count} Recurring Plans Due" : $"{dueItems.Count} Vadesi Gelmiş Düzenli Plan",
                        IsEnglish
                            ? $"{totalDue.ToString("C2", Tr)} total pending scheduled entries await posting."
                            : $"Toplam {totalDue.ToString("C2", Tr)} tutarında bekleyen planlı işlem işlenmeyi bekliyor.",
                        IsEnglish ? "Process Plans" : "Planları İşle",
                        "alert:post-due-plans",
                        "recurring",
                        nowLocal,
                        states));
                }
            }
        }

        // 3. Category budgets >= 80% or >= 100%
        var budgets = new ReadOnlyFinanceStore(_database, _workspaceId).LoadBudgets(today.Year, today.Month);
        foreach (var budget in budgets.Where(b => b.LimitAmount > 0m))
        {
            var ratio = budget.SpentAmount / budget.LimitAmount;
            if (ratio >= 0.80m)
            {
                var exceeded = ratio >= 1.0m;
                var severity = exceeded ? AlertSeverity.Critical : AlertSeverity.Warning;
                var pctText = (ratio * 100m).ToString("0", Tr);
                alerts.Add(CreateAlert(
                    $"budget:{budget.Category}:{today:yyyyMM}",
                    AlertCategory.BudgetThreshold,
                    severity,
                    IsEnglish
                        ? (exceeded ? $"Budget Exceeded: {budget.Category}" : $"Budget Warning: {budget.Category}")
                        : (exceeded ? $"Bütçe Aşımı: {budget.Category}" : $"Bütçe Uyarısı: {budget.Category}"),
                    IsEnglish
                        ? $"{budget.Category} spending reached {pctText}% of limit ({budget.SpentAmount.ToString("C2", Tr)} / {budget.LimitAmount.ToString("C2", Tr)})."
                        : $"{budget.Category} harcaması limitin %{pctText}'ine ulaştı ({budget.SpentAmount.ToString("C2", Tr)} / {budget.LimitAmount.ToString("C2", Tr)}).",
                    IsEnglish ? "Open Budgets" : "Bütçeleri Aç",
                    "alert:open-budgets",
                    "budgets",
                    nowLocal,
                    states));
            }
        }

        // 4. Portfolio allocation drift > ±5%
        var holdings = new InvestmentStore(_database, _workspaceId).Load();
        if (holdings.Count > 0)
        {
            var accounts = _database.SupportsAccountsSchema()
                ? new FinancialAccountStore(_database, _workspaceId).Load(includeArchived: false)
                : [];
            var rates = new ExchangeRateStore(_database).LoadAll();
            var targets = new TargetAllocationStore(_database, _workspaceId).LoadTargets();
            var baseCurrency = new AppPreferenceStore(_database).Load().BaseCurrency;

            var plan = new PortfolioStrategyService().BuildRebalancePlan(holdings, accounts, rates, targets, baseCurrency);
            foreach (var row in plan.Rows.Where(r => Math.Abs(r.DriftPercent) > 5m))
            {
                var sign = row.DriftPercent > 0m ? "+" : string.Empty;
                alerts.Add(CreateAlert(
                    $"drift:{row.AssetClass}",
                    AlertCategory.PortfolioDrift,
                    AlertSeverity.Warning,
                    IsEnglish ? $"Portfolio Drift: {row.Label}" : $"Portföy Sapması: {row.Label}",
                    IsEnglish
                        ? $"Current weight {row.CurrentWeightPercent:0.#}% · Target {row.TargetWeightPercent:0.#}% ({sign}{row.DriftPercent:0.#}% drift)."
                        : $"Mevcut ağırlık %{row.CurrentWeightPercent:0.#} · Hedef %{row.TargetWeightPercent:0.#} ({sign}%{row.DriftPercent:0.#} sapma).",
                    IsEnglish ? "Go to Strategy" : "Stratejiye Git",
                    "alert:open-strategy",
                    "investments",
                    nowLocal,
                    states));
            }
        }

        // 5. No verified or encrypted backup in the last 7 days
        var latestBackupLocal = FindLatestBackupTimestampLocal();
        if (latestBackupLocal is null || (nowLocal - latestBackupLocal.Value).TotalDays >= 7d)
        {
            var detail = latestBackupLocal is null
                ? (IsEnglish ? "No verified or encrypted database backup found yet." : "Henüz doğrulanmış veya şifreli bir veritabanı yedeği bulunamadı.")
                : (IsEnglish ? $"Last backup was on {latestBackupLocal.Value:yyyy-MM-dd HH:mm} (older than 7 days)." : $"Son yedek {latestBackupLocal.Value:dd.MM.yyyy HH:mm} tarihinde alınmış (7 günden eski).");
            alerts.Add(CreateAlert(
                "backup-stale",
                AlertCategory.BackupStale,
                AlertSeverity.Warning,
                IsEnglish ? "Backup Reminder" : "Yedekleme Hatırlatıcısı",
                detail,
                IsEnglish ? "Backup Now" : "Şimdi Yedek Al",
                "alert:backup-now",
                "settings",
                nowLocal,
                states));
        }

        // 6. Smart Insights: spending anomalies & hidden recurring subscriptions
        var lookbackStart = new DateTime(today.Year, today.Month, 1).AddMonths(-6);
        var recentHistory = new ReadOnlyFinanceStore(_database, _workspaceId).LoadTransactionsBetween(lookbackStart, today);
        if (recentHistory.Count > 0)
        {
            var plans = _database.SupportsRecurringSchema()
                ? new RecurringPlanStore(_database, _workspaceId).LoadPlans()
                : [];
            var rateList = new ExchangeRateStore(_database).LoadAll();
            var baseCurr = new AppPreferenceStore(_database).Load().BaseCurrency;
            var smartReport = new SmartInsightsEngine(_localization).Analyze(today, recentHistory, plans, holdings, rateList, baseCurr);

            foreach (var anomaly in smartReport.Anomalies.Take(2))
            {
                var suffix = anomaly.IsSingleLargeExpense ? $"tx:{SmartInsightsEngine.NormalizeDescription(anomaly.TransactionDescription)}" : "cat";
                alerts.Add(CreateAlert(
                    $"anomaly:{anomaly.Category}:{today:yyyyMM}:{suffix}",
                    AlertCategory.SpendingAnomaly,
                    anomaly.ExcessPercent >= 60m ? AlertSeverity.Critical : AlertSeverity.Warning,
                    IsEnglish
                        ? (anomaly.IsSingleLargeExpense ? $"High Expense: {anomaly.Category}" : $"Spending Anomaly: {anomaly.Category}")
                        : (anomaly.IsSingleLargeExpense ? $"Yüksek Harcama: {anomaly.Category}" : $"Harcama Anomalisi: {anomaly.Category}"),
                    anomaly.Reason,
                    IsEnglish ? "View Insights" : "İçgörüleri Gör",
                    "alert:open-insights",
                    "reports",
                    nowLocal,
                    states));
            }

            foreach (var sub in smartReport.DiscoveredSubscriptions.Take(2))
            {
                alerts.Add(CreateAlert(
                    $"sub:{sub.NormalizedKey}",
                    AlertCategory.DiscoveredSubscription,
                    AlertSeverity.Info,
                    IsEnglish ? $"Hidden Subscription: {sub.Description}" : $"Gizli Abonelik: {sub.Description}",
                    IsEnglish
                        ? $"Repeats ~every {sub.AverageIntervalDays} days ({sub.AverageAmount.ToString("C2", Tr)}); can be converted to a Recurring Plan."
                        : $"Her ~{sub.AverageIntervalDays} günde {sub.AverageAmount.ToString("C2", Tr)} tutarında tekrarlıyor; Düzenli Planlar'a eklenebilir.",
                    IsEnglish ? "Convert Plan" : "Plana Dönüştür",
                    "alert:open-insights",
                    "overview",
                    nowLocal,
                    states));
            }
        }

        // 7. Upcoming or overdue loan installments & personal debts within 5 days
        var loanStore = new LoanAndDebtStore(_database, _workspaceId);
        foreach (var loanItem in loanStore.LoadLoansWithSchedules(includeClosed: false))
        {
            if (loanItem.Summary.NextDueDate is not { } nextDue || loanItem.Summary.NextInstallmentAmount <= 0m)
                continue;

            var daysLeft = (nextDue.Date - today).Days;
            if (daysLeft <= 5)
            {
                var severity = daysLeft <= 1 ? AlertSeverity.Critical : AlertSeverity.Warning;
                var timing = IsEnglish
                    ? (daysLeft < 0
                        ? $"{Math.Abs(daysLeft)} day(s) overdue"
                        : daysLeft == 0 ? "Due TODAY" : $"{daysLeft} day(s) left ({nextDue:MM/dd})")
                    : (daysLeft < 0
                        ? $"{Math.Abs(daysLeft)} gün gecikti"
                        : daysLeft == 0 ? "Vade BUGÜN" : $"{daysLeft} gün kaldı ({nextDue:dd.MM})");
                alerts.Add(CreateAlert(
                    $"loan-due:{loanItem.Loan.Id}:{nextDue:yyyyMMdd}",
                    AlertCategory.LoanDue,
                    severity,
                    IsEnglish ? $"Loan Installment: {loanItem.Loan.Name}" : $"Kredi Taksiti: {loanItem.Loan.Name}",
                    $"{loanItem.Summary.NextInstallmentAmount:N2} {loanItem.Loan.CurrencyCode} · {timing}.",
                    IsEnglish ? "Go to Loans" : "Kredilere Git",
                    "alert:open-loans",
                    "loans",
                    nowLocal,
                    states));
            }
        }

        foreach (var debt in loanStore.LoadDebts(includeSettled: false))
        {
            if (!debt.DueDate.HasValue || debt.RemainingAmount <= 0m)
                continue;

            var daysLeft = (debt.DueDate.Value.Date - today).Days;
            if (daysLeft <= 5)
            {
                var severity = daysLeft <= 0 ? AlertSeverity.Critical : AlertSeverity.Warning;
                var label = IsEnglish
                    ? (debt.Direction == PersonalDebtDirection.Receivable ? "Receivable Due" : "Payable Due")
                    : (debt.Direction == PersonalDebtDirection.Receivable ? "Alacak Vadesi" : "Borç Vadesi");
                var timing = IsEnglish
                    ? (daysLeft < 0
                        ? $"{Math.Abs(daysLeft)} day(s) overdue"
                        : daysLeft == 0 ? "Due TODAY" : $"{daysLeft} day(s) left ({debt.DueDate.Value:MM/dd})")
                    : (daysLeft < 0
                        ? $"{Math.Abs(daysLeft)} gün gecikti"
                        : daysLeft == 0 ? "Vade BUGÜN" : $"{daysLeft} gün kaldı ({debt.DueDate.Value:dd.MM})");
                alerts.Add(CreateAlert(
                    $"debt-due:{debt.Id}:{debt.DueDate.Value:yyyyMMdd}",
                    AlertCategory.DebtDue,
                    severity,
                    $"{label}: {debt.Counterparty}",
                    $"{debt.RemainingAmount:N2} {debt.CurrencyCode} · {timing}.",
                    IsEnglish ? "Open Ledger" : "Defteri Aç",
                    "alert:open-loans",
                    "loans",
                    nowLocal,
                    states));
            }
        }

        return alerts
            .Where(a => includeSnoozed || a.SnoozedUntilLocal is null || a.SnoozedUntilLocal.Value <= nowLocal)
            .OrderBy(a => a.IsRead)
            .ThenByDescending(a => a.Severity)
            .ThenBy(a => a.Category)
            .ToList();
    }

    internal void MarkAsRead(string alertKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alertKey);
        SaveAlertState(alertKey.Trim(), isRead: true, snoozedUntilLocal: null);
    }

    internal void MarkAllAsRead(IEnumerable<string> alertKeys)
    {
        ArgumentNullException.ThrowIfNull(alertKeys);
        var keys = alertKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0 || !File.Exists(_database.PathName)) return;

        EnsureWorkspaceExists();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            foreach (var key in keys)
            {
                UpsertState(connection, transaction, key, isRead: true, snoozedUntilLocal: null, now);
            }
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal void SnoozeAlert(string alertKey, TimeSpan duration, DateTime? referenceLocal = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alertKey);
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        var until = (referenceLocal ?? DateTime.Now).Add(duration);
        SaveAlertState(alertKey.Trim(), isRead: true, snoozedUntilLocal: until);
    }

    private DateTime? FindLatestBackupTimestampLocal()
    {
        DateTime? latestDb = _backupService.ListBackups(maxCount: 1, verifyIntegrity: false)
            .FirstOrDefault()?.CreatedAtLocal;

        DateTime? latestPftbak = null;
        if (Directory.Exists(_backupService.BackupDirectory))
        {
            latestPftbak = new DirectoryInfo(_backupService.BackupDirectory)
                .GetFiles("*.pftbak", SearchOption.TopDirectoryOnly)
                .OrderByDescending(f => f.LastWriteTime)
                .FirstOrDefault()?.LastWriteTime;
        }

        if (latestDb is null) return latestPftbak;
        if (latestPftbak is null) return latestDb;
        return latestDb >= latestPftbak ? latestDb : latestPftbak;
    }

    private static ProactiveAlert CreateAlert(
        string key,
        AlertCategory category,
        AlertSeverity severity,
        string title,
        string message,
        string actionLabel,
        string actionKey,
        string targetPage,
        DateTime nowLocal,
        Dictionary<string, (bool IsRead, DateTime? SnoozedUntil)> states)
    {
        var hasState = states.TryGetValue(key, out var state);
        return new ProactiveAlert(
            key,
            category,
            severity,
            title,
            message,
            actionLabel,
            actionKey,
            targetPage,
            nowLocal,
            hasState && state.IsRead,
            hasState ? state.SnoozedUntil : null);
    }

    private Dictionary<string, (bool IsRead, DateTime? SnoozedUntil)> LoadAlertStates()
    {
        var result = new Dictionary<string, (bool, DateTime?)>(StringComparer.Ordinal);
        if (!File.Exists(_database.PathName))
            return result;

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "AlertStates"))
            return result;

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT AlertKey, IsRead, SnoozedUntil FROM AlertStates WHERE WorkspaceId = $workspace;";
        command.Parameters.AddWithValue("$workspace", _workspaceId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var key = reader.GetString(0);
            var isRead = reader.GetInt32(1) != 0;
            DateTime? snoozed = reader.IsDBNull(2)
                ? null
                : DateTime.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            result[key] = (isRead, snoozed);
        }

        return result;
    }

    private void SaveAlertState(string alertKey, bool isRead, DateTime? snoozedUntilLocal)
    {
        if (!File.Exists(_database.PathName)) return;
        EnsureWorkspaceExists();

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            EnsureTableExists(connection, transaction);
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            UpsertState(connection, transaction, alertKey, isRead, snoozedUntilLocal, now);
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private void UpsertState(SqliteConnection connection, SqliteTransaction transaction, string alertKey, bool isRead, DateTime? snoozedUntilLocal, string nowUtc)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO AlertStates (WorkspaceId, AlertKey, IsRead, SnoozedUntil, UpdatedAt)
            VALUES ($workspace, $key, $isRead, $snooze, $now)
            ON CONFLICT(WorkspaceId, AlertKey) DO UPDATE SET
                IsRead = excluded.IsRead,
                SnoozedUntil = excluded.SnoozedUntil,
                UpdatedAt = excluded.UpdatedAt;
            """;
        cmd.Parameters.AddWithValue("$workspace", _workspaceId);
        cmd.Parameters.AddWithValue("$key", alertKey);
        cmd.Parameters.AddWithValue("$isRead", isRead ? 1 : 0);
        cmd.Parameters.AddWithValue("$snooze", snoozedUntilLocal.HasValue
            ? snoozedUntilLocal.Value.ToString("O", CultureInfo.InvariantCulture)
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$now", nowUtc);
        cmd.ExecuteNonQuery();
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
            CREATE TABLE IF NOT EXISTS AlertStates (
                WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                AlertKey TEXT NOT NULL,
                IsRead INTEGER NOT NULL DEFAULT 0 CHECK (IsRead IN (0, 1)),
                SnoozedUntil TEXT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (WorkspaceId, AlertKey)
            );
            """;
        command.ExecuteNonQuery();
    }
}
