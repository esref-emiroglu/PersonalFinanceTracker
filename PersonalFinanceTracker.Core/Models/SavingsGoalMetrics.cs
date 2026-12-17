namespace PersonalFinanceTracker.Core;

internal sealed record SavingsGoalMetrics(decimal Remaining, decimal Percentage, double ProgressValue, bool IsComplete, bool IsExceeded);

internal static class SavingsGoalCalculator
{
    internal static SavingsGoalMetrics Calculate(decimal target, decimal saved)
    {
        if (target <= 0)
            return new SavingsGoalMetrics(Math.Max(0, target), 0, 0, false, false);

        var percentage = saved / target * 100m;
        var progress = (double)Math.Clamp(percentage, 0m, 100m);
        return new SavingsGoalMetrics(
            Math.Max(0m, target - saved),
            percentage,
            progress,
            saved >= target,
            saved > target);
    }
}
