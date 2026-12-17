using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal enum InterestRatePeriod
{
    Monthly = 0,
    Annual = 1
}

internal enum EarlyPayoffStrategy
{
    ShortenTerm = 0,
    ReduceInstallment = 1
}

internal static class LoanTypes
{
    internal const string Need = "İhtiyaç";
    internal const string Auto = "Taşıt";
    internal const string Mortgage = "Konut";
    internal const string Other = "Diğer";

    internal static readonly string[] All = [Need, Auto, Mortgage, Other];
}

internal sealed record LoanAmortizationRow(
    int InstallmentNumber,
    DateTime DueDate,
    decimal InstallmentAmount,
    decimal PrincipalComponent,
    decimal InterestComponent,
    decimal RemainingPrincipal,
    bool IsPaid);

internal sealed record LoanScheduleSummary(
    decimal MonthlyInstallment,
    decimal TotalPayment,
    decimal TotalInterest,
    decimal PaidPrincipal,
    decimal RemainingPrincipal,
    int PaidInstallments,
    int RemainingInstallments,
    DateTime? NextDueDate,
    decimal NextInstallmentAmount,
    IReadOnlyList<LoanAmortizationRow> Rows);

internal sealed record EarlyPayoffSimulation(
    decimal CurrentRemainingPrincipal,
    decimal PayoffAmount,
    decimal NewRemainingPrincipal,
    decimal RemainingOriginalInterest,
    decimal RemainingNewInterest,
    decimal InterestSaved,
    int OriginalRemainingMonths,
    int NewRemainingMonths,
    int MonthsSaved,
    decimal NewMonthlyInstallment,
    bool IsFullPayoff);

/// <summary>
/// Pure financial amortization and early payoff calculation engine (zero WPF dependencies).
/// Ensures exact penny balance so scheduled principal sums strictly to original principal.
/// </summary>
internal sealed class LoanAmortizationService
{
    internal static decimal GetMonthlyRateFraction(decimal ratePercent, InterestRatePeriod period)
    {
        if (ratePercent < 0m)
            throw new ArgumentOutOfRangeException(nameof(ratePercent), "Faiz oranı negatif olamaz.");
        var monthlyPercent = period == InterestRatePeriod.Monthly ? ratePercent : ratePercent / 12m;
        return monthlyPercent / 100m;
    }

    internal static decimal CalculateAnnuityInstallment(decimal principal, decimal monthlyRateFraction, int termMonths)
    {
        if (principal <= 0m)
            throw new ArgumentOutOfRangeException(nameof(principal), "Anapara sıfırdan büyük olmalıdır.");
        if (termMonths <= 0)
            throw new ArgumentOutOfRangeException(nameof(termMonths), "Vade en az 1 ay olmalıdır.");
        if (monthlyRateFraction < 0m)
            throw new ArgumentOutOfRangeException(nameof(monthlyRateFraction), "Faiz oranı negatif olamaz.");

        if (monthlyRateFraction == 0m)
            return Math.Round(principal / termMonths, 2, MidpointRounding.AwayFromZero);

        var r = (double)monthlyRateFraction;
        var factor = Math.Pow(1.0 + r, termMonths);
        if (double.IsInfinity(factor) || double.IsNaN(factor) || factor <= 1.0)
            return Math.Round(principal * monthlyRateFraction, 2, MidpointRounding.AwayFromZero);

        var payment = (double)principal * (r * factor / (factor - 1.0));
        return Math.Round((decimal)payment, 2, MidpointRounding.AwayFromZero);
    }

