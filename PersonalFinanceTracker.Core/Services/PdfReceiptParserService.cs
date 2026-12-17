using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace PersonalFinanceTracker.Core;

internal sealed record ParsedReceiptDraft(
    bool Success,
    DateTime? Date,
    decimal? Amount,
    string CurrencyCode,
    string Description,
    string SuggestedCategory,
    IReadOnlyList<string> SuggestedTags,
    string SuggestedTransactionType,
    double ConfidenceScore,
    string ExtractedTextPreview,
    string StatusMessage);

/// <summary>
/// Pure-managed PDF text extractor and e-Invoice / bank receipt smart field parser
/// with zero native or external NuGet dependencies (100% PublishSingleFile compatible).
/// </summary>
internal sealed class PdfReceiptParserService
{
    internal const int MaxPdfBytes = 15 * 1024 * 1024;
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly Regex EncryptMarkerRegex = new(@"/Encrypt\b", RegexOptions.Compiled);
    private static readonly Regex BfCharBlockRegex = new(@"beginbfchar\s*(?<body>[\s\S]*?)\s*endbfchar", RegexOptions.Compiled);
    private static readonly Regex BfRangeBlockRegex = new(@"beginbfrange\s*(?<body>[\s\S]*?)\s*endbfrange", RegexOptions.Compiled);
    private static readonly Regex HexPairRegex = new(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>", RegexOptions.Compiled);
    private static readonly Regex RangeEntryRegex = new(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(?:<([0-9A-Fa-f]+)>|\[(?<arr>[^\]]+)\])", RegexOptions.Compiled);

    private static readonly string[] HighPriorityAmountLabels =
    [
        "ÖDENECEK TUTAR",
        "ODENECEK TUTAR",
        "GENEL TOPLAM",
        "ÖDENECEK NET TUTAR",
        "ODENECEK NET TUTAR",
        "FATURA TUTARI",
        "İŞLEM TUTARI",
        "ISLEM TUTARI",
        "TOPLAM TUTAR",
        "GRAND TOTAL",
        "AMOUNT DUE",
        "TOTAL AMOUNT",
        "NET TOTAL",
        "TOPLAM",
        "TUTAR",
        "TOTAL"
    ];

    private static readonly string[] DateLabelPrefixes =
    [
        "FATURA TARİHİ",
        "FATURA TARIHI",
        "DÜZENLEME TARİHİ",
        "DUZENLEME TARIHI",
        "İŞLEM TARİHİ",
        "ISLEM TARIHI",
        "VALÖR TARİHİ",
        "VALOR TARIHI",
        "INVOICE DATE",
        "TRANSACTION DATE",
        "TARİH",
        "TARIH",
        "DATE"
    ];

    private static readonly string[] MerchantLabelPrefixes =
    [
        "SATICI",
        "FİRMA",
        "FIRMA",
        "ÜNVAN",
        "UNVAN",
        "ALICI",
        "GÖNDEREN",
        "GONDEREN",
        "AÇIKLAMA",
        "ACIKLAMA",
        "MERCHANT",
        "VENDOR",
        "DESCRIPTION"
    ];

    internal ParsedReceiptDraft ParseFile(string pdfPath, IReadOnlyList<CategoryRule>? customRules = null)
    {
        if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
            return Failure("Seçilen PDF dosyası bulunamadı.");

        if (!string.Equals(Path.GetExtension(pdfPath), ".pdf", StringComparison.OrdinalIgnoreCase))
            return Failure("Yalnızca .pdf uzantılı e-Fatura veya banka dekontu dosyaları taranabilir.");

        var info = new FileInfo(pdfPath);
        if (info.Length == 0)
            return Failure("Seçilen PDF dosyası boş.");
        if (info.Length > MaxPdfBytes)
            return Failure($"PDF dosyası 15 MB sınırını aşıyor ({info.Length / (1024d * 1024d):0.##} MB).");

        var bytes = File.ReadAllBytes(pdfPath);
        return ParseBytes(bytes, Path.GetFileName(pdfPath), customRules);
    }

    internal ParsedReceiptDraft ParseBytes(
        byte[] pdfBytes,
        string? fileName = null,
        IReadOnlyList<CategoryRule>? customRules = null)
    {
        if (pdfBytes is null || pdfBytes.Length < 8)
            return Failure("Geçersiz veya çok kısa PDF verisi.");

        if (pdfBytes.Length > MaxPdfBytes)
            return Failure("PDF verisi 15 MB sınırını aşıyor.");

        var headerScanLen = Math.Min(pdfBytes.Length, 1024);
        var headerAscii = Encoding.ASCII.GetString(pdfBytes, 0, headerScanLen);
        if (!headerAscii.Contains("%PDF-", StringComparison.Ordinal))
            return Failure("Dosya geçerli bir %PDF- başlığı taşımıyor (bozuk veya desteklenmeyen biçim).");

        var rawLatin1 = Encoding.Latin1.GetString(pdfBytes);
        if (EncryptMarkerRegex.IsMatch(rawLatin1))
            return Failure("Şifreli (/Encrypt) PDF dosyaları otomatik taranamıyor.");

        string extracted;
        try
        {
            extracted = ExtractTextFromPdfBytes(pdfBytes, rawLatin1);
        }
        catch
        {
            return Failure("PDF içeriği ayrıştırılırken beklenmeyen bir biçim hatası oluştu.");
        }

        if (string.IsNullOrWhiteSpace(extracted))
        {
            return Failure("PDF içinde okunabilir metin katmanı bulunamadı (taranmış görsel veya salt vektör olabilir).");
        }

        return ParseText(extracted, customRules, fileName);
    }

    internal ParsedReceiptDraft ParseText(
        string extractedText,
        IReadOnlyList<CategoryRule>? customRules = null,
        string? fileName = null)
    {
        if (string.IsNullOrWhiteSpace(extractedText))
            return Failure("PDF içinde okunabilir metin katmanı bulunamadı.");

        var normalizedText = NormalizeWhitespaceLines(extractedText);
        var lines = normalizedText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var currency = DetectCurrency(normalizedText);
        var (amount, foundLabeledAmount) = ExtractBestAmount(lines, normalizedText);
        var (date, foundLabeledDate) = ExtractBestDate(lines, normalizedText);
        var txType = DetectTransactionType(normalizedText);
        var description = ExtractDescription(lines, fileName);

        var rules = customRules ?? [];
        var matchText = string.Concat(description, " ", normalizedText);
        var (suggestedCategory, matchedKeyword, autoTag) = CategoryRuleStore.ResolveRuleMatch(matchText, txType, rules);

        var tags = BuildSuggestedTags(normalizedText, autoTag);
        var preview = normalizedText.Length <= 320 ? normalizedText : normalizedText[..320].TrimEnd() + "...";

        var confidence = 0.25d;
        if (amount.HasValue) confidence += foundLabeledAmount ? 0.35d : 0.20d;
        if (date.HasValue) confidence += foundLabeledDate ? 0.20d : 0.10d;
        if (!string.IsNullOrWhiteSpace(description)) confidence += 0.10d;
        if (!string.IsNullOrWhiteSpace(matchedKeyword)) confidence += 0.10d;
        confidence = Math.Round(Math.Clamp(confidence, 0d, 1d), 2);

        var statusParts = new List<string>();
        if (amount.HasValue)
            statusParts.Add($"Tutar: {amount.Value.ToString("N2", Tr)} {currency}");
        if (date.HasValue)
            statusParts.Add($"Tarih: {date.Value:dd.MM.yyyy}");
        statusParts.Add($"Kategori: {suggestedCategory}");
        if (tags.Count > 0)
            statusParts.Add($"Etiket: {string.Join(" ", tags)}");

        return new ParsedReceiptDraft(
            Success: true,
            Date: date,
            Amount: amount,
            CurrencyCode: currency,
            Description: description,
            SuggestedCategory: suggestedCategory,
            SuggestedTags: tags,
            SuggestedTransactionType: txType,
            ConfidenceScore: confidence,
            ExtractedTextPreview: preview,
            StatusMessage: $"PDF tarandı ({confidence:P0} güven) · {string.Join(" · ", statusParts)}");
    }

    private static string ExtractTextFromPdfBytes(byte[] pdfBytes, string rawLatin1)
    {
        var decodedStreams = ExtractDecodedStreams(pdfBytes, rawLatin1);
        var cMap = BuildToUnicodeMap(decodedStreams);
        var sb = new StringBuilder();

        foreach (var streamBytes in decodedStreams)
        {
            var streamText = Encoding.Latin1.GetString(streamBytes);
            if (!streamText.Contains("BT", StringComparison.Ordinal))
                continue;

            ExtractTextBlocks(streamText, cMap, sb);
        }

        // Fallback if uncompressed text blocks live directly outside stream wrappers
        if (sb.Length == 0 && rawLatin1.Contains("BT", StringComparison.Ordinal))
        {
            ExtractTextBlocks(rawLatin1, cMap, sb);
        }

        return sb.ToString().Trim();
    }

    private static List<byte[]> ExtractDecodedStreams(byte[] pdfBytes, string rawLatin1)
    {
        var result = new List<byte[]>();
        var searchPos = 0;

        while (searchPos < rawLatin1.Length)
        {
            var streamIdx = rawLatin1.IndexOf("stream", searchPos, StringComparison.Ordinal);
            if (streamIdx < 0)
                break;

            var dictStart = Math.Max(0, streamIdx - 512);
            var dictSnippet = rawLatin1[dictStart..streamIdx];
            var isFlate = dictSnippet.Contains("/FlateDecode", StringComparison.Ordinal) || dictSnippet.Contains("/Fl", StringComparison.Ordinal);

            var dataStart = streamIdx + "stream".Length;
            if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == (byte)'\r')
                dataStart++;
            if (dataStart < pdfBytes.Length && pdfBytes[dataStart] == (byte)'\n')
                dataStart++;
            else
            {
                // Valid PDF requires EOL right after "stream"; skip false matches inside comments/literals
                searchPos = streamIdx + 6;
                continue;
            }

            var endIdx = rawLatin1.IndexOf("endstream", dataStart, StringComparison.Ordinal);
            if (endIdx < 0)
                break;

            var dataEnd = endIdx;
            if (dataEnd > dataStart && pdfBytes[dataEnd - 1] == (byte)'\n') dataEnd--;
            if (dataEnd > dataStart && pdfBytes[dataEnd - 1] == (byte)'\r') dataEnd--;

            var length = Math.Max(0, dataEnd - dataStart);
            if (length > 0)
            {
                var slice = pdfBytes.AsSpan(dataStart, length);
                if (isFlate || LooksLikeZlib(slice))
                {
                    var decompressed = TryDecompressZlibOrDeflate(slice);
                    if (decompressed is not null)
                        result.Add(decompressed);
                }
                else
                {
                    result.Add(slice.ToArray());
                }
            }

            searchPos = endIdx + "endstream".Length;
        }

        return result;
    }

