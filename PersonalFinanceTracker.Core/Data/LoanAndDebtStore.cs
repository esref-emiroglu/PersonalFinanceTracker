using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed record DebtExposureSummary(
    Dictionary<string, decimal> ActiveLoanRemaining,
    Dictionary<string, decimal> OpenReceivables,
    Dictionary<string, decimal> OpenPayables);

internal enum PersonalDebtDirection
{
    Receivable = 0, // Alacaklıyım
    Payable = 1     // Borçluyum
}

internal sealed record LoanRecord(
    int Id,
    int WorkspaceId,
    string Name,
    string LenderName,
    string LoanType,
    string CurrencyCode,
    decimal OriginalPrincipal,
    decimal InterestRatePercent,
    InterestRatePeriod RatePeriod,
    int TermMonths,
    DateTime StartDate,
    DateTime FirstPaymentDate,
    int PaidInstallments,
    decimal ExtraPrincipalPaid,
    int? LinkedAccountId,
    bool IsClosed,
    string Notes,
    DateTime CreatedAtUtc);

internal sealed record LoanInput(
    string Name,
    string LenderName,
    string LoanType,
    string CurrencyCode,
    decimal OriginalPrincipal,
    decimal InterestRatePercent,
    InterestRatePeriod RatePeriod,
    int TermMonths,
    DateTime StartDate,
    DateTime FirstPaymentDate,
    int PaidInstallments = 0,
    int? LinkedAccountId = null,
    string Notes = "");

internal sealed record LoanWithSchedule(
    LoanRecord Loan,
    LoanScheduleSummary Summary);

internal sealed record UpcomingLoanPaymentItem(
    int LoanId,
    string LoanName,
    string LenderName,
    string LoanType,
    string CurrencyCode,
    int InstallmentNumber,
    DateTime DueDate,
    decimal InstallmentAmount,
    decimal PrincipalComponent,
    decimal InterestComponent,
    int? LinkedAccountId);

internal sealed record PersonalDebtRecord(
    int Id,
    int WorkspaceId,
    PersonalDebtDirection Direction,
    string Counterparty,
    string Description,
    string CurrencyCode,
    decimal TotalAmount,
    decimal SettledAmount,
    DateTime CreatedDate,
    DateTime? DueDate,
    int? LinkedAccountId,
    bool IsSettled,
    string Notes,
    DateTime CreatedAtUtc)
{
    internal decimal RemainingAmount =>
        Math.Max(0m, Math.Round(TotalAmount - SettledAmount, 2, MidpointRounding.AwayFromZero));

    internal string DirectionLabel =>
        Direction == PersonalDebtDirection.Receivable ? "Alacak" : "Borç";
}

internal sealed record PersonalDebtInput(
    PersonalDebtDirection Direction,
    string Counterparty,
    string Description,
    string CurrencyCode,
    decimal TotalAmount,
    DateTime CreatedDate,
    DateTime? DueDate = null,
    int? LinkedAccountId = null,
    string Notes = "");

internal sealed record PersonalDebtPaymentRecord(
    int Id,
    int WorkspaceId,
    int DebtId,
    DateTime PaymentDate,
    decimal Amount,
    int? AccountId,
    int? CreatedTransactionId,
    string Notes,
    DateTime CreatedAtUtc);

/// <summary>
/// Persists loans and personal debts/receivables in lazy sidecar tables (Loans, PersonalDebts, PersonalDebtPayments)
/// without modifying PRAGMA user_version.
/// </summary>
internal sealed class LoanAndDebtStore
{
    private readonly FinanceDatabase _database;
    private readonly int _workspaceId;
    private readonly LoanAmortizationService _amortizationService;

    internal LoanAndDebtStore(
        FinanceDatabase database,
        int workspaceId,
        LoanAmortizationService? amortizationService = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (workspaceId <= 0) throw new ArgumentOutOfRangeException(nameof(workspaceId));
        _workspaceId = workspaceId;
        _amortizationService = amortizationService ?? new LoanAmortizationService();
    }

