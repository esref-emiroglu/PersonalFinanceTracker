using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PersonalFinanceTracker.Core;

internal sealed class SmartCsvImportService
{
    private static readonly char[] Windows1254UpperMap =
    [
        '\u20AC', '\uFFFD', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\uFFFD', '\uFFFD', '\uFFFD',
        '\uFFFD', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\uFFFD', '\uFFFD', '\u0178',
        '\u00A0', '\u00A1', '\u00A2', '\u00A3', '\u00A4', '\u00A5', '\u00A6', '\u00A7',
        '\u00A8', '\u00A9', '\u00AA', '\u00AB', '\u00AC', '\u00AD', '\u00AE', '\u00AF',
        '\u00B0', '\u00B1', '\u00B2', '\u00B3', '\u00B4', '\u00B5', '\u00B6', '\u00B7',
        '\u00B8', '\u00B9', '\u00BA', '\u00BB', '\u00BC', '\u00BD', '\u00BE', '\u00BF',
        '\u00C0', '\u00C1', '\u00C2', '\u00C3', '\u00C4', '\u00C5', '\u00C6', '\u00C7',
        '\u00C8', '\u00C9', '\u00CA', '\u00CB', '\u00CC', '\u00CD', '\u00CE', '\u00CF',
        '\u011E', '\u00D1', '\u00D2', '\u00D3', '\u00D4', '\u00D5', '\u00D6', '\u00D7',
        '\u00D8', '\u00D9', '\u00DA', '\u00DB', '\u00DC', '\u0130', '\u015E', '\u00DF',
        '\u00E0', '\u00E1', '\u00E2', '\u00E3', '\u00E4', '\u00E5', '\u00E6', '\u00E7',
        '\u00E8', '\u00E9', '\u00EA', '\u00EB', '\u00EC', '\u00ED', '\u00EE', '\u00EF',
        '\u011F', '\u00F1', '\u00F2', '\u00F3', '\u00F4', '\u00F5', '\u00F6', '\u00F7',
        '\u00F8', '\u00F9', '\u00FA', '\u00FB', '\u00FC', '\u0131', '\u015F', '\u00FF'
    ];

    internal SmartCsvAnalysisResult AnalyzeCsv(
        string content,
        CsvColumnMapping? customMapping,
        IReadOnlyList<FinanceTransaction> existingTransactions,
        IReadOnlyList<CategoryRule> customRules)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(existingTransactions);
        ArgumentNullException.ThrowIfNull(customRules);

        var table = CsvStatementParser.Parse(content);
        var mapping = customMapping ?? CsvStatementParser.GuessMapping(table.Headers);
        var preview = BuildSmartPreview(table, mapping, existingTransactions, customRules);
        var numberFormat = CsvStatementParser.DetectNumberFormatHint(table.Rows, mapping);