    internal LoanScheduleSummary BuildSchedule(
        decimal principal,
        decimal ratePercent,
        InterestRatePeriod ratePeriod,
        int termMonths,
        DateTime firstPaymentDate,
        int paidInstallments = 0,
        decimal extraPrincipalPaid = 0m)
    {
        if (principal <= 0m)
            throw new ArgumentOutOfRangeException(nameof(principal), "Kredi anaparası sıfırdan büyük olmalıdır.");
        if (termMonths <= 0 || termMonths > 600)
            throw new ArgumentOutOfRangeException(nameof(termMonths), "Vade 1 ile 600 ay arasında olmalıdır.");
        if (paidInstallments < 0 || paidInstallments > termMonths)
            throw new ArgumentOutOfRangeException(nameof(paidInstallments), "Ödenen taksit sayısı geçersiz.");
        if (extraPrincipalPaid < 0m)
            throw new ArgumentOutOfRangeException(nameof(extraPrincipalPaid), "Erken ödenen anapara negatif olamaz.");

        var monthlyRate = GetMonthlyRateFraction(ratePercent, ratePeriod);
        var targetInstallment = CalculateAnnuityInstallment(principal, monthlyRate, termMonths);

        var rows = new List<LoanAmortizationRow>(termMonths);
        var remaining = Math.Round(principal, 2, MidpointRounding.AwayFromZero);
        decimal paidPrincipal = 0m;
        var extraApplied = false;

        void ApplyExtraIfReady()
        {
            if (extraApplied || extraPrincipalPaid <= 0m)
                return;
            extraApplied = true;
            var clampedExtra = Math.Min(remaining, Math.Round(extraPrincipalPaid, 2, MidpointRounding.AwayFromZero));
            remaining = Math.Round(remaining - clampedExtra, 2, MidpointRounding.AwayFromZero);
            paidPrincipal = Math.Round(paidPrincipal + clampedExtra, 2, MidpointRounding.AwayFromZero);
        }

        if (paidInstallments == 0)
            ApplyExtraIfReady();

        for (var i = 1; i <= termMonths; i++)
        {
            if (remaining <= 0m)
                break;

            var dueDate = AddMonthsSafe(firstPaymentDate.Date, i - 1);
            var interest = Math.Round(remaining * monthlyRate, 2, MidpointRounding.AwayFromZero);
            decimal principalPart;
            decimal installment;

            var isFinalScheduled = i == termMonths;
            if (isFinalScheduled && extraPrincipalPaid == 0m)
            {
                principalPart = remaining;
                installment = Math.Round(principalPart + interest, 2, MidpointRounding.AwayFromZero);
            }
            else if (remaining + interest <= targetInstallment || isFinalScheduled)
            {
                principalPart = remaining;
                installment = Math.Round(principalPart + interest, 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                principalPart = Math.Round(targetInstallment - interest, 2, MidpointRounding.AwayFromZero);
                if (principalPart <= 0m)
                    principalPart = Math.Min(remaining, Math.Max(0.01m, Math.Round(remaining / Math.Max(1, termMonths - i + 1), 2, MidpointRounding.AwayFromZero)));
                if (principalPart > remaining)
                    principalPart = remaining;
                installment = Math.Round(principalPart + interest, 2, MidpointRounding.AwayFromZero);
            }

            remaining = Math.Round(remaining - principalPart, 2, MidpointRounding.AwayFromZero);
            var isPaid = i <= paidInstallments;
            if (isPaid)
                paidPrincipal = Math.Round(paidPrincipal + principalPart, 2, MidpointRounding.AwayFromZero);

            rows.Add(new LoanAmortizationRow(
                i,
                dueDate,
                installment,
                principalPart,
                interest,
                remaining,
                isPaid));

            if (i == paidInstallments)
                ApplyExtraIfReady();
        }

        // Compute remaining principal accurately right after paid installments + any extra principal payment.
        var paidScheduleRows = rows.Where(r => r.IsPaid).ToList();
        var currentRemaining = paidScheduleRows.Count > 0
            ? paidScheduleRows[^1].RemainingPrincipal
            : Math.Round(principal, 2, MidpointRounding.AwayFromZero);
        if (paidInstallments == 0 && extraPrincipalPaid > 0m)
        {
            currentRemaining = Math.Max(0m, Math.Round(principal - extraPrincipalPaid, 2, MidpointRounding.AwayFromZero));
        }
        else if (paidInstallments > 0 && extraPrincipalPaid > 0m)
        {
            // When extra principal was applied after paidInstallments, the first unpaid row already reflects the drop,
            // or if completely paid off, remaining is 0.
            var firstUnpaid = rows.FirstOrDefault(r => !r.IsPaid);
            currentRemaining = firstUnpaid is null
                ? 0m
                : Math.Round(firstUnpaid.PrincipalComponent + firstUnpaid.RemainingPrincipal, 2, MidpointRounding.AwayFromZero);
        }

        var nextRow = rows.FirstOrDefault(r => !r.IsPaid);
        var remainingRows = rows.Count(r => !r.IsPaid);
        var totalPayment = rows.Sum(r => r.InstallmentAmount);
        var totalInterest = rows.Sum(r => r.InterestComponent);

        return new LoanScheduleSummary(
            targetInstallment,
            totalPayment,
            totalInterest,
            paidPrincipal,
            currentRemaining,
            paidScheduleRows.Count,
            remainingRows,
            nextRow?.DueDate,
            nextRow?.InstallmentAmount ?? 0m,
            rows);
    }

    internal EarlyPayoffSimulation SimulateEarlyPayoff(
        decimal remainingPrincipal,
        decimal ratePercent,
        InterestRatePeriod ratePeriod,
        int remainingMonths,
        decimal payoffAmount,
        EarlyPayoffStrategy strategy = EarlyPayoffStrategy.ShortenTerm)
    {
        var currentRem = Math.Round(Math.Max(0m, remainingPrincipal), 2, MidpointRounding.AwayFromZero);
        if (currentRem <= 0m || remainingMonths <= 0)
        {
            return new EarlyPayoffSimulation(0m, 0m, 0m, 0m, 0m, 0m, 0, 0, 0, 0m, true);
        }

        if (payoffAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(payoffAmount), "Erken ödeme tutarı sıfırdan büyük olmalıdır.");

        var clampedPayoff = Math.Min(currentRem, Math.Round(payoffAmount, 2, MidpointRounding.AwayFromZero));
        var baseline = BuildSchedule(currentRem, ratePercent, ratePeriod, remainingMonths, DateTime.Today);
        var baselineInterest = baseline.TotalInterest;

        var newRemaining = Math.Round(currentRem - clampedPayoff, 2, MidpointRounding.AwayFromZero);
        if (newRemaining <= 0.01m)
        {
            return new EarlyPayoffSimulation(
                currentRem,
                clampedPayoff,
                0m,
                baselineInterest,
                0m,
                baselineInterest,
                remainingMonths,
                0,
                remainingMonths,
                0m,
                true);
        }

        var monthlyRate = GetMonthlyRateFraction(ratePercent, ratePeriod);
        if (strategy == EarlyPayoffStrategy.ReduceInstallment)
        {
            var reduced = BuildSchedule(newRemaining, ratePercent, ratePeriod, remainingMonths, DateTime.Today);
            var interestSaved = Math.Max(0m, Math.Round(baselineInterest - reduced.TotalInterest, 2, MidpointRounding.AwayFromZero));
            return new EarlyPayoffSimulation(
                currentRem,
                clampedPayoff,
                newRemaining,
                baselineInterest,
                reduced.TotalInterest,
                interestSaved,
                remainingMonths,
                reduced.Rows.Count,
                Math.Max(0, remainingMonths - reduced.Rows.Count),
                reduced.MonthlyInstallment,
                false);
        }

        // ShortenTerm strategy: keep current installment level to eliminate tail months and maximize interest savings.
        var keepInstallment = baseline.MonthlyInstallment;
        var simRem = newRemaining;
        decimal newInterest = 0m;
        var newMonths = 0;
        var maxMonths = remainingMonths + 12;

        while (simRem > 0m && newMonths < maxMonths)
        {
            newMonths++;
            var interest = Math.Round(simRem * monthlyRate, 2, MidpointRounding.AwayFromZero);
            var principalPart = Math.Round(keepInstallment - interest, 2, MidpointRounding.AwayFromZero);
            if (principalPart <= 0m)
            {
                // Fallback if keeping installment cannot cover interest
                return SimulateEarlyPayoff(currentRem, ratePercent, ratePeriod, remainingMonths, clampedPayoff, EarlyPayoffStrategy.ReduceInstallment);
            }

            if (principalPart > simRem || newMonths == remainingMonths)
                principalPart = simRem;

            newInterest = Math.Round(newInterest + interest, 2, MidpointRounding.AwayFromZero);
            simRem = Math.Round(simRem - principalPart, 2, MidpointRounding.AwayFromZero);
        }

        var saved = Math.Max(0m, Math.Round(baselineInterest - newInterest, 2, MidpointRounding.AwayFromZero));
        return new EarlyPayoffSimulation(
            currentRem,
            clampedPayoff,
            newRemaining,
            baselineInterest,
            newInterest,
            saved,
            remainingMonths,
            newMonths,
            Math.Max(0, remainingMonths - newMonths),
            keepInstallment,
            false);
    }

    internal static DateTime AddMonthsSafe(DateTime date, int months)
    {
        if (months == 0)
            return date.Date;

        var totalMonths = (date.Year * 12) + (date.Month - 1) + months;
        var targetYear = Math.Clamp(totalMonths / 12, 1, 9999);
        var targetMonth = (totalMonths % 12) + 1;
        var targetDay = Math.Min(date.Day, DateTime.DaysInMonth(targetYear, targetMonth));
        return new DateTime(targetYear, targetMonth, targetDay);
    }
}