    internal IReadOnlyList<LoanRecord> LoadLoans(bool includeClosed = true)
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "Loans"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = includeClosed
            ? """
              SELECT Id, WorkspaceId, Name, LenderName, LoanType, CurrencyCode, OriginalPrincipal,
                     InterestRatePercent, RatePeriod, TermMonths, StartDate, FirstPaymentDate,
                     PaidInstallments, ExtraPrincipalPaid, LinkedAccountId, IsClosed, Notes, CreatedAtUtc
              FROM Loans
              WHERE WorkspaceId = $workspaceId
              ORDER BY IsClosed ASC, FirstPaymentDate ASC, Id DESC;
              """
            : """
              SELECT Id, WorkspaceId, Name, LenderName, LoanType, CurrencyCode, OriginalPrincipal,
                     InterestRatePercent, RatePeriod, TermMonths, StartDate, FirstPaymentDate,
                     PaidInstallments, ExtraPrincipalPaid, LinkedAccountId, IsClosed, Notes, CreatedAtUtc
              FROM Loans
              WHERE WorkspaceId = $workspaceId AND IsClosed = 0
              ORDER BY FirstPaymentDate ASC, Id DESC;
              """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var list = new List<LoanRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadLoan(reader));
        return list;
    }

    internal IReadOnlyList<LoanWithSchedule> LoadLoansWithSchedules(bool includeClosed = true)
    {
        var loans = LoadLoans(includeClosed);
        var result = new List<LoanWithSchedule>(loans.Count);
        foreach (var loan in loans)
        {
            var summary = BuildLoanSummary(loan);
            result.Add(new LoanWithSchedule(loan, summary));
        }
        return result;
    }

    internal LoanScheduleSummary BuildLoanSummary(LoanRecord loan)
    {
        ArgumentNullException.ThrowIfNull(loan);
        var summary = _amortizationService.BuildSchedule(
            loan.OriginalPrincipal,
            loan.InterestRatePercent,
            loan.RatePeriod,
            loan.TermMonths,
            loan.FirstPaymentDate,
            loan.PaidInstallments,
            loan.ExtraPrincipalPaid);

        if (!loan.IsClosed)
            return summary;

        return summary with
        {
            RemainingPrincipal = 0m,
            RemainingInstallments = 0,
            NextDueDate = null,
            NextInstallmentAmount = 0m
        };
    }

    internal int CreateLoan(LoanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateLoanInput(input);
        EnsureWorkspaceExists();
        ValidateLinkedAccount(input.LinkedAccountId);
        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        EnsureTables(connection);

        var normalizedCurrency = NormalizeCurrency(input.CurrencyCode);
        var normalizedType = string.IsNullOrWhiteSpace(input.LoanType) ? LoanTypes.Need : input.LoanType.Trim();
        var summary = _amortizationService.BuildSchedule(
            input.OriginalPrincipal,
            input.InterestRatePercent,
            input.RatePeriod,
            input.TermMonths,
            input.FirstPaymentDate.Date,
            input.PaidInstallments,
            0m);
        var isClosed = summary.RemainingPrincipal <= 0m || input.PaidInstallments >= input.TermMonths;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Loans
            (WorkspaceId, Name, LenderName, LoanType, CurrencyCode, OriginalPrincipal,
             InterestRatePercent, RatePeriod, TermMonths, StartDate, FirstPaymentDate,
             PaidInstallments, ExtraPrincipalPaid, LinkedAccountId, IsClosed, Notes, CreatedAtUtc)
            VALUES
            ($workspaceId, $name, $lender, $type, $currency, $principal,
             $rate, $period, $term, $startDate, $firstPayDate,
             $paidInstallments, '0.00', $accountId, $isClosed, $notes, $createdUtc);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$name", input.Name.Trim());
        cmd.Parameters.AddWithValue("$lender", input.LenderName.Trim());
        cmd.Parameters.AddWithValue("$type", normalizedType);
        cmd.Parameters.AddWithValue("$currency", normalizedCurrency);
        cmd.Parameters.AddWithValue("$principal", Math.Round(input.OriginalPrincipal, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$rate", Math.Round(input.InterestRatePercent, 4, MidpointRounding.AwayFromZero).ToString("0.0000", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$period", (int)input.RatePeriod);
        cmd.Parameters.AddWithValue("$term", input.TermMonths);
        cmd.Parameters.AddWithValue("$startDate", input.StartDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$firstPayDate", input.FirstPaymentDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$paidInstallments", input.PaidInstallments);
        cmd.Parameters.AddWithValue("$accountId", (object?)input.LinkedAccountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$isClosed", isClosed ? 1 : 0);
        cmd.Parameters.AddWithValue("$notes", input.Notes?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$createdUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal LoanScheduleSummary RecordNextInstallmentPayment(int loanId, int? accountId, DateTime paymentDate)
    {
        var loan = LoadLoanById(loanId) ?? throw new InvalidOperationException("Kredi kaydı bulunamadı.");
        if (loan.IsClosed)
            throw new InvalidOperationException("Bu kredi zaten kapatılmış.");

        var currentSummary = BuildLoanSummary(loan);
        var nextRow = currentSummary.Rows.FirstOrDefault(r => !r.IsPaid)
            ?? throw new InvalidOperationException("Ödenecek bekleyen kredi taksiti bulunmuyor.");

        var effectiveAccountId = accountId ?? loan.LinkedAccountId;
        ValidateLinkedAccount(effectiveAccountId);

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        var newPaidCount = Math.Min(loan.TermMonths, loan.PaidInstallments + 1);
        var newClosed = nextRow.RemainingPrincipal <= 0.01m || newPaidCount >= loan.TermMonths;

        using var connection = _database.OpenReadWrite();
        EnsureTables(connection);
        using var dbTx = connection.BeginTransaction(deferred: false);
        try
        {
            using (var upd = connection.CreateCommand())
            {
                upd.Transaction = dbTx;
                upd.CommandText = """
                    UPDATE Loans
                    SET PaidInstallments = $paid, IsClosed = $closed
                    WHERE Id = $id AND WorkspaceId = $workspaceId;
                    """;
                upd.Parameters.AddWithValue("$paid", newPaidCount);
                upd.Parameters.AddWithValue("$closed", newClosed ? 1 : 0);
                upd.Parameters.AddWithValue("$id", loanId);
                upd.Parameters.AddWithValue("$workspaceId", _workspaceId);
                upd.ExecuteNonQuery();
            }

            if (effectiveAccountId.HasValue)
            {
                InsertLinkedTransaction(
                    connection,
                    dbTx,
                    "Gider",
                    $"{loan.Name} ({nextRow.InstallmentNumber}/{loan.TermMonths} Taksit)",
                    nextRow.InstallmentAmount,
                    "Kredi Ödemesi",
                    paymentDate.Date,
                    effectiveAccountId);
            }

            dbTx.Commit();
        }
        catch
        {
            try { dbTx.Rollback(); } catch (SqliteException) { }
            throw;
        }

        var updated = LoadLoanById(loanId)!;
        return BuildLoanSummary(updated);
    }

    internal LoanScheduleSummary ApplyEarlyPayoff(int loanId, decimal payoffAmount, int? accountId, DateTime paymentDate)
    {
        if (payoffAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(payoffAmount), "Erken ödeme tutarı sıfırdan büyük olmalıdır.");

        var loan = LoadLoanById(loanId) ?? throw new InvalidOperationException("Kredi kaydı bulunamadı.");
        if (loan.IsClosed)
            throw new InvalidOperationException("Bu kredi zaten kapatılmış.");

        var summary = BuildLoanSummary(loan);
        if (summary.RemainingPrincipal <= 0m)
            throw new InvalidOperationException("Kredinin kalan anaparası bulunmuyor.");

        var applied = Math.Min(summary.RemainingPrincipal, Math.Round(payoffAmount, 2, MidpointRounding.AwayFromZero));
        var effectiveAccountId = accountId ?? loan.LinkedAccountId;
        ValidateLinkedAccount(effectiveAccountId);

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        var totalExtra = Math.Round(loan.ExtraPrincipalPaid + applied, 2, MidpointRounding.AwayFromZero);
        var isFull = Math.Round(summary.RemainingPrincipal - applied, 2, MidpointRounding.AwayFromZero) <= 0.01m;

        using var connection = _database.OpenReadWrite();
        EnsureTables(connection);
        using var dbTx = connection.BeginTransaction(deferred: false);
        try
        {
            using (var upd = connection.CreateCommand())
            {
                upd.Transaction = dbTx;
                upd.CommandText = """
                    UPDATE Loans
                    SET ExtraPrincipalPaid = $extra, IsClosed = $closed
                    WHERE Id = $id AND WorkspaceId = $workspaceId;
                    """;
                upd.Parameters.AddWithValue("$extra", totalExtra.ToString("0.00", CultureInfo.InvariantCulture));
                upd.Parameters.AddWithValue("$closed", isFull ? 1 : 0);
                upd.Parameters.AddWithValue("$id", loanId);
                upd.Parameters.AddWithValue("$workspaceId", _workspaceId);
                upd.ExecuteNonQuery();
            }

            if (effectiveAccountId.HasValue)
            {
                InsertLinkedTransaction(
                    connection,
                    dbTx,
                    "Gider",
                    $"{loan.Name} Erken Anapara Ödemesi",
                    applied,
                    "Kredi Ödemesi",
                    paymentDate.Date,
                    effectiveAccountId);
            }

            dbTx.Commit();
        }
        catch
        {
            try { dbTx.Rollback(); } catch (SqliteException) { }
            throw;
        }

        return BuildLoanSummary(LoadLoanById(loanId)!);
    }

    internal void DeleteLoan(int loanId)
    {
        if (loanId <= 0) throw new ArgumentOutOfRangeException(nameof(loanId));
        if (!File.Exists(_database.PathName)) return;
        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        if (!TableExists(connection, "Loans")) return;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Loans WHERE Id = $id AND WorkspaceId = $workspaceId;";
        cmd.Parameters.AddWithValue("$id", loanId);
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.ExecuteNonQuery();
    }

    internal IReadOnlyList<PersonalDebtRecord> LoadDebts(bool includeSettled = true)
    {
        if (!File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "PersonalDebts"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = includeSettled
            ? """
              SELECT Id, WorkspaceId, Direction, Counterparty, Description, CurrencyCode,
                     TotalAmount, SettledAmount, CreatedDate, DueDate, LinkedAccountId,
                     IsSettled, Notes, CreatedAtUtc
              FROM PersonalDebts
              WHERE WorkspaceId = $workspaceId
              ORDER BY IsSettled ASC, COALESCE(DueDate, '9999-12-31') ASC, Id DESC;
              """
            : """
              SELECT Id, WorkspaceId, Direction, Counterparty, Description, CurrencyCode,
                     TotalAmount, SettledAmount, CreatedDate, DueDate, LinkedAccountId,
                     IsSettled, Notes, CreatedAtUtc
              FROM PersonalDebts
              WHERE WorkspaceId = $workspaceId AND IsSettled = 0
              ORDER BY COALESCE(DueDate, '9999-12-31') ASC, Id DESC;
              """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);

        var items = new List<PersonalDebtRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            items.Add(ReadDebt(reader));
        return items;
    }

    internal IReadOnlyList<PersonalDebtPaymentRecord> LoadDebtPayments(int debtId)
    {
        if (debtId <= 0 || !File.Exists(_database.PathName))
            return [];

        using var connection = _database.OpenReadOnly();
        if (!TableExists(connection, "PersonalDebtPayments"))
            return [];

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, WorkspaceId, DebtId, PaymentDate, Amount, AccountId, CreatedTransactionId, Notes, CreatedAtUtc
            FROM PersonalDebtPayments
            WHERE WorkspaceId = $workspaceId AND DebtId = $debtId
            ORDER BY PaymentDate DESC, Id DESC;
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$debtId", debtId);

        var items = new List<PersonalDebtPaymentRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new PersonalDebtPaymentRecord(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                DateTime.ParseExact(reader.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.GetString(7),
                DateTime.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }
        return items;
    }

    internal int CreateDebt(PersonalDebtInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Counterparty))
            throw new ArgumentException("Kişi veya kurum adı boş olamaz.", nameof(input));
        if (input.TotalAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Tutar sıfırdan büyük olmalıdır.");

        EnsureWorkspaceExists();
        ValidateLinkedAccount(input.LinkedAccountId);
        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        EnsureTables(connection);

        var normalizedCurrency = NormalizeCurrency(input.CurrencyCode);
        var description = string.IsNullOrWhiteSpace(input.Description)
            ? (input.Direction == PersonalDebtDirection.Receivable ? $"{input.Counterparty.Trim()} Alacağı" : $"{input.Counterparty.Trim()} Borcu")
            : input.Description.Trim();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO PersonalDebts
            (WorkspaceId, Direction, Counterparty, Description, CurrencyCode, TotalAmount,
             SettledAmount, CreatedDate, DueDate, LinkedAccountId, IsSettled, Notes, CreatedAtUtc)
            VALUES
            ($workspaceId, $direction, $counterparty, $description, $currency, $total,
             '0.00', $createdDate, $dueDate, $accountId, 0, $notes, $createdUtc);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        cmd.Parameters.AddWithValue("$direction", (int)input.Direction);
        cmd.Parameters.AddWithValue("$counterparty", input.Counterparty.Trim());
        cmd.Parameters.AddWithValue("$description", description);
        cmd.Parameters.AddWithValue("$currency", normalizedCurrency);
        cmd.Parameters.AddWithValue("$total", Math.Round(input.TotalAmount, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$createdDate", input.CreatedDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$dueDate", input.DueDate.HasValue ? input.DueDate.Value.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : DBNull.Value);
        cmd.Parameters.AddWithValue("$accountId", (object?)input.LinkedAccountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", input.Notes?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$createdUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal PersonalDebtRecord RecordDebtSettlement(
        int debtId,
        decimal amount,
        DateTime paymentDate,
        int? accountId = null,
        string? notes = null)
    {
        if (amount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(amount), "Tahsilat/ödeme tutarı sıfırdan büyük olmalıdır.");

        var debt = LoadDebtById(debtId) ?? throw new InvalidOperationException("Borç/alacak kaydı bulunamadı.");
        if (debt.IsSettled || debt.RemainingAmount <= 0m)
            throw new InvalidOperationException("Bu borç/alacak kaydı zaten tamamen kapatılmış.");

        var roundedAmount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (roundedAmount > debt.RemainingAmount)
            throw new InvalidOperationException($"Girilen tutar kalan bakiyeyi ({debt.RemainingAmount:N2}) aşamaz.");

        var effectiveAccountId = accountId ?? debt.LinkedAccountId;
        ValidateLinkedAccount(effectiveAccountId);

        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        var newSettled = Math.Round(debt.SettledAmount + roundedAmount, 2, MidpointRounding.AwayFromZero);
        var isFullySettled = newSettled >= debt.TotalAmount || Math.Round(debt.TotalAmount - newSettled, 2, MidpointRounding.AwayFromZero) <= 0.01m;
        if (isFullySettled)
            newSettled = debt.TotalAmount;

        using var connection = _database.OpenReadWrite();
        EnsureTables(connection);
        using var dbTx = connection.BeginTransaction(deferred: false);
        try
        {
            using (var upd = connection.CreateCommand())
            {
                upd.Transaction = dbTx;
                upd.CommandText = """
                    UPDATE PersonalDebts
                    SET SettledAmount = $settled, IsSettled = $isSettled
                    WHERE Id = $id AND WorkspaceId = $workspaceId;
                    """;
                upd.Parameters.AddWithValue("$settled", newSettled.ToString("0.00", CultureInfo.InvariantCulture));
                upd.Parameters.AddWithValue("$isSettled", isFullySettled ? 1 : 0);
                upd.Parameters.AddWithValue("$id", debtId);
                upd.Parameters.AddWithValue("$workspaceId", _workspaceId);
                upd.ExecuteNonQuery();
            }

            int? createdTxId = null;
            if (effectiveAccountId.HasValue)
            {
                var txType = debt.Direction == PersonalDebtDirection.Receivable ? "Gelir" : "Gider";
                var txCat = debt.Direction == PersonalDebtDirection.Receivable ? "Alacak Tahsilatı" : "Borç Ödemesi";
                var txDesc = debt.Direction == PersonalDebtDirection.Receivable
                    ? $"{debt.Counterparty} — Alacak Tahsilatı ({debt.Description})"
                    : $"{debt.Counterparty} — Borç Ödemesi ({debt.Description})";
                createdTxId = InsertLinkedTransaction(
                    connection,
                    dbTx,
                    txType,
                    txDesc,
                    roundedAmount,
                    txCat,
                    paymentDate.Date,
                    effectiveAccountId);
            }

            using (var insPay = connection.CreateCommand())
            {
                insPay.Transaction = dbTx;
                insPay.CommandText = """
                    INSERT INTO PersonalDebtPayments
                    (WorkspaceId, DebtId, PaymentDate, Amount, AccountId, CreatedTransactionId, Notes, CreatedAtUtc)
                    VALUES
                    ($workspaceId, $debtId, $date, $amount, $accountId, $txId, $notes, $createdUtc);
                    """;
                insPay.Parameters.AddWithValue("$workspaceId", _workspaceId);
                insPay.Parameters.AddWithValue("$debtId", debtId);
                insPay.Parameters.AddWithValue("$date", paymentDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                insPay.Parameters.AddWithValue("$amount", roundedAmount.ToString("0.00", CultureInfo.InvariantCulture));
                insPay.Parameters.AddWithValue("$accountId", (object?)effectiveAccountId ?? DBNull.Value);
                insPay.Parameters.AddWithValue("$txId", (object?)createdTxId ?? DBNull.Value);
                insPay.Parameters.AddWithValue("$notes", notes?.Trim() ?? string.Empty);
                insPay.Parameters.AddWithValue("$createdUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                insPay.ExecuteNonQuery();
            }

            dbTx.Commit();
        }
        catch
        {
            try { dbTx.Rollback(); } catch (SqliteException) { }
            throw;
        }

        return LoadDebtById(debtId)!;
    }

    internal void DeleteDebt(int debtId)
    {
        if (debtId <= 0) throw new ArgumentOutOfRangeException(nameof(debtId));
        if (!File.Exists(_database.PathName)) return;
        new TransactionWriteStore(_database, _workspaceId).CreateVerifiedBackupForWrite();

        using var connection = _database.OpenReadWrite();
        using var dbTx = connection.BeginTransaction(deferred: false);
        try
        {
            if (TableExists(connection, "PersonalDebtPayments"))
            {
                using var delPay = connection.CreateCommand();
                delPay.Transaction = dbTx;
                delPay.CommandText = "DELETE FROM PersonalDebtPayments WHERE DebtId = $debtId AND WorkspaceId = $workspaceId;";
                delPay.Parameters.AddWithValue("$debtId", debtId);
                delPay.Parameters.AddWithValue("$workspaceId", _workspaceId);
                delPay.ExecuteNonQuery();
            }

            if (TableExists(connection, "PersonalDebts"))
            {
                using var delDebt = connection.CreateCommand();
                delDebt.Transaction = dbTx;
                delDebt.CommandText = "DELETE FROM PersonalDebts WHERE Id = $id AND WorkspaceId = $workspaceId;";
                delDebt.Parameters.AddWithValue("$id", debtId);
                delDebt.Parameters.AddWithValue("$workspaceId", _workspaceId);
                delDebt.ExecuteNonQuery();
            }

            dbTx.Commit();
        }
        catch
        {
            try { dbTx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal DebtExposureSummary LoadDebtExposureSummary()
    {
        var activeLoanRemaining = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var openReceivables = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var openPayables = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(_database.PathName))
            return new DebtExposureSummary(activeLoanRemaining, openReceivables, openPayables);

        using var connection = _database.OpenReadOnly();
        if (TableExists(connection, "Loans"))
        {
            using var loanCmd = connection.CreateCommand();
            loanCmd.CommandText = """
                SELECT Id, WorkspaceId, Name, LenderName, LoanType, CurrencyCode, OriginalPrincipal,
                       InterestRatePercent, RatePeriod, TermMonths, StartDate, FirstPaymentDate,
                       PaidInstallments, ExtraPrincipalPaid, LinkedAccountId, IsClosed, Notes, CreatedAtUtc
                FROM Loans
                WHERE WorkspaceId = $workspaceId AND IsClosed = 0;
                """;
            loanCmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
            using var reader = loanCmd.ExecuteReader();
            while (reader.Read())
            {
                var loan = ReadLoan(reader);
                var summary = BuildLoanSummary(loan);
                if (summary.RemainingPrincipal > 0m)
                    activeLoanRemaining[loan.CurrencyCode] = activeLoanRemaining.GetValueOrDefault(loan.CurrencyCode) + summary.RemainingPrincipal;
            }
        }

        if (TableExists(connection, "PersonalDebts"))
        {
            using var debtCmd = connection.CreateCommand();
            debtCmd.CommandText = """
                SELECT Direction, CurrencyCode, TotalAmount, SettledAmount
                FROM PersonalDebts
                WHERE WorkspaceId = $workspaceId AND IsSettled = 0;
                """;
            debtCmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
            using var reader = debtCmd.ExecuteReader();
            while (reader.Read())
            {
                var direction = (PersonalDebtDirection)reader.GetInt32(0);
                var currency = reader.GetString(1);
                var total = decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture);
                var settled = decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture);
                var remaining = Math.Max(0m, Math.Round(total - settled, 2, MidpointRounding.AwayFromZero));
                if (remaining <= 0m) continue;

                var target = direction == PersonalDebtDirection.Receivable ? openReceivables : openPayables;
                target[currency] = target.GetValueOrDefault(currency) + remaining;
            }
        }

        return new DebtExposureSummary(activeLoanRemaining, openReceivables, openPayables);
    }

    internal Dictionary<string, decimal> LoadActiveLoanRemainingByCurrency() =>
        LoadDebtExposureSummary().ActiveLoanRemaining;

    internal Dictionary<string, decimal> LoadOpenReceivablesByCurrency() =>
        LoadDebtExposureSummary().OpenReceivables;

    internal Dictionary<string, decimal> LoadOpenPayablesByCurrency() =>
        LoadDebtExposureSummary().OpenPayables;

    internal IReadOnlyList<UpcomingLoanPaymentItem> LoadUpcomingLoanPayments(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        var result = new List<UpcomingLoanPaymentItem>();

        foreach (var item in LoadLoansWithSchedules(includeClosed: false))
        {
            foreach (var row in item.Summary.Rows)
            {
                if (row.IsPaid || row.DueDate.Date < start || row.DueDate.Date > end)
                    continue;

                result.Add(new UpcomingLoanPaymentItem(
                    item.Loan.Id,
                    item.Loan.Name,
                    item.Loan.LenderName,
                    item.Loan.LoanType,
                    item.Loan.CurrencyCode,
                    row.InstallmentNumber,
                    row.DueDate,
                    row.InstallmentAmount,
                    row.PrincipalComponent,
                    row.InterestComponent,
                    item.Loan.LinkedAccountId));
            }
        }

        return result.OrderBy(x => x.DueDate).ThenBy(x => x.LoanId).ToList();
    }

    internal IReadOnlyList<PersonalDebtRecord> LoadUpcomingDebts(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        return LoadDebts(includeSettled: false)
            .Where(d => d.DueDate.HasValue && d.DueDate.Value.Date >= start && d.DueDate.Value.Date <= end && d.RemainingAmount > 0m)
            .OrderBy(d => d.DueDate!.Value)
            .ToList();
    }

    private LoanRecord? LoadLoanById(int id)
        => LoadLoans(includeClosed: true).FirstOrDefault(x => x.Id == id);

    private PersonalDebtRecord? LoadDebtById(int id)
        => LoadDebts(includeSettled: true).FirstOrDefault(x => x.Id == id);

    private int InsertLinkedTransaction(
        SqliteConnection connection,
        SqliteTransaction dbTx,
        string type,
        string description,
        decimal amount,
        string category,
        DateTime date,
        int? accountId)
    {
        var scoped = _database.SupportsWorkspaceSchema();
        var accounts = _database.SupportsAccountsSchema();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = dbTx;
        cmd.CommandText = scoped
            ? accounts
                ? "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId, AccountId) VALUES ($type, $description, $amount, $category, $date, $workspaceId, $accountId); SELECT last_insert_rowid();"
                : "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId) VALUES ($type, $description, $amount, $category, $date, $workspaceId); SELECT last_insert_rowid();"
            : "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate) VALUES ($type, $description, $amount, $category, $date); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$type", type);
        cmd.Parameters.AddWithValue("$description", description);
        cmd.Parameters.AddWithValue("$amount", Math.Round(amount, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$category", category);
        cmd.Parameters.AddWithValue("$date", date.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (scoped) cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        if (accounts) cmd.Parameters.AddWithValue("$accountId", (object?)accountId ?? DBNull.Value);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private void ValidateLoanInput(LoanInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new ArgumentException("Kredi adı boş olamaz.", nameof(input));
        if (string.IsNullOrWhiteSpace(input.LenderName))
            throw new ArgumentException("Banka veya kurum adı boş olamaz.", nameof(input));
        if (input.OriginalPrincipal <= 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Anapara sıfırdan büyük olmalıdır.");
        if (input.InterestRatePercent < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Faiz oranı negatif olamaz.");
        if (input.TermMonths <= 0 || input.TermMonths > 600)
            throw new ArgumentOutOfRangeException(nameof(input), "Vade 1 ile 600 ay arasında olmalıdır.");
        if (input.PaidInstallments < 0 || input.PaidInstallments > input.TermMonths)
            throw new ArgumentOutOfRangeException(nameof(input), "Ödenmiş taksit sayısı vadeyi aşamaz.");
    }

    private void EnsureWorkspaceExists()
    {
        if (!_database.SupportsWorkspaceSchema()) return;
        using var db = _database.OpenReadOnly();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT 1 FROM Workspaces WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", _workspaceId);
        if (command.ExecuteScalar() is null)
            throw new InvalidOperationException("Seçili çalışma alanı bulunamadı.");
    }

    private void ValidateLinkedAccount(int? accountId)
    {
        if (!accountId.HasValue || !_database.SupportsAccountsSchema())
            return;

        using var db = _database.OpenReadOnly();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT IsArchived FROM FinancialAccounts WHERE Id = $id AND WorkspaceId = $workspaceId LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", accountId.Value);
        cmd.Parameters.AddWithValue("$workspaceId", _workspaceId);
        var result = cmd.ExecuteScalar();
        if (result is null)
            throw new InvalidOperationException("Seçilen hesap bu çalışma alanında bulunamadı.");
        if (Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1)
            throw new InvalidOperationException("Arşivlenmiş hesaba ödeme bağlanamaz.");
    }

    private static LoanRecord ReadLoan(SqliteDataReader r) => new(
        r.GetInt32(0),
        r.GetInt32(1),
        r.GetString(2),
        r.GetString(3),
        r.GetString(4),
        r.GetString(5),
        decimal.Parse(r.GetString(6), CultureInfo.InvariantCulture),
        decimal.Parse(r.GetString(7), CultureInfo.InvariantCulture),
        (InterestRatePeriod)r.GetInt32(8),
        r.GetInt32(9),
        DateTime.ParseExact(r.GetString(10), "yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime.ParseExact(r.GetString(11), "yyyy-MM-dd", CultureInfo.InvariantCulture),
        r.GetInt32(12),
        decimal.Parse(r.GetString(13), CultureInfo.InvariantCulture),
        r.IsDBNull(14) ? null : r.GetInt32(14),
        r.GetInt32(15) != 0,
        r.GetString(16),
        DateTime.Parse(r.GetString(17), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    private static PersonalDebtRecord ReadDebt(SqliteDataReader r) => new(
        r.GetInt32(0),
        r.GetInt32(1),
        (PersonalDebtDirection)r.GetInt32(2),
        r.GetString(3),
        r.GetString(4),
        r.GetString(5),
        decimal.Parse(r.GetString(6), CultureInfo.InvariantCulture),
        decimal.Parse(r.GetString(7), CultureInfo.InvariantCulture),
        DateTime.ParseExact(r.GetString(8), "yyyy-MM-dd", CultureInfo.InvariantCulture),
        r.IsDBNull(9) ? null : DateTime.ParseExact(r.GetString(9), "yyyy-MM-dd", CultureInfo.InvariantCulture),
        r.IsDBNull(10) ? null : r.GetInt32(10),
        r.GetInt32(11) != 0,
        r.GetString(12),
        DateTime.Parse(r.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    private static void EnsureTables(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Loans (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL,
                Name TEXT NOT NULL,
                LenderName TEXT NOT NULL,
                LoanType TEXT NOT NULL,
                CurrencyCode TEXT NOT NULL,
                OriginalPrincipal TEXT NOT NULL,
                InterestRatePercent TEXT NOT NULL,
                RatePeriod INTEGER NOT NULL DEFAULT 0,
                TermMonths INTEGER NOT NULL,
                StartDate TEXT NOT NULL,
                FirstPaymentDate TEXT NOT NULL,
                PaidInstallments INTEGER NOT NULL DEFAULT 0,
                ExtraPrincipalPaid TEXT NOT NULL DEFAULT '0.00',
                LinkedAccountId INTEGER NULL,
                IsClosed INTEGER NOT NULL DEFAULT 0,
                Notes TEXT NOT NULL DEFAULT '',
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Loans_Workspace ON Loans (WorkspaceId, IsClosed);

            CREATE TABLE IF NOT EXISTS PersonalDebts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL,
                Direction INTEGER NOT NULL,
                Counterparty TEXT NOT NULL,
                Description TEXT NOT NULL,
                CurrencyCode TEXT NOT NULL,
                TotalAmount TEXT NOT NULL,
                SettledAmount TEXT NOT NULL DEFAULT '0.00',
                CreatedDate TEXT NOT NULL,
                DueDate TEXT NULL,
                LinkedAccountId INTEGER NULL,
                IsSettled INTEGER NOT NULL DEFAULT 0,
                Notes TEXT NOT NULL DEFAULT '',
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_PersonalDebts_Workspace ON PersonalDebts (WorkspaceId, IsSettled, Direction);

            CREATE TABLE IF NOT EXISTS PersonalDebtPayments (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WorkspaceId INTEGER NOT NULL,
                DebtId INTEGER NOT NULL,
                PaymentDate TEXT NOT NULL,
                Amount TEXT NOT NULL,
                AccountId INTEGER NULL,
                CreatedTransactionId INTEGER NULL,
                Notes TEXT NOT NULL DEFAULT '',
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_PersonalDebtPayments_Debt ON PersonalDebtPayments (WorkspaceId, DebtId);
            """;
        cmd.ExecuteNonQuery();
    }

    private static string NormalizeCurrency(string? code)
    {
        var trimmed = (code ?? string.Empty).Trim().ToUpperInvariant();
        return trimmed.Length == 3 && trimmed.All(char.IsAsciiLetter) ? trimmed : "TRY";
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }
}