        return new SmartCsvAnalysisResult(table, mapping, preview, numberFormat);
    }

    internal TransactionImportPreview BuildSmartPreview(
        CsvParsedTable table,
        CsvColumnMapping mapping,
        IReadOnlyList<FinanceTransaction> existingTransactions,
        IReadOnlyList<CategoryRule> customRules)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(existingTransactions);
        ArgumentNullException.ThrowIfNull(customRules);

        var knownHashes = new HashSet<string>(
            existingTransactions.Select(tx => ComputeTransactionHash(tx.Date, tx.Type, tx.Amount, tx.Description)),
            StringComparer.Ordinal);

        var rows = new List<TransactionImportRow>(table.Rows.Count);
        var readyCount = 0;
        var duplicateCount = 0;
        var invalidCount = 0;

        for (var i = 0; i < table.Rows.Count; i++)
        {
            var lineNumber = i + 2;
            var cells = table.Rows[i];

            var rawDate = Cell(cells, mapping.DateColumn);
            var rawDesc = Cell(cells, mapping.DescriptionColumn).Trim();
            var rawType = mapping.TypeColumn.HasValue ? Cell(cells, mapping.TypeColumn.Value) : string.Empty;
            var rawCategory = mapping.CategoryColumn.HasValue ? Cell(cells, mapping.CategoryColumn.Value).Trim() : string.Empty;
            var currencyCode = NormalizeCurrency(mapping.CurrencyColumn.HasValue ? Cell(cells, mapping.CurrencyColumn.Value) : string.Empty);

            if (!CsvStatementParser.TryParseDate(rawDate, out var parsedDate))
            {
                rows.Add(new TransactionImportRow(lineNumber, null, "Gider", rawDesc, 0m, string.Empty,
                    ImportRowStatus.Invalid, $"Geçersiz tarih: '{rawDate}'", false, CurrencyCode: currencyCode));
                invalidCount++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(rawDesc))
            {
                rows.Add(new TransactionImportRow(lineNumber, parsedDate, "Gider", string.Empty, 0m, string.Empty,
                    ImportRowStatus.Invalid, "Açıklama boş olamaz", false, CurrencyCode: currencyCode));
                invalidCount++;
                continue;
            }

            if (rawDesc.Length > 200)
                rawDesc = rawDesc[..200];

            if (!TryResolveAmountAndType(cells, mapping, rawType, out var type, out var amount, out var amountError))
            {
                rows.Add(new TransactionImportRow(lineNumber, parsedDate, "Gider", rawDesc, 0m, string.Empty,
                    ImportRowStatus.Invalid, amountError, false, CurrencyCode: currencyCode));
                invalidCount++;
                continue;
            }

            string category;
            string? matchedKeyword = null;
            string? suggestedTag = null;
            if (!string.IsNullOrWhiteSpace(rawCategory))
            {
                category = rawCategory.Length > 60 ? rawCategory[..60] : rawCategory;
                var (_, kw, autoTag) = CategoryRuleStore.ResolveRuleMatch(rawDesc, type, customRules);
                matchedKeyword = kw;
                suggestedTag = autoTag;
            }
            else
            {
                (category, matchedKeyword, suggestedTag) = CategoryRuleStore.ResolveRuleMatch(rawDesc, type, customRules);
            }

            var hash = ComputeTransactionHash(parsedDate, type, amount, rawDesc);
            if (!knownHashes.Add(hash))
            {
                rows.Add(new TransactionImportRow(lineNumber, parsedDate, type, rawDesc, amount, category,
                    ImportRowStatus.Duplicate, "Olası mükerrer kayıt (mevcut işlem veya dosya içi tekrar)", false,
                    matchedKeyword, currencyCode, hash, suggestedTag));
                duplicateCount++;
                continue;
            }

            rows.Add(new TransactionImportRow(lineNumber, parsedDate, type, rawDesc, amount, category,
                ImportRowStatus.Ready, null, true, matchedKeyword, currencyCode, hash, suggestedTag));
            readyCount++;
        }

        return new TransactionImportPreview(rows, readyCount, duplicateCount, invalidCount);
    }

    internal int CommitSelectedRows(
        FinanceDatabase database,
        int workspaceId,
        IEnumerable<TransactionImportRow> selectedRows,
        int? accountId)
        => new TransactionImportService().CommitImport(database, workspaceId, selectedRows, accountId);

    internal static string ComputeTransactionHash(DateTime date, string type, decimal amount, string description)
    {
        var fp = TransactionImportService.Fingerprint(date, type, amount, description);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(fp));
        return Convert.ToHexString(digest.AsSpan(0, 8));
    }

    internal static string ReadFileSmartEncoding(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var bytes = File.ReadAllBytes(filePath);
        return DecodeSmartText(bytes);
    }

    internal static string DecodeSmartText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes[3..]);

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                var b = bytes[i];
                chars[i] = b < 0x80 ? (char)b : Windows1254UpperMap[b - 0x80];
            }
            return new string(chars);
        }
    }

    private static bool TryResolveAmountAndType(
        IReadOnlyList<string> cells,
        CsvColumnMapping mapping,
        string rawType,
        out string type,
        out decimal amount,
        out string error)
    {
        if (mapping.DebitColumn.HasValue || mapping.CreditColumn.HasValue)
        {
            var rawDebit = mapping.DebitColumn.HasValue ? Cell(cells, mapping.DebitColumn.Value) : string.Empty;
            var rawCredit = mapping.CreditColumn.HasValue ? Cell(cells, mapping.CreditColumn.Value) : string.Empty;

            var hasDebit = CsvStatementParser.TryParseSignedAmount(rawDebit, out var debitVal) && debitVal != 0m;
            var hasCredit = CsvStatementParser.TryParseSignedAmount(rawCredit, out var creditVal) && creditVal != 0m;

            if (hasDebit && !hasCredit)
            {
                type = "Gider";
                amount = Math.Abs(debitVal);
                error = string.Empty;
                return true;
            }
            if (hasCredit && !hasDebit)
            {
                type = "Gelir";
                amount = Math.Abs(creditVal);
                error = string.Empty;
                return true;
            }
            if (hasDebit && hasCredit)
            {
                var net = Math.Abs(creditVal) - Math.Abs(debitVal);
                if (net == 0m)
                {
                    type = "Gider";
                    amount = 0m;
                    error = "Borç ve alacak tutarları sıfır net veriyor";
                    return false;
                }
                type = net > 0m ? "Gelir" : "Gider";
                amount = Math.Abs(net);
                error = string.Empty;
                return true;
            }
        }

        var rawAmount = Cell(cells, mapping.AmountColumn);
        if (!CsvStatementParser.TryParseSignedAmount(rawAmount, out var signedAmount) || signedAmount == 0m)
        {
            type = "Gider";
            amount = 0m;
            error = $"Geçersiz tutar: '{rawAmount}'";
            return false;
        }

        type = ResolveType(rawType, signedAmount);
        amount = Math.Abs(signedAmount);
        error = string.Empty;
        return true;
    }

    private static string ResolveType(string rawType, decimal signedAmount)
    {
        var t = (rawType ?? string.Empty).Trim();
        if (t.Equals("Gelir", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Alacak", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Income", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Credit", StringComparison.OrdinalIgnoreCase)
            || t.Equals("+", StringComparison.Ordinal))
            return "Gelir";

        if (t.Equals("Gider", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Borç", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Borc", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Expense", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Debit", StringComparison.OrdinalIgnoreCase)
            || t.Equals("-", StringComparison.Ordinal))
            return "Gider";

        return signedAmount > 0m ? "Gelir" : "Gider";
    }

    private static string NormalizeCurrency(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "TRY";
        var cleaned = raw.Trim().ToUpperInvariant() switch
        {
            "₺" or "TL" => "TRY",
            "$" => "USD",
            "€" => "EUR",
            "£" => "GBP",
            var s when s.Length == 3 && s.All(char.IsAsciiLetter) => s,
            _ => "TRY"
        };
        return cleaned;
    }

    private static string Cell(IReadOnlyList<string> row, int index) =>
        index >= 0 && index < row.Count ? row[index] : string.Empty;
}
