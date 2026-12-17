namespace PersonalFinanceTracker
{
    internal sealed class BudgetRecord
    {
        public int Id { get; set; }
        public string Category { get; set; } = "";
        public int Year { get; set; }
        public int Month { get; set; }
        public decimal LimitAmount { get; set; }
    }

    internal sealed class SavingsGoalRecord
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public decimal TargetAmount { get; set; }
        public decimal SavedAmount { get; set; }
    }
}
