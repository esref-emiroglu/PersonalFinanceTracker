namespace PersonalFinanceTracker.Core;

internal sealed record CreditCardBillingCycle(
    DateTime PreviousStatementDate,
    DateTime LastStatementDate,
    DateTime ClosedDueDate,
    DateTime NextStatementDate,
    DateTime NextDueDate);

internal sealed record CreditCardStatementSummary(
    int AccountId,
    string AccountName,
    string CurrencyCode,
    int StatementDay,
    int DueDay,
    CreditCardBillingCycle Cycle,
    decimal CreditLimit,
    decimal TotalDebt,
    decimal ClosedStatementDebt,
    decimal CurrentPeriodDebt,
    decimal FutureInstallmentDebt,
    decimal AvailableCredit,
    decimal UtilizationPercent,
    IReadOnlyList<InstallmentScheduleItem> UpcomingInstallments);

internal sealed class CreditCardStatementService
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;

    internal CreditCardStatementService(FinanceDatabase database, int workspaceId)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
    }

    internal static DateTime ComputeDueDate(DateTime statementDate, int dueDay)
    {
        var day = Math.Clamp(dueDay, 1, 28);
        var targetMonth = day > statementDate.Day
            ? new DateTime(statementDate.Year, statementDate.Month, 1)
            : new DateTime(statementDate.Year, statementDate.Month, 1).AddMonths(1);
        return new DateTime(targetMonth.Year, targetMonth.Month, day);
    }

    internal static DateTime ComputeFirstStatementDate(DateTime purchaseDate, int statementDay)
    {
        var day = Math.Clamp(statementDay, 1, 28);
        var monthStart = purchaseDate.Day <= day
            ? new DateTime(purchaseDate.Year, purchaseDate.Month, 1)
            : new DateTime(purchaseDate.Year, purchaseDate.Month, 1).AddMonths(1);
        return new DateTime(monthStart.Year, monthStart.Month, day);
    }

    internal static CreditCardBillingCycle ComputeBillingCycle(DateTime referenceDate, int statementDay, int dueDay)
    {
        var day = Math.Clamp(statementDay, 1, 28);
        var today = referenceDate.Date;
        var currentMonthStatement = new DateTime(today.Year, today.Month, day);

        var lastStatementDate = today >= currentMonthStatement
            ? currentMonthStatement
            : currentMonthStatement.AddMonths(-1);
        var prevStatementDate = lastStatementDate.AddMonths(-1);
        var nextStatementDate = lastStatementDate.AddMonths(1);

        return new CreditCardBillingCycle(
            prevStatementDate,
            lastStatementDate,
            ComputeDueDate(lastStatementDate, dueDay),
            nextStatementDate,
            ComputeDueDate(nextStatementDate, dueDay));
    }

    internal CreditCardStatementSummary BuildSummary(
        FinancialAccount card,
        IReadOnlyList<FinanceTransaction> transactions,
        IReadOnlyList<AccountMovement> movements,
        IReadOnlyList<InstallmentScheduleItem> unpaidInstallments,
        DateTime referenceDate)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(transactions);
        ArgumentNullException.ThrowIfNull(movements);
        ArgumentNullException.ThrowIfNull(unpaidInstallments);

        var cycle = ComputeBillingCycle(referenceDate, card.StatementDay, card.DueDay);
        var cardInstallments = unpaidInstallments
            .Where(i => i.AccountId == card.Id && i.Status is InstallmentStatus.Scheduled or InstallmentStatus.Billed)
            .OrderBy(i => i.StatementDate)
            .ThenBy(i => i.InstallmentNumber)
            .ToList();

        var totalUnpaidInstallments = cardInstallments.Sum(i => i.Amount);
        var closedInstallments = cardInstallments
            .Where(i => i.StatementDate.Date <= cycle.LastStatementDate.Date)
            .Sum(i => i.Amount);
        var currentPeriodInstallments = cardInstallments
            .Where(i => i.StatementDate.Date > cycle.LastStatementDate.Date && i.StatementDate.Date <= cycle.NextStatementDate.Date)
            .Sum(i => i.Amount);
        var futureInstallments = cardInstallments
            .Where(i => i.StatementDate.Date > cycle.NextStatementDate.Date)
            .Sum(i => i.Amount);

        var totalDebt = card.Debt;
        var nonInstallmentDebt = Math.Max(0m, totalDebt - totalUnpaidInstallments);
        var currentPeriodRegularRaw = Math.Max(0m, transactions
            .Where(t => t.AccountId == card.Id && t.Date.Date > cycle.LastStatementDate.Date && t.Date.Date <= referenceDate.Date)
            .Sum(t => t.Type == "Gider" ? t.Amount : -t.Amount));
        var currentPeriodRegular = Math.Min(nonInstallmentDebt, currentPeriodRegularRaw);
        var closedRegularDebt = Math.Max(0m, nonInstallmentDebt - currentPeriodRegular);

        var closedStatementDebt = closedInstallments + closedRegularDebt;
        var currentPeriodDebt = currentPeriodInstallments + currentPeriodRegular;
        var futureInstallmentDebt = futureInstallments;

        var utilization = card.CreditLimit > 0m ? Math.Round((totalDebt / card.CreditLimit) * 100m, 1) : 0m;

        return new CreditCardStatementSummary(
            card.Id,
            card.Name,
            card.CurrencyCode,
            card.StatementDay,
            card.DueDay,
            cycle,
            card.CreditLimit,
            totalDebt,
            closedStatementDebt,
            currentPeriodDebt,
            futureInstallmentDebt,
            card.AvailableCredit,
            utilization,
            cardInstallments);
    }

    internal IReadOnlyList<CreditCardStatementSummary> BuildAllCardSummaries(DateTime referenceDate)
    {
        if (!_database.SupportsAccountsSchema())
            return [];

        var accounts = new FinancialAccountStore(_database, _workspaceId).Load(includeArchived: false, type: FinancialAccountType.CreditCard);
        if (accounts.Count == 0)
            return [];

        var transactions = new ReadOnlyFinanceStore(_database, _workspaceId).Load().Transactions;
        var movements = _database.SupportsAccountMovementsSchema()
            ? new AccountMovementStore(_database, _workspaceId).Load(includeCancelled: false)
            : [];
        var schedule = new InstallmentPlanStore(_database, _workspaceId).LoadSchedule(includePaid: false, includeCancelled: false);

        return accounts
            .Select(card => BuildSummary(card, transactions, movements, schedule, referenceDate))
            .ToList();
    }

    internal int CreateInstallmentPurchase(InstallmentPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var accounts = new FinancialAccountStore(_database, _workspaceId).Load(includeArchived: false);
        var card = accounts.FirstOrDefault(a => a.Id == input.AccountId);
        if (card is null)
            throw new InvalidOperationException("Seçilen kredi kartı hesabı bulunamadı.");

        return new InstallmentPlanStore(_database, _workspaceId).CreatePlan(input, card);
    }

    internal int PayStatement(int cardAccountId, int sourceAccountId, decimal amount, DateTime paymentDate, string? description = null)
    {
        var accounts = new FinancialAccountStore(_database, _workspaceId).Load(includeArchived: false);
        var card = accounts.FirstOrDefault(a => a.Id == cardAccountId)
            ?? throw new InvalidOperationException("Hedef kredi kartı bulunamadı.");

        var label = string.IsNullOrWhiteSpace(description)
            ? $"{card.Name} ekstre ödemesi"
            : description.Trim();

        var movementStore = new AccountMovementStore(_database, _workspaceId);
        var movementId = movementStore.Create(new AccountMovementInput(
            AccountMovementType.CreditCardPayment,
            sourceAccountId,
            cardAccountId,
            amount,
            card.CurrencyCode,
            paymentDate.Date,
            label,
            Guid.NewGuid().ToString("D")));

        new InstallmentPlanStore(_database, _workspaceId)
            .MarkInstallmentsPaid(cardAccountId, amount, paymentDate.Date, movementId);

        return movementId;
    }
}
