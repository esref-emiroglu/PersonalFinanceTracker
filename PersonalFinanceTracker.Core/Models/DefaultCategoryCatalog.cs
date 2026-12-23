using System.Globalization;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Centralized built-in category catalog (TR / EN) merged cleanly with user-created database categories.
/// </summary>
internal static class DefaultCategoryCatalog
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly StringComparer TrIgnoreCase = Tr.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase);

    private static readonly string[] TrExpenseCategories =
    [
        "Market & Gıda",
        "Yeme & İçme",
        "Faturalar",
        "Kira & Aidat",
        "Ulaşım & Yakıt",
        "Alışveriş",
        "Sağlık",
        "Eğitim",
        "Eğlence & Abonelik",
        "Kredi & Borç",
        "Seyahat",
        "Kişisel Bakım",
        "Banka Ücretleri",
        "Diğer"
    ];

    private static readonly string[] TrIncomeCategories =
    [
        "Maaş",
        "Burs / Harçlık",
        "Freelance / Ek Gelir",
        "Yatırım Geliri",
        "Kira Geliri",
        "Alacak Tahsilatı",
        "İade",
        "Diğer"
    ];

    private static readonly string[] EnExpenseCategories =
    [
        "Groceries & Food",
        "Dining & Coffee",
        "Bills & Utilities",
        "Rent & Dues",
        "Transport & Fuel",
        "Shopping",
        "Health",
        "Education",
        "Entertainment & Subscriptions",
        "Loans & Debt",
        "Travel",
        "Personal Care",
        "Bank Fees",
        "Other"
    ];

    private static readonly string[] EnIncomeCategories =
    [
        "Salary",
        "Scholarship / Allowance",
        "Freelance / Side Income",
        "Investment Income",
        "Rental Income",
        "Debt Collection",
        "Refund",
        "Other"
    ];

    private static bool IsEnglish(string? languageCode)
        => string.Equals(LocalizationService.NormalizeLanguageCode(languageCode), LocalizationService.EnglishLanguageCode, StringComparison.Ordinal);

    internal static string GetDefaultCategory(string? languageCode = null)
        => IsEnglish(languageCode) ? "Other" : "Diğer";

    internal static IReadOnlyList<string> GetExpenseCategories(string? languageCode = null)
        => IsEnglish(languageCode) ? EnExpenseCategories : TrExpenseCategories;

    internal static IReadOnlyList<string> GetIncomeCategories(string? languageCode = null)
        => IsEnglish(languageCode) ? EnIncomeCategories : TrIncomeCategories;

    internal static IReadOnlyList<string> GetAllCategories(string? languageCode = null)
    {
        var defaultCat = GetDefaultCategory(languageCode);
        var seen = new HashSet<string>(TrIgnoreCase);
        var result = new List<string>();

        foreach (var item in GetExpenseCategories(languageCode).Concat(GetIncomeCategories(languageCode)))
        {
            if (EqualsCategory(item, defaultCat))
                continue;
            if (AddUnique(seen, item))
                result.Add(item);
        }

        result.Add(defaultCat);
        return result;
    }

    internal static IReadOnlyList<string> GetForTransactionType(string? transactionType, string? languageCode = null)
    {
        if (string.IsNullOrWhiteSpace(transactionType))
            return GetAllCategories(languageCode);

        var trimmed = transactionType.Trim();
        if (string.Equals(trimmed, "Gelir", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Income", StringComparison.OrdinalIgnoreCase))
        {
            return GetIncomeCategories(languageCode);
        }

        if (string.Equals(trimmed, "Gider", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Expense", StringComparison.OrdinalIgnoreCase))
        {
            return GetExpenseCategories(languageCode);
        }

        return GetAllCategories(languageCode);
    }

    internal static IReadOnlyList<string> MergeWithCustom(
        IEnumerable<string>? customCategories,
        string? transactionType = null,
        string? languageCode = null)
    {
        var builtIn = GetForTransactionType(transactionType, languageCode);
        var defaultCat = GetDefaultCategory(languageCode);
        var seen = new HashSet<string>(TrIgnoreCase);
        var result = new List<string>(builtIn.Count + 8);
        var hasDefault = false;

        foreach (var item in builtIn)
        {
            if (EqualsCategory(item, defaultCat))
            {
                hasDefault = true;
                continue;
            }
            if (AddUnique(seen, item))
                result.Add(item);
        }

        var extras = new List<string>();
        if (customCategories is not null)
        {
            foreach (var raw in customCategories)
            {
                var trimmed = raw?.Trim();
                if (string.IsNullOrWhiteSpace(trimmed))
                    continue;
                if (EqualsCategory(trimmed, defaultCat))
                {
                    hasDefault = true;
                    continue;
                }
                if (ContainsCategory(seen, trimmed))
                    continue;
                if (AddUnique(seen, trimmed))
                    extras.Add(trimmed);
            }
        }

        extras.Sort(TrIgnoreCase);
        result.AddRange(extras);

        if (hasDefault || ContainsCategory(seen, defaultCat) == false)
            result.Add(defaultCat);

        return result;
    }

    private static bool EqualsCategory(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || TrIgnoreCase.Equals(a, b);

    private static bool ContainsCategory(HashSet<string> seen, string candidate)
        => seen.Contains(candidate) || seen.Any(x => string.Equals(x, candidate, StringComparison.OrdinalIgnoreCase));

    private static bool AddUnique(HashSet<string> seen, string candidate)
    {
        if (ContainsCategory(seen, candidate))
            return false;
        seen.Add(candidate);
        return true;
    }
}
