using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PersonalFinanceTracker.Core;

internal static partial class StatementTextNormalizer
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly Dictionary<char, char> HomoglyphMap = new()
    {
        // Greek uppercase lookalikes
        ['\u0391'] = 'A', // Α
        ['\u0392'] = 'B', // Β
        ['\u0395'] = 'E', // Ε
        ['\u0396'] = 'Z', // Ζ
        ['\u0397'] = 'H', // Η
        ['\u0399'] = 'I', // Ι
        ['\u039A'] = 'K', // Κ
        ['\u039C'] = 'M', // Μ
        ['\u039D'] = 'N', // Ν
        ['\u039F'] = 'O', // Ο
        ['\u03A1'] = 'P', // Ρ
        ['\u03A4'] = 'T', // Τ
        ['\u03A5'] = 'Y', // Υ
        ['\u03A7'] = 'X', // Χ
        // Greek lowercase lookalikes
        ['\u03B1'] = 'a', // α
        ['\u03B5'] = 'e', // ε
        ['\u03B9'] = 'i', // ι
        ['\u03BA'] = 'k', // κ
        ['\u03BD'] = 'v', // ν
        ['\u03BF'] = 'o', // ο
        ['\u03C1'] = 'p', // ρ
        ['\u03C4'] = 't', // τ
        ['\u03C5'] = 'u', // υ
        ['\u03C7'] = 'x', // χ
        // Cyrillic uppercase lookalikes
        ['\u0410'] = 'A', // А
        ['\u0412'] = 'B', // В
        ['\u0415'] = 'E', // Е
        ['\u041A'] = 'K', // К
        ['\u041C'] = 'M', // М
        ['\u041D'] = 'H', // Н
        ['\u041E'] = 'O', // О
        ['\u0420'] = 'P', // Р
        ['\u0421'] = 'C', // С
        ['\u0422'] = 'T', // Т
        ['\u0425'] = 'X', // Х
        ['\u0406'] = 'I', // І
        // Cyrillic lowercase lookalikes
        ['\u0430'] = 'a', // а
        ['\u0435'] = 'e', // е
        ['\u043E'] = 'o', // о
        ['\u0440'] = 'p', // р
        ['\u0441'] = 'c', // с
        ['\u0443'] = 'y', // у
        ['\u0445'] = 'x', // х
        ['\u0456'] = 'i', // і
        // Non-breaking / zero-width / typographic spaces
        ['\u00A0'] = ' ',
        ['\u2007'] = ' ',
        ['\u202F'] = ' ',
        ['\u2212'] = '-', // minus sign
        ['\u2013'] = '-', // en dash
        ['\u2014'] = '-'  // em dash
    };

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\b(?:\d[ -]?){15}\d\b", RegexOptions.Compiled)]
    private static partial Regex FullCardPanRegex();

    [GeneratedRegex(@"\bTR\d{2}(?:\s?\d{4}){5}\s?\d{2}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex TurkishIbanRegex();

    [GeneratedRegex(@"\b[1-9]\d{10}\b", RegexOptions.Compiled)]
    private static partial Regex TcknLikeRegex();

    internal static string NormalizeHomoglyphs(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is '\u200B' or '\u200C' or '\u200D' or '\uFEFF')
                continue;

            sb.Append(HomoglyphMap.TryGetValue(ch, out var mapped) ? mapped : ch);
        }

        return MultiSpaceRegex().Replace(sb.ToString(), " ").Trim();
    }

    internal static string StripPotentialPii(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var cleaned = NormalizeHomoglyphs(text);
        cleaned = TurkishIbanRegex().Replace(cleaned, "[IBAN]");
        cleaned = FullCardPanRegex().Replace(cleaned, match =>
        {
            var digits = new string(match.Value.Where(char.IsAsciiDigit).ToArray());
            return digits.Length == 16 ? $"**** {digits[^4..]}" : match.Value;
        });
        cleaned = TcknLikeRegex().Replace(cleaned, "[ID]");
        return MultiSpaceRegex().Replace(cleaned, " ").Trim();
    }

    internal static string NormalizeForMatching(string? text)
    {
        var baseText = NormalizeHomoglyphs(text);
        if (baseText.Length == 0)
            return string.Empty;

        var upper = baseText.ToUpper(Tr);
        var sb = new StringBuilder(upper.Length);
        foreach (var ch in upper)
        {
            sb.Append(ch switch
            {
                'İ' or 'I' or 'ı' => 'I',
                'Ğ' or 'ğ' => 'G',
                'Ü' or 'ü' => 'U',
                'Ş' or 'ş' => 'S',
                'Ö' or 'ö' => 'O',
                'Ç' or 'ç' => 'C',
                _ => ch
            });
        }

        return MultiSpaceRegex().Replace(sb.ToString(), " ").Trim();
    }

    internal static string NormalizeForFingerprint(string? text)
    {
        var normalized = NormalizeForMatching(text);
        if (normalized.Length == 0)
            return string.Empty;

        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (char.IsAsciiLetterOrDigit(ch))
                sb.Append(ch);
        }

        return sb.ToString();
    }

    internal static string ComputeFingerprint(
        DateTime date,
        decimal absoluteAmount,
        string? normalizedDescription,
        string? installmentTag)
    {
        var payload = string.Create(
            CultureInfo.InvariantCulture,
            $"{date:yyyy-MM-dd}|{Math.Abs(decimal.Round(absoluteAmount, 2)):0.00}|{NormalizeForFingerprint(normalizedDescription)}|{NormalizeForFingerprint(installmentTag)}");
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes);
    }

    internal static bool TryParseTurkishAmount(string? raw, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var s = NormalizeHomoglyphs(raw)
            .Replace("TL", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("TRY", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("₺", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Trim();

        if (s.Length == 0)
            return false;

        var isNegative = false;
        if (s.StartsWith('(') && s.EndsWith(')'))
        {
            isNegative = true;
            s = s[1..^1];
        }
        if (s.StartsWith('-'))
        {
            isNegative = true;
            s = s[1..];
        }
        else if (s.EndsWith('-'))
        {
            isNegative = true;
            s = s[..^1];
        }
        else if (s.StartsWith('+'))
        {
            s = s[1..];
        }
        else if (s.EndsWith('+'))
        {
            s = s[..^1];
        }

        // Remove trailing currency marker indicators like "(A)" / "A" (alacak) / "B" (borç)
        if (s.EndsWith("A", StringComparison.OrdinalIgnoreCase) && s.Length > 1 && char.IsAsciiDigit(s[^2]))
        {
            isNegative = true;
            s = s[..^1];
        }
        else if (s.EndsWith("B", StringComparison.OrdinalIgnoreCase) && s.Length > 1 && char.IsAsciiDigit(s[^2]))
        {
            s = s[..^1];
        }

        if (s.Length == 0)
            return false;

        var lastComma = s.LastIndexOf(',');
        var lastDot = s.LastIndexOf('.');
        string canonical;

        if (lastComma > lastDot && lastComma >= 0)
        {
            // Turkish format: 1.250,50
            canonical = s.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.');
        }
        else if (lastDot > lastComma && lastDot >= 0 && s.Length - lastDot - 1 == 2)
        {
            // US/international 2-decimal format: 1,250.50 or 1250.50
            canonical = s.Replace(",", string.Empty, StringComparison.Ordinal);
        }
        else if (lastComma >= 0 && lastDot < 0)
        {
            canonical = s.Replace(',', '.');
        }
        else if (lastDot >= 0 && lastComma < 0 && s.Length - lastDot - 1 == 3)
        {
            // Thousands separator only: 15.000
            canonical = s.Replace(".", string.Empty, StringComparison.Ordinal);
        }
        else
        {
            canonical = s;
        }

        if (!decimal.TryParse(canonical, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
            return false;

        amount = isNegative ? -decimal.Round(parsed, 2) : decimal.Round(parsed, 2);
        return true;
    }

    internal static bool TryParseTurkishDate(string? raw, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var s = NormalizeHomoglyphs(raw).Trim().TrimEnd(',', ';');
        string[] formats = ["dd/MM/yyyy", "dd.MM.yyyy", "dd-MM-yyyy", "d/M/yyyy", "d.M.yyyy", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            date = parsed.Date;
            return true;
        }

        return false;
    }
}
