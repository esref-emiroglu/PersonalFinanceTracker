using System.Globalization;
using System.Text;

namespace PersonalFinanceTracker.Core;

internal static class CsvStatementParser
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] DateFormats =
    [
        "dd.MM.yyyy",
        "d.M.yyyy",
        "yyyy-MM-dd",
        "dd/MM/yyyy",
        "d/M/yyyy",
        "dd.MM.yyyy HH:mm",
        "dd.MM.yyyy HH:mm:ss",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd HH:mm:ss"
    ];

    internal static CsvParsedTable Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var normalized = content.TrimStart('\uFEFF');
        var records = SplitRecords(normalized);
        if (records.Count == 0)
            return new CsvParsedTable(';', [], []);

        var delimiter = DetectDelimiter(records[0]);
        var parsedRows = records
            .Select(r => (IReadOnlyList<string>)ParseFields(r, delimiter))
            .Where(fields => fields.Any(f => !string.IsNullOrWhiteSpace(f)))
            .ToList();

        if (parsedRows.Count == 0)
            return new CsvParsedTable(delimiter, [], []);

        var headers = parsedRows[0].Select(h => h.Trim()).ToList();
        var dataRows = parsedRows.Skip(1).ToList();
        return new CsvParsedTable(delimiter, headers, dataRows);
    }

    internal static CsvColumnMapping GuessMapping(IReadOnlyList<string> headers)
    {
        if (headers.Count == 0)
            return new CsvColumnMapping(0, 1, 2);

        int? dateIdx = null, descIdx = null, amountIdx = null, typeIdx = null, categoryIdx = null;
        int? debitIdx = null, creditIdx = null, currencyIdx = null;
        for (var i = 0; i < headers.Count; i++)
        {
            var h = headers[i].Trim().ToLower(Tr);
            if (dateIdx is null && (h.Contains("tarih", StringComparison.Ordinal) || h.Contains("date", StringComparison.Ordinal)))
                dateIdx = i;
            else if (descIdx is null && (h.Contains("açıklama", StringComparison.Ordinal) || h.Contains("aciklama", StringComparison.Ordinal) || h.Contains("description", StringComparison.Ordinal) || h.Contains("detay", StringComparison.Ordinal) || h.Contains("memo", StringComparison.Ordinal)))
                descIdx = i;
            else if (debitIdx is null && (h.Contains("borç", StringComparison.Ordinal) || h.Contains("borc", StringComparison.Ordinal) || h.Contains("çıkış", StringComparison.Ordinal) || h.Contains("cikis", StringComparison.Ordinal) || h.Contains("debit", StringComparison.Ordinal) || h.Contains("withdrawal", StringComparison.Ordinal) || h.Contains("outflow", StringComparison.Ordinal)))
                debitIdx = i;
            else if (creditIdx is null && (h.Contains("alacak", StringComparison.Ordinal) || h.Contains("giriş", StringComparison.Ordinal) || h.Contains("giris", StringComparison.Ordinal) || h.Contains("credit", StringComparison.Ordinal) || h.Contains("deposit", StringComparison.Ordinal) || h.Contains("inflow", StringComparison.Ordinal)))
                creditIdx = i;
            else if (currencyIdx is null && (h.Contains("para birimi", StringComparison.Ordinal) || h.Contains("döviz", StringComparison.Ordinal) || h.Contains("doviz", StringComparison.Ordinal) || h.Contains("currency", StringComparison.Ordinal) || h.Contains("kur kodu", StringComparison.Ordinal) || h == "pb"))
                currencyIdx = i;
            else if (amountIdx is null && (h.Contains("tutar", StringComparison.Ordinal) || h.Contains("miktar", StringComparison.Ordinal) || h.Contains("amount", StringComparison.Ordinal)))
                amountIdx = i;
            else if (typeIdx is null && (h.Contains("tür", StringComparison.Ordinal) || h.Contains("tur", StringComparison.Ordinal) || h.Contains("yön", StringComparison.Ordinal) || h.Contains("type", StringComparison.Ordinal)))
                typeIdx = i;
            else if (categoryIdx is null && (h.Contains("kategori", StringComparison.Ordinal) || h.Contains("category", StringComparison.Ordinal)))
                categoryIdx = i;
        }

        var useSplitDebitCredit = (debitIdx.HasValue || creditIdx.HasValue)
            && ((debitIdx.HasValue && creditIdx.HasValue) || amountIdx is null);

        var maxCol = Math.Max(0, headers.Count - 1);
        return new CsvColumnMapping(
            Math.Min(dateIdx ?? 0, maxCol),
            Math.Min(descIdx ?? Math.Min(1, maxCol), maxCol),
            Math.Min(amountIdx ?? Math.Min(2, maxCol), maxCol),
            typeIdx,
            categoryIdx,
            useSplitDebitCredit ? debitIdx : null,
            useSplitDebitCredit ? creditIdx : null,
            currencyIdx);
    }

    internal static bool TryParseDate(string? raw, out DateTime date)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            date = default;
            return false;
        }

        var trimmed = raw.Trim();
        if (DateTime.TryParseExact(trimmed, DateFormats, Tr, DateTimeStyles.None, out var parsed)
            || DateTime.TryParseExact(trimmed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
        {
            date = parsed.Date;
            return true;
        }

        date = default;
        return false;
    }

    internal static bool TryParseSignedAmount(string? raw, out decimal signedAmount)
    {
        signedAmount = 0m;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var cleaned = raw.Trim()
            .Replace("₺", string.Empty, StringComparison.Ordinal)
            .Replace("$", string.Empty, StringComparison.Ordinal)
            .Replace("€", string.Empty, StringComparison.Ordinal)
            .Replace("£", string.Empty, StringComparison.Ordinal)
            .Replace("TRY", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("TL", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("USD", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("EUR", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("GBP", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("−", "-", StringComparison.Ordinal)
            .Trim();

        if (cleaned.Length == 0)
            return false;

        var sign = 1m;
        if (cleaned.StartsWith('(') && cleaned.EndsWith(')') && cleaned.Length > 2)
        {
            sign = -1m;
            cleaned = cleaned[1..^1].Trim();
        }
        else if (cleaned.StartsWith('-'))
        {
            sign = -1m;
            cleaned = cleaned[1..];
        }
        else if (cleaned.StartsWith('+'))
        {
            cleaned = cleaned[1..];
        }
        else if (cleaned.EndsWith('-'))
        {
            sign = -1m;
            cleaned = cleaned[..^1];
        }

        if (!TryParseFlexibleMagnitude(cleaned, out var magnitude))
            return false;

        signedAmount = magnitude * sign;
        return true;
    }

    internal static string DetectNumberFormatHint(IReadOnlyList<IReadOnlyList<string>> rows, CsvColumnMapping mapping)
    {
        var turkishHints = 0;
        var internationalHints = 0;
        var limit = Math.Min(rows.Count, 50);

        for (var i = 0; i < limit; i++)
        {
            var row = rows[i];
            InspectSample(mapping.AmountColumn < row.Count ? row[mapping.AmountColumn] : null);
            if (mapping.DebitColumn is int d && d >= 0 && d < row.Count) InspectSample(row[d]);
            if (mapping.CreditColumn is int c && c >= 0 && c < row.Count) InspectSample(row[c]);
        }

        if (turkishHints > 0 && internationalHints == 0)
            return "Türkçe (1.250,50)";
        if (internationalHints > 0 && turkishHints == 0)
            return "Uluslararası (1,250.50)";
        return "Karma / Otomatik";

        void InspectSample(string? sample)
        {
            if (string.IsNullOrWhiteSpace(sample)) return;
            var lastComma = sample.LastIndexOf(',');
            var lastDot = sample.LastIndexOf('.');
            if (lastComma > lastDot && lastComma >= 0) turkishHints++;
            else if (lastDot > lastComma && lastDot >= 0 && sample[(lastDot + 1)..].Trim().Length is 1 or 2) internationalHints++;
        }
    }

    private static bool TryParseFlexibleMagnitude(string value, out decimal magnitude)
    {
        magnitude = 0m;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var lastComma = value.LastIndexOf(',');
        var lastDot = value.LastIndexOf('.');

        CultureInfo culture;
        if (lastComma >= 0 && lastDot >= 0)
        {
            culture = lastComma > lastDot ? Tr : CultureInfo.InvariantCulture;
        }
        else if (lastComma >= 0)
        {
            var commaCount = value.Count(c => c == ',');
            var fracLen = value.Length - lastComma - 1;
            var intPart = value[..lastComma];
            culture = commaCount > 1 || (fracLen == 3 && intPart != "0" && intPart.Length is >= 1 and <= 3)
                ? CultureInfo.InvariantCulture
                : Tr;
        }
        else if (lastDot >= 0)
        {
            var dotCount = value.Count(c => c == '.');
            var fracLen = value.Length - lastDot - 1;
            var intPart = value[..lastDot];
            culture = dotCount > 1 || (fracLen == 3 && intPart != "0" && intPart.Length is >= 1 and <= 3)
                ? Tr
                : CultureInfo.InvariantCulture;
        }
        else
        {
            culture = CultureInfo.InvariantCulture;
        }

        return decimal.TryParse(value, NumberStyles.Number, culture, out magnitude) && magnitude >= 0m;
    }

    private static char DetectDelimiter(string headerLine)
    {
        var candidates = new[] { ';', ',', '\t' };
        var best = ';';
        var bestCount = -1;
        foreach (var candidate in candidates)
        {
            var count = CountUnquoted(headerLine, candidate);
            if (count > bestCount)
            {
                bestCount = count;
                best = candidate;
            }
        }
        return bestCount > 0 ? best : ';';
    }

    private static int CountUnquoted(string line, char delimiter)
    {
        var inQuotes = false;
        var count = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') inQuotes = !inQuotes;
            else if (!inQuotes && c == delimiter) count++;
        }
        return count;
    }

    private static List<string> SplitRecords(string content)
    {
        var records = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];
            if (c == '"')
            {
                current.Append(c);
                if (inQuotes && i + 1 < content.Length && content[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (!inQuotes && (c == '\r' || c == '\n'))
            {
                if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    i++;
                if (current.Length > 0)
                {
                    records.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
            records.Add(current.ToString());

        return records;
    }

    private static List<string> ParseFields(string line, char delimiter)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (!inQuotes && c == delimiter)
            {
                fields.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString().Trim());
        return fields;
    }
}