    private static bool LooksLikeZlib(ReadOnlySpan<byte> data)
        => data.Length >= 2 && data[0] == 0x78 && data[1] is 0x01 or 0x5E or 0x9C or 0xDA;

    private static byte[]? TryDecompressZlibOrDeflate(ReadOnlySpan<byte> compressed)
    {
        try
        {
            using var ms = new MemoryStream(compressed.ToArray());
            using var z = new ZLibStream(ms, CompressionMode.Decompress);
            using var output = new MemoryStream();
            z.CopyTo(output);
            return output.ToArray();
        }
        catch
        {
            try
            {
                using var ms = new MemoryStream(compressed.ToArray());
                using var d = new DeflateStream(ms, CompressionMode.Decompress);
                using var output = new MemoryStream();
                d.CopyTo(output);
                return output.ToArray();
            }
            catch
            {
                return null;
            }
        }
    }

    private static Dictionary<int, string> BuildToUnicodeMap(IReadOnlyList<byte[]> streams)
    {
        var map = new Dictionary<int, string>();
        foreach (var stream in streams)
        {
            var text = Encoding.Latin1.GetString(stream);
            if (!text.Contains("beginbfchar", StringComparison.Ordinal) &&
                !text.Contains("beginbfrange", StringComparison.Ordinal))
                continue;

            foreach (Match block in BfCharBlockRegex.Matches(text))
            {
                foreach (Match pair in HexPairRegex.Matches(block.Groups["body"].Value))
                {
                    if (int.TryParse(pair.Groups[1].Value, NumberStyles.HexNumber, Inv, out var code))
                    {
                        var mapped = DecodeHexUnicode(pair.Groups[2].Value);
                        if (mapped.Length > 0)
                            map[code] = mapped;
                    }
                }
            }

            foreach (Match block in BfRangeBlockRegex.Matches(text))
            {
                foreach (Match entry in RangeEntryRegex.Matches(block.Groups["body"].Value))
                {
                    if (!int.TryParse(entry.Groups[1].Value, NumberStyles.HexNumber, Inv, out var startCode) ||
                        !int.TryParse(entry.Groups[2].Value, NumberStyles.HexNumber, Inv, out var endCode) ||
                        endCode < startCode || endCode - startCode > 512)
                        continue;

                    if (entry.Groups[3].Success)
                    {
                        if (!int.TryParse(entry.Groups[3].Value, NumberStyles.HexNumber, Inv, out var dstCode))
                            continue;
                        for (var c = startCode; c <= endCode; c++)
                        {
                            map[c] = char.ConvertFromUtf32(dstCode + (c - startCode));
                        }
                    }
                    else if (entry.Groups["arr"].Success)
                    {
                        var hexTokens = Regex.Matches(entry.Groups["arr"].Value, @"<([0-9A-Fa-f]+)>");
                        for (var i = 0; i < hexTokens.Count && startCode + i <= endCode; i++)
                        {
                            var mapped = DecodeHexUnicode(hexTokens[i].Groups[1].Value);
                            if (mapped.Length > 0)
                                map[startCode + i] = mapped;
                        }
                    }
                }
            }
        }

        return map;
    }

