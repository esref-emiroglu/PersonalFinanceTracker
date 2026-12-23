using System.Globalization;
using System.Text;

namespace PersonalFinanceTracker.Core.Services;

internal sealed record SmartCategorySuggestion(
    string Category,
    int MatchCount,
    bool FromHistory,
    double Confidence);

/// <summary>
/// Suggests the most likely category for a transaction description using:
/// 1) Specific historical user entries (highest priority, Turkish-aware normalization & token scoring),
/// 2) User custom rules,
/// 3) Built-in starter keyword rules mapped to DefaultCategoryCatalog,
/// 4) CategoryRuleStore fallback or generic history if nothing specific matched.
/// </summary>
internal sealed class SmartCategorySuggestionService
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private sealed record StarterRule(
        string[] Keywords,
        string TrCategory,
        string EnCategory,
        string? TransactionType);

    private static readonly StarterRule[] StarterRules =
    [
        // Income starter rules
        new(["maas", "bordro", "prim", "salary", "payroll"], "Maaş", "Salary", "Gelir"),
        new(["burs", "harclik", "kyk", "scholarship", "allowance"], "Burs / Harçlık", "Scholarship / Allowance", "Gelir"),
        new(["alacak", "tahsilat", "debt collection"], "Alacak Tahsilatı", "Debt Collection", "Gelir"),
        new(["freelance", "ek gelir", "proje odemesi", "danismanlik"], "Freelance / Ek Gelir", "Freelance / Side Income", "Gelir"),
        new(["temettu", "kupon", "faiz geliri", "dividend", "yatirim geliri"], "Yatırım Geliri", "Investment Income", "Gelir"),
        new(["kira"], "Kira Geliri", "Rental Income", "Gelir"),
        new(["iade", "refund", "cashback"], "İade", "Refund", "Gelir"),

        // Expense starter rules
        new(["market", "migros", "bim", "a101", "sok", "carrefour", "macrocenter", "gida", "manav", "kasap", "grocery", "supermarket"], "Market & Gıda", "Groceries & Food", "Gider"),
        new(["yemek", "kahve", "restoran", "cafe", "kafe", "starbucks", "yemeksepeti", "getir", "burger", "lokanta", "coffee", "restaurant"], "Yeme & İçme", "Dining & Coffee", "Gider"),
        new(["fatura", "elektrik", "su", "dogalgaz", "internet", "igdas", "iski", "turkcell", "vodafone", "turk telekom", "superonline", "telefon", "bill", "utility"], "Faturalar", "Bills & Utilities", "Gider"),
        new(["kira", "aidat", "rent"], "Kira & Aidat", "Rent & Dues", "Gider"),
        new(["yol", "otobus", "metro", "tramvay", "vapur", "marmaray", "yakit", "benzin", "mazot", "akaryakit", "shell", "opet", "petrol", "bp", "iett", "istanbulkart", "taksi", "uber", "marti", "hgs", "ogs", "ulasim", "fuel", "transport"], "Ulaşım & Yakıt", "Transport & Fuel", "Gider"),
        new(["eczane", "hastane", "klinik", "doktor", "dis", "ilac", "saglik", "pharmacy", "hospital"], "Sağlık", "Health", "Gider"),
        new(["okul", "kurs", "kitap", "egitim", "udemy", "universite", "education", "tuition"], "Eğitim", "Education", "Gider"),
        new(["netflix", "spotify", "youtube", "disney", "amazon prime", "icloud", "openai", "abonelik", "sinema", "konser", "oyun", "steam", "subscription"], "Eğlence & Abonelik", "Entertainment & Subscriptions", "Gider"),
        new(["kredi", "taksit", "borc", "loan"], "Kredi & Borç", "Loans & Debt", "Gider"),
        new(["ucak", "otel", "tatil", "thy", "pegasus", "seyahat", "bilet", "hotel", "flight"], "Seyahat", "Travel", "Gider"),
        new(["kuafor", "berber", "kozmetik", "bakim", "spor salonu", "gym"], "Kişisel Bakım", "Personal Care", "Gider"),
        new(["yillik kart ucreti", "kart aidati", "kart ucreti", "bsmv", "kkdf", "hesap isletim", "eft ucreti", "havale ucreti", "banka ucreti", "komisyon", "annual card fee", "bank fee"], "Banka Ücretleri", "Bank Fees", "Gider"),
        new(["giyim", "kiyafet", "ayakkabi", "alisveris", "trendyol", "hepsiburada", "amazon", "shopping"], "Alışveriş", "Shopping", "Gider")
    ];

    internal SmartCategorySuggestion? Suggest(
        string? description,
        string? transactionType,
        IReadOnlyList<FinanceTransaction> history,
        IReadOnlyList<CategoryRule>? customRules = null,
        string? languageCode = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        var normalizedInput = NormalizeText(description);
        if (normalizedInput.Length < 2)
            return null;

        var inputTokens = Tokenize(normalizedInput);
        var matchingTypeHistory = string.IsNullOrWhiteSpace(transactionType)
            ? history
            : history.Where(t => IsSameTransactionType(t.Type, transactionType)).ToList();

        var candidatePool = matchingTypeHistory.Count > 0 ? matchingTypeHistory : history;
        var scores = new Dictionary<string, (double Score, int Matches)>(StringComparer.OrdinalIgnoreCase);

        foreach (var tx in candidatePool)
        {
            if (string.IsNullOrWhiteSpace(tx.Category))
                continue;

            var txNorm = NormalizeText(tx.Description);
            if (txNorm.Length == 0)
                continue;

            var matchScore = ComputeMatchScore(normalizedInput, inputTokens, txNorm);
            if (matchScore <= 0d)
                continue;

            if (IsGenericCategory(tx.Category))
                matchScore *= 0.35d;

            var cat = tx.Category.Trim();
            if (scores.TryGetValue(cat, out var prev))
                scores[cat] = (prev.Score + matchScore, prev.Matches + 1);
            else
                scores[cat] = (matchScore, 1);
        }

        // 1. User's specific historical matches take top priority
        var specificHistory = scores
            .Where(kv => !IsGenericCategory(kv.Key))
            .OrderByDescending(kv => kv.Value.Score)
            .ThenByDescending(kv => kv.Value.Matches)
            .ThenBy(kv => kv.Key, Tr.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase))
            .ToList();

        if (specificHistory.Count > 0)
        {
            var best = specificHistory[0];
            var totalScore = specificHistory.Sum(v => v.Value.Score);
            var confidence = totalScore > 0d ? Math.Clamp(best.Value.Score / totalScore, 0.35d, 1.0d) : 0.7d;
            return new SmartCategorySuggestion(
                best.Key,
                best.Value.Matches,
                FromHistory: true,
                Confidence: Math.Round(confidence, 2));
        }

        // 2. User custom rules
        var effectiveType = NormalizeTransactionType(transactionType);
        if (customRules is { Count: > 0 })
        {
            foreach (var rule in customRules.OrderByDescending(r => r.Priority).ThenByDescending(r => r.Id))
            {
                if (!string.IsNullOrWhiteSpace(rule.TransactionType) &&
                    !IsSameTransactionType(rule.TransactionType, effectiveType))
                {
                    continue;
                }

                var kwNorm = NormalizeText(rule.Keyword);
                if (kwNorm.Length > 0 && MatchesKeyword(normalizedInput, inputTokens, kwNorm))
                {
                    return new SmartCategorySuggestion(
                        rule.Category,
                        MatchCount: 1,
                        FromHistory: false,
                        Confidence: 0.85d);
                }
            }
        }

        // 3. Built-in starter keyword rules mapped to DefaultCategoryCatalog
        var isEnglish = string.Equals(
            LocalizationService.NormalizeLanguageCode(languageCode),
            LocalizationService.EnglishLanguageCode,
            StringComparison.Ordinal);

        foreach (var starter in StarterRules)
        {
            if (starter.TransactionType is not null &&
                !string.IsNullOrWhiteSpace(transactionType) &&
                !IsSameTransactionType(starter.TransactionType, effectiveType))
            {
                continue;
            }

            foreach (var kw in starter.Keywords)
            {
                if (MatchesKeyword(normalizedInput, inputTokens, kw))
                {
                    return new SmartCategorySuggestion(
                        isEnglish ? starter.EnCategory : starter.TrCategory,
                        MatchCount: 1,
                        FromHistory: false,
                        Confidence: 0.75d);
                }
            }
        }

        // 4. Legacy CategoryRuleStore built-in brand fallback
        var (ruleCategory, matchedKeyword, _) = CategoryRuleStore.ResolveRuleMatch(
            description ?? string.Empty,
            effectiveType,
            customRules ?? []);

        if (matchedKeyword is not null && !string.IsNullOrWhiteSpace(ruleCategory))
        {
            return new SmartCategorySuggestion(
                ruleCategory,
                MatchCount: 1,
                FromHistory: false,
                Confidence: 0.70d);
        }

        // 5. Fallback to generic history match (e.g. "Diğer") only if nothing specific matched
        if (scores.Count > 0)
        {
            var fallback = scores
                .OrderByDescending(kv => kv.Value.Score)
                .ThenByDescending(kv => kv.Value.Matches)
                .First();
            return new SmartCategorySuggestion(
                fallback.Key,
                fallback.Value.Matches,
                FromHistory: true,
                Confidence: 0.35d);
        }

        return null;
    }

    private static bool MatchesKeyword(string normalizedInput, IReadOnlyList<string> inputTokens, string keywordNorm)
    {
        if (keywordNorm.Length <= 3)
        {
            // Short words like "su", "yol", "bim", "bp", "thy", "dis" must match a whole token
            // so e.g. "sunum" or "yoldas" don't false-trigger.
            return inputTokens.Any(tok => string.Equals(tok, keywordNorm, StringComparison.Ordinal));
        }

        if (normalizedInput.Contains(keywordNorm, StringComparison.Ordinal))
            return true;

        return inputTokens.Any(tok => tok.Length >= 3 &&
            (tok.StartsWith(keywordNorm, StringComparison.Ordinal) ||
             keywordNorm.StartsWith(tok, StringComparison.Ordinal)));
    }

    private static string NormalizeTransactionType(string? transactionType)
    {
        if (string.IsNullOrWhiteSpace(transactionType))
            return "Gider";

        var trimmed = transactionType.Trim();
        if (string.Equals(trimmed, "Income", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Gelir", StringComparison.OrdinalIgnoreCase))
            return "Gelir";

        if (string.Equals(trimmed, "Expense", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Gider", StringComparison.OrdinalIgnoreCase))
            return "Gider";

        return trimmed;
    }

    private static bool IsSameTransactionType(string? a, string? b)
        => string.Equals(NormalizeTransactionType(a), NormalizeTransactionType(b), StringComparison.OrdinalIgnoreCase);

    private static double ComputeMatchScore(string inputNorm, IReadOnlyList<string> inputTokens, string historyNorm)
    {
        if (string.Equals(inputNorm, historyNorm, StringComparison.Ordinal))
            return 10d;

        var score = 0d;
        if (inputNorm.Length >= 3 && (historyNorm.Contains(inputNorm, StringComparison.Ordinal) || inputNorm.Contains(historyNorm, StringComparison.Ordinal)))
            score += 5d;

        if (inputTokens.Count > 0)
        {
            var historyTokens = Tokenize(historyNorm);
            foreach (var inTok in inputTokens)
            {
                if (historyTokens.Any(ht => string.Equals(ht, inTok, StringComparison.Ordinal)))
                {
                    score += 3d;
                }
                else if (inTok.Length >= 3 && historyTokens.Any(ht => ht.StartsWith(inTok, StringComparison.Ordinal) || inTok.StartsWith(ht, StringComparison.Ordinal)))
                {
                    score += 1.5d;
                }
            }
        }

        return score;
    }

    private static bool IsGenericCategory(string category)
    {
        var norm = NormalizeText(category);
        return norm is "diger" or "ek gelir" or "other";
    }

    internal static string NormalizeText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var lowered = raw.Trim().ToLower(Tr);
        var sb = new StringBuilder(lowered.Length);
        var prevSpace = false;
        foreach (var ch in lowered)
        {
            var mapped = ch switch
            {
                'ç' => 'c',
                'ğ' => 'g',
                'ı' => 'i',
                'ö' => 'o',
                'ş' => 's',
                'ü' => 'u',
                _ => ch
            };

            if (char.IsLetterOrDigit(mapped))
            {
                sb.Append(mapped);
                prevSpace = false;
            }
            else if (!prevSpace && sb.Length > 0)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static List<string> Tokenize(string normalized)
    {
        if (normalized.Length == 0)
            return [];
        return normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