    private static string DecodeHexUnicode(string hex)
    {
        if (hex.Length % 2 != 0)
            hex += "0";
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, Inv);

        return bytes.Length >= 2 && bytes.Length % 2 == 0
            ? Encoding.BigEndianUnicode.GetString(bytes)
            : Encoding.Latin1.GetString(bytes);
    }

    private static void ExtractTextBlocks(string content, IReadOnlyDictionary<int, string> cMap, StringBuilder output)
    {
        var i = 0;
        var inTextBlock = false;
        var currentLine = new StringBuilder();

        while (i < content.Length)
        {
            if (!inTextBlock)
            {
                var bt = FindOperator(content, "BT", i);
                if (bt < 0)
                    break;
                inTextBlock = true;
                i = bt + 2;
                continue;
            }

            SkipWhitespace(content, ref i);
            if (i >= content.Length)
                break;

            var ch = content[i];
            if (ch == '(')
            {
                var literal = ReadLiteralString(content, ref i);
                SkipWhitespace(content, ref i);
                if (MatchesOperator(content, i, "Tj"))
                {
                    currentLine.Append(literal);
                    i += 2;
                }
                else if (i < content.Length && (content[i] == '\'' || content[i] == '"'))
                {
                    FlushLine(currentLine, output);
                    currentLine.Append(literal);
                    i++;
                }
                continue;
            }

            if (ch == '<' && i + 1 < content.Length && content[i + 1] != '<')
            {
                var hex = ReadHexString(content, ref i, cMap);
                SkipWhitespace(content, ref i);
                if (MatchesOperator(content, i, "Tj"))
                {
                    currentLine.Append(hex);
                    i += 2;
                }
                continue;
            }

            if (ch == '[')
            {
                var arrayText = ReadTextArray(content, ref i, cMap);
                SkipWhitespace(content, ref i);
                if (MatchesOperator(content, i, "TJ"))
                {
                    currentLine.Append(arrayText);
                    i += 2;
                }
                continue;
            }

            if (MatchesOperator(content, i, "ET"))
            {
                FlushLine(currentLine, output);
                inTextBlock = false;
                i += 2;
                continue;
            }

            if (MatchesOperator(content, i, "Td") ||
                MatchesOperator(content, i, "TD") ||
                MatchesOperator(content, i, "T*") ||
                MatchesOperator(content, i, "Tm"))
            {
                FlushLine(currentLine, output);
                i += 2;
                continue;
            }

            i++;
        }

        FlushLine(currentLine, output);
    }

    private static string ReadTextArray(string content, ref int i, IReadOnlyDictionary<int, string> cMap)
    {
        var sb = new StringBuilder();
        i++; // skip '['
        while (i < content.Length && content[i] != ']')
        {
            var ch = content[i];
            if (ch == '(')
            {
                sb.Append(ReadLiteralString(content, ref i));
            }
            else if (ch == '<' && i + 1 < content.Length && content[i + 1] != '<')
            {
                sb.Append(ReadHexString(content, ref i, cMap));
            }
            else if (ch == '-' || char.IsDigit(ch))
            {
                var start = i;
                while (i < content.Length && (content[i] == '-' || content[i] == '.' || char.IsDigit(content[i])))
                    i++;
                if (double.TryParse(content.AsSpan(start, i - start), NumberStyles.Float, Inv, out var kerning) && kerning < -180d)
                    sb.Append(' ');
            }
            else
            {
                i++;
            }
        }
        if (i < content.Length && content[i] == ']')
            i++;
        return sb.ToString();
    }

    private static string ReadLiteralString(string content, ref int i)
    {
        i++; // skip '('
        var bytes = new List<byte>();
        var depth = 1;

        while (i < content.Length && depth > 0)
        {
            var c = content[i++];
            if (c == '\\' && i < content.Length)
            {
                var esc = content[i++];
                switch (esc)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add((byte)'\b'); break;
                    case 'f': bytes.Add((byte)'\f'); break;
                    case '(': bytes.Add((byte)'('); break;
                    case ')': bytes.Add((byte)')'); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    case '\r':
                        if (i < content.Length && content[i] == '\n') i++;
                        break;
                    case '\n':
                        break;
                    default:
                        if (esc is >= '0' and <= '7')
                        {
                            var oct = new StringBuilder();
                            oct.Append(esc);
                            for (var k = 0; k < 2 && i < content.Length && content[i] is >= '0' and <= '7'; k++)
                                oct.Append(content[i++]);
                            bytes.Add((byte)Convert.ToInt32(oct.ToString(), 8));
                        }
                        else
                        {
                            bytes.Add((byte)esc);
                        }
                        break;
                }
            }
            else if (c == '(')
            {
                depth++;
                bytes.Add((byte)'(');
            }
            else if (c == ')')
            {
                depth--;
                if (depth > 0)
                    bytes.Add((byte)')');
            }
            else
            {
                bytes.Add((byte)c);
            }
        }

        var raw = bytes.ToArray();
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);

        return SmartCsvImportService.DecodeSmartText(raw);
    }

    private static string ReadHexString(string content, ref int i, IReadOnlyDictionary<int, string> cMap)
    {
        i++; // skip '<'
        var hex = new StringBuilder();
        while (i < content.Length && content[i] != '>')
        {
            var c = content[i++];
            if (Uri.IsHexDigit(c))
                hex.Append(c);
        }
        if (i < content.Length && content[i] == '>')
            i++;

        var h = hex.ToString();
        if (h.Length == 0)
            return string.Empty;
        if (h.Length % 2 != 0)
            h += "0";

        var bytes = new byte[h.Length / 2];
        for (var idx = 0; idx < bytes.Length; idx++)
            bytes[idx] = byte.Parse(h.AsSpan(idx * 2, 2), NumberStyles.HexNumber, Inv);

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        if (cMap.Count > 0)
        {
            var sb = new StringBuilder();
            if (bytes.Length >= 2 && bytes.Length % 2 == 0)
            {
                var matchedTwoByte = true;
                for (var p = 0; p < bytes.Length; p += 2)
                {
                    var code = (bytes[p] << 8) | bytes[p + 1];
                    if (cMap.TryGetValue(code, out var ch))
                        sb.Append(ch);
                    else
                    {
                        matchedTwoByte = false;
                        break;
                    }
                }
                if (matchedTwoByte)
                    return sb.ToString();
            }

            sb.Clear();
            foreach (var b in bytes)
            {
                sb.Append(cMap.TryGetValue(b, out var ch) ? ch : (char)b);
            }
            return sb.ToString();
        }

        return SmartCsvImportService.DecodeSmartText(bytes);
    }

    private static int FindOperator(string s, string op, int start)
    {
        var idx = start;
        while (idx < s.Length)
        {
            var found = s.IndexOf(op, idx, StringComparison.Ordinal);
            if (found < 0) return -1;
            if (IsOperatorBoundary(s, found, op.Length))
                return found;
            idx = found + op.Length;
        }
        return -1;
    }

    private static bool MatchesOperator(string s, int index, string op)
    {
        if (index + op.Length > s.Length) return false;
        if (!s.AsSpan(index, op.Length).SequenceEqual(op)) return false;
        return IsOperatorBoundary(s, index, op.Length);
    }

    private static bool IsOperatorBoundary(string s, int index, int len)
    {
        var beforeOk = index == 0 || char.IsWhiteSpace(s[index - 1]) || s[index - 1] is ')' or ']' or '>' or '/';
        var afterIdx = index + len;
        var afterOk = afterIdx >= s.Length || char.IsWhiteSpace(s[afterIdx]) || s[afterIdx] is '(' or '[' or '<' or '/' or ')';
        return beforeOk && afterOk;
    }

    private static void SkipWhitespace(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i]))
            i++;
    }

    private static void FlushLine(StringBuilder currentLine, StringBuilder output)
    {
        if (currentLine.Length == 0) return;
        var line = currentLine.ToString().Trim();
        currentLine.Clear();
        if (line.Length > 0)
            output.AppendLine(line);
    }

    private static string NormalizeWhitespaceLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            var collapsed = Regex.Replace(raw.Trim(), @"\s{2,}", " ");
            if (collapsed.Length > 0)
                sb.AppendLine(collapsed);
        }
        return sb.ToString().Trim();
    }

    private static string DetectCurrency(string text)
    {
        if (Regex.IsMatch(text, @"\bUSD\b|\$", RegexOptions.IgnoreCase)) return "USD";
        if (Regex.IsMatch(text, @"\bEUR\b|€", RegexOptions.IgnoreCase)) return "EUR";
        if (Regex.IsMatch(text, @"\bGBP\b|£", RegexOptions.IgnoreCase)) return "GBP";
        return "TRY";
    }

    private static (decimal? Amount, bool Labeled) ExtractBestAmount(string[] lines, string fullText)
    {
        foreach (var label in HighPriorityAmountLabels)
        {
            foreach (var line in lines)
            {
                if (Tr.CompareInfo.IndexOf(line, label, CompareOptions.IgnoreCase) < 0)
                    continue;
                if (TryExtractDecimalFromText(line, out var parsed) && parsed > 0m)
                    return (parsed, true);
            }
        }

        // Currency-tagged amounts across full text
        var currencyMatch = Regex.Matches(fullText, @"(?<num>\d{1,3}(?:[.,]\d{3})*(?:[.,]\d{2})|\d+(?:[.,]\d{1,2})?)\s*(?:TL|TRY|USD|EUR|GBP|₺|\$|€|£)", RegexOptions.IgnoreCase);
        var candidates = new List<decimal>();
        foreach (Match m in currencyMatch)
        {
            if (TryParseFlexibleAmount(m.Groups["num"].Value, out var val) && val > 0m)
                candidates.Add(val);
        }

        if (candidates.Count > 0)
            return (candidates.Max(), false);

        return (null, false);
    }

    private static bool TryExtractDecimalFromText(string text, out decimal value)
    {
        var matches = Regex.Matches(text, @"\d{1,3}(?:[.,]\d{3})*(?:[.,]\d{2})|\d+[.,]\d{1,2}|\d{2,}");
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            if (TryParseFlexibleAmount(matches[i].Value, out value) && value > 0m && value < 100_000_000m)
                return true;
        }
        value = 0m;
        return false;
    }

    internal static bool TryParseFlexibleAmount(string raw, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var s = raw.Trim();
        var hasDot = s.Contains('.');
        var hasComma = s.Contains(',');

        if (hasDot && hasComma)
        {
            if (s.LastIndexOf(',') > s.LastIndexOf('.'))
                s = s.Replace(".", string.Empty).Replace(',', '.');
            else
                s = s.Replace(",", string.Empty);
        }
        else if (hasComma)
        {
            var afterComma = s[(s.LastIndexOf(',') + 1)..];
            if (afterComma.Length <= 2)
                s = s.Replace(',', '.');
            else
                s = s.Replace(",", string.Empty);
        }
        else if (hasDot)
        {
            var parts = s.Split('.');
            if (parts.Length > 2 || (parts.Length == 2 && parts[1].Length == 3))
                s = s.Replace(".", string.Empty);
        }

        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint, Inv, out amount);
    }

    private static (DateTime? Date, bool Labeled) ExtractBestDate(string[] lines, string fullText)
    {
        foreach (var label in DateLabelPrefixes)
        {
            foreach (var line in lines)
            {
                if (Tr.CompareInfo.IndexOf(line, label, CompareOptions.IgnoreCase) < 0)
                    continue;
                if (TryExtractDateFromText(line, out var dt))
                    return (dt, true);
            }
        }

        if (TryExtractDateFromText(fullText, out var anyDate))
            return (anyDate, false);

        return (null, false);
    }

    private static bool TryExtractDateFromText(string text, out DateTime date)
    {
        var iso = Regex.Match(text, @"\b(20\d{2})-(0[1-9]|1[0-2])-(0[1-9]|[12]\d|3[01])\b");
        if (iso.Success && DateTime.TryParseExact(iso.Value, "yyyy-MM-dd", Inv, DateTimeStyles.None, out date))
            return true;

        var dmy = Regex.Match(text, @"\b(0?[1-9]|[12]\d|3[01])[./-](0?[1-9]|1[0-2])[./-](20\d{2})\b");
        if (dmy.Success)
        {
            var norm = dmy.Value.Replace('/', '.').Replace('-', '.');
            if (DateTime.TryParseExact(norm, ["dd.MM.yyyy", "d.M.yyyy"], Inv, DateTimeStyles.None, out date))
                return true;
        }

        date = default;
        return false;
    }

    private static string DetectTransactionType(string text)
    {
        if (Regex.IsMatch(text, @"\b(GELEN HAVALE|GELEN EFT|ALACAK DEKONTU|MAAŞ ÖDEMESİ|MAAS ODEMESI|İADE\w*|IADE\w*|INCOMING TRANSFER|REFUND)\b", RegexOptions.IgnoreCase))
            return "Gelir";
        return "Gider";
    }

    private static string ExtractDescription(string[] lines, string? fileName)
    {
        foreach (var prefix in MerchantLabelPrefixes)
        {
            foreach (var line in lines)
            {
                var idx = Tr.CompareInfo.IndexOf(line, prefix, CompareOptions.IgnoreCase);
                if (idx < 0) continue;

                var colon = line.IndexOf(':', idx);
                var candidate = (colon >= 0 ? line[(colon + 1)..] : line[(idx + prefix.Length)..]).Trim(' ', ':', '-', '\t');
                if (candidate.Length >= 3 && !Regex.IsMatch(candidate, @"^\d+([.,]\d+)?$"))
                    return TrimDescription(candidate);
            }
        }

        foreach (var line in lines)
        {
            if (line.Length < 4) continue;
            if (Regex.IsMatch(line, @"^(E-?ARŞİV|E-?FATURA|DEKONT|TARİH|SAAT|IBAN|TCKN|VKN|ETTN|PAGE|SAYFA)\b", RegexOptions.IgnoreCase))
                continue;
            if (Regex.IsMatch(line, @"^TR\d{2}\s*\d+", RegexOptions.IgnoreCase))
                continue;
            return TrimDescription(line);
        }

        return string.IsNullOrWhiteSpace(fileName)
            ? "PDF Belge İşlemi"
            : TrimDescription(Path.GetFileNameWithoutExtension(fileName));
    }

    private static string TrimDescription(string value)
    {
        var clean = Regex.Replace(value.Trim(), @"\s+", " ");
        return clean.Length > 120 ? clean[..120].TrimEnd() : clean;
    }

    private static IReadOnlyList<string> BuildSuggestedTags(string normalizedText, string? ruleAutoTag)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var norm = TransactionTagStore.NormalizeTag(raw);
            if (seen.Add(norm))
                tags.Add(norm);
        }

        TryAdd(ruleAutoTag);

        if (Regex.IsMatch(normalizedText, @"e-?fatura|e-?arşiv|e-?arsiv|fatura\s*no|invoice", RegexOptions.IgnoreCase))
            TryAdd("#e-fatura");
        if (Regex.IsMatch(normalizedText, @"\b(dekont|havale|eft|fast|iban|receipt)\b", RegexOptions.IgnoreCase))
            TryAdd("#dekont");

        return tags;
    }

    private static ParsedReceiptDraft Failure(string message)
        => new(false, null, null, "TRY", string.Empty, "Diğer", [], "Gider", 0d, string.Empty, message);
}
