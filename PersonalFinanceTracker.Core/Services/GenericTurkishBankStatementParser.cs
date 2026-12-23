using System.Text.RegularExpressions;

namespace PersonalFinanceTracker.Core;

internal partial class BaseCoordinateBankStatementParser : IBankStatementParser
{
    private static readonly string[] ContractPageKeywords =
    [
        "SOZLESME",
        "AKDI FAIZ",
        "GECIKME FAIZI",
        "FAIZ ORANLARI",
        "GENEL BILGILENDIRME",
        "ONEMLI BILGILENDIRME",
        "YASAL UYARI",
        "NAKİT AVANS FAIZ",
        "NAKIT AVANS FAIZ",
        "KKDF VE BSMV ORANLARI"
    ];

    private static readonly string[] SummaryIgnoreKeywords =
    [
        "BIR ONCEKI HESAP OZETI",
        "ONCEKI HESAP OZETI",
        "ONCEKI BAKIYE",
        "HESAP OZETI BORCU",
        "DONEM BORCU",
        "ASGARI ODEME",
        "AYLIK TAKSITLI BORC",
        "KALAN TAKSITLI BORC",
        "GENEL TOPLAM",
        "ARA TOPLAM",
        "DEVREDEN BAKIYE",
        "MAXIPUAN",
        "TOPLAM PUAN",
        "KULLANILABILIR LIMIT",
        "MUSTERI LIMITI",
        "KART LIMITI",
        "SON ODEME TARIHI",
        "HESAP KESIM TARIHI",
        "EKSTRE TARIHI"
    ];

    private static readonly string[] PaymentKeywords =
    [
        "HESAPTAN AKTARIM",
        "KK BORC ODEME",
        "KREDI KARTI ODEME",
        "BORC ODEME",
        "OTOMATIK ODEME",
        "KART ODEMESI",
        "TAHSILAT"
    ];

    private static readonly string[] RefundKeywords =
    [
        "IADE",
        "IPTAL",
        "TAKSIT IADESI",
        "GERI ODEME",
        "REFUND",
        "REVERSAL",
        "CASHBACK"
    ];

    [GeneratedRegex(@"(\d{1,3}(?:[.,]\d{2})?)\s*(USD|EUR|GBP|CHF|JPY|TRY|TL)\s*(SATIS|SATIŞ|HARCAMA|IADE|İADE)?", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ForeignAmountRegex();

    [GeneratedRegex(@"(\d{1,2})\s*/\s*(\d{1,2})\s*(?:taksid[iı]|taksit)(?:\s*\(\s*(?:toplam[:\s]*)?([\d.,]+)\s*(?:TL|TRY|₺)?\s*\))?", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InstallmentRegex();

    [GeneratedRegex(@"(?:\*{4}|X{4}|x{4})[\s-]*(\d{4})\b", RegexOptions.Compiled)]
    private static partial Regex MaskedCardLast4Regex();

    [GeneratedRegex(@"^[-+]?\s*(?:\d{1,3}(?:\.\d{3})+|\d+)(?:,\d{1,2})?\s*(?:TL|TRY|₺)?[-+AB]?$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex StandaloneTurkishAmountRegex();

    [GeneratedRegex(@"\b(?:0?[1-9]|[12]\d|3[01])[./-](?:0?[1-9]|1[0-2])[./-](?:20\d{2})\b", RegexOptions.Compiled)]
    private static partial Regex DateTokenRegex();

    public virtual string BankName => "Genel Türkçe Banka Ekstresi";
    public virtual int Priority => 10;

    public virtual bool CanParse(IReadOnlyList<PdfTextWord> allWords)
    {
        if (allWords.Count == 0)
            return false;

        var dateCount = allWords.Count(w => StatementTextNormalizer.TryParseTurkishDate(w.Text, out _));
        return dateCount >= 1;
    }

    public BankStatementParseResult Parse(IReadOnlyList<PdfTextWord> allWords)
    {
        if (allWords.Count == 0)
        {
            return new BankStatementParseResult(
                BankName, null, null, null, null, null, null,
                0m, 0m, null, false, string.Empty, [], 0, 0, 0,
                ["PDF içinde okunabilir metin katmanı bulunamadı."]);
        }

        var pages = allWords
            .GroupBy(w => w.PageNumber)
            .OrderBy(g => g.Key)
            .ToList();

        var totalPages = pages.Count;
        var parsedPages = 0;
        var skippedSummaryCount = 0;
        decimal? statementTotalDebt = null;
        decimal? previousBalance = null;
        decimal? monthlyInstDebt = null;
        decimal? remainingInstDebt = null;
        DateTime? headerPeriodStart = null;
        DateTime? headerPeriodEnd = null;
        var maskedLast4 = string.Empty;
        var warnings = new List<string>();
        var items = new List<BankStatementLineItem>();

        foreach (var pageGroup in pages)
        {
            var pageWords = pageGroup.ToList();
            var pageWidth = Math.Max(400d, pageWords.Max(w => w.Right));
            var lines = CoordinateLineClusterer.ClusterPageLines(pageWords, yTolerance: 3.5d);
            if (lines.Count == 0)
                continue;

            var pageMatchText = string.Join(" ", lines.Select(l => l.MatchText));

            // Capture masked last 4 digits only (never full PAN or PII)
            if (maskedLast4.Length == 0)
            {
                var cardMatch = MaskedCardLast4Regex().Match(string.Join(" ", lines.Select(l => l.NormalizedText)));
                if (cardMatch.Success)
                    maskedLast4 = cardMatch.Groups[1].Value;
            }

            // Capture non-PII summary amounts on any page
            foreach (var line in lines)
            {
                var mt = line.MatchText;
                if (statementTotalDebt is null && (mt.Contains("DONEM BORCU", StringComparison.Ordinal) || mt.Contains("HESAP OZETI BORCU", StringComparison.Ordinal) || mt.Contains("TOPLAM BORC", StringComparison.Ordinal)))
                {
                    if (!mt.Contains("BIR ONCEKI", StringComparison.Ordinal) && !mt.Contains("TAKSITLI", StringComparison.Ordinal))
                        statementTotalDebt = TryExtractRightmostAmount(line.Words, amountMinX: pageWidth * 0.45d);
                }

                if (previousBalance is null && (mt.Contains("BIR ONCEKI HESAP OZETI", StringComparison.Ordinal) || mt.Contains("ONCEKI BAKIYE", StringComparison.Ordinal)))
                    previousBalance = TryExtractRightmostAmount(line.Words, amountMinX: pageWidth * 0.45d);

                if (monthlyInstDebt is null && mt.Contains("AYLIK TAKSITLI BORC TOPLAMI", StringComparison.Ordinal))
                    monthlyInstDebt = TryExtractRightmostAmount(line.Words, amountMinX: pageWidth * 0.45d);

                if (remainingInstDebt is null && mt.Contains("KALAN TAKSITLI BORC TOPLAMI", StringComparison.Ordinal))
                    remainingInstDebt = TryExtractRightmostAmount(line.Words, amountMinX: pageWidth * 0.45d);

                if ((headerPeriodStart is null || headerPeriodEnd is null) && (mt.Contains("DONEM", StringComparison.Ordinal) || mt.Contains("HESAP OZETI TARIHI", StringComparison.Ordinal) || mt.Contains("EKSTRE DONEMI", StringComparison.Ordinal)))
                {
                    var dateMatches = DateTokenRegex().Matches(line.NormalizedText);
                    if (dateMatches.Count >= 2
                        && StatementTextNormalizer.TryParseTurkishDate(dateMatches[0].Value, out var ps)
                        && StatementTextNormalizer.TryParseTurkishDate(dateMatches[1].Value, out var pe))
                    {
                        headerPeriodStart = ps <= pe ? ps : pe;
                        headerPeriodEnd = ps <= pe ? pe : ps;
                    }
                }
            }

            // Detect table header geometry if present
            double dateMaxX = pageWidth * 0.28d;
            double amountMinX = pageWidth * 0.68d;
            var hasTableHeader = false;

            foreach (var line in lines)
            {
                var mt = line.MatchText;
                if (mt.Contains("TARIH", StringComparison.Ordinal)
                    && (mt.Contains("ACIKLAMA", StringComparison.Ordinal) || mt.Contains("ISLEM", StringComparison.Ordinal))
                    && (mt.Contains("TUTAR", StringComparison.Ordinal) || mt.Contains("TL", StringComparison.Ordinal)))
                {
                    hasTableHeader = true;
                    var dateHeader = line.Words.FirstOrDefault(w => StatementTextNormalizer.NormalizeForMatching(w.Text).Contains("TARIH", StringComparison.Ordinal));
                    if (dateHeader is not null)
                        dateMaxX = Math.Max(dateHeader.Right + 24d, pageWidth * 0.20d);

                    var amountHeader = line.Words.LastOrDefault(w =>
                    {
                        var norm = StatementTextNormalizer.NormalizeForMatching(w.Text);
                        return norm.Contains("TUTAR", StringComparison.Ordinal) || norm == "TL" || norm == "TRY";
                    });
                    if (amountHeader is not null)
                        amountMinX = Math.Max(amountHeader.Left - 38d, pageWidth * 0.52d);
                    break;
                }
            }

            var isContractPage = ContractPageKeywords.Count(k => pageMatchText.Contains(k, StringComparison.Ordinal)) >= 2
                && !hasTableHeader;
            if (isContractPage)
                continue;

            var pageAddedAny = false;
            var lineItemsOnPage = new List<BankStatementLineItem>();

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var mt = line.MatchText;

                if (string.IsNullOrWhiteSpace(mt))
                    continue;

                // Ignore header/footer/summary rows
                if (IsSummaryOrHeaderLine(mt, line))
                {
                    if (mt.Contains("TOPLAM", StringComparison.Ordinal) || mt.Contains("BIR ONCEKI", StringComparison.Ordinal) || mt.Contains("BAKIYE", StringComparison.Ordinal))
                        skippedSummaryCount++;
                    continue;
                }

                // A valid transaction line must start with a date on the left side
                var dateWord = FindDateWord(line.Words, dateMaxX, out var dateWordIndex);
                if (dateWord is null || !StatementTextNormalizer.TryParseTurkishDate(dateWord.Text, out var txDate))
                    continue;

                // Extract rightmost TL amount column
                var amountExtraction = ExtractTransactionAmount(line.Words, dateWordIndex, amountMinX);
                if (amountExtraction is null)
                    continue;

                var (signedAmount, amountStartIndex) = amountExtraction.Value;
                if (signedAmount == 0m)
                    continue;

                // Collect description words between date and TL amount column
                var descWords = line.Words
                    .Skip(dateWordIndex + 1)
                    .Take(Math.Max(0, amountStartIndex - (dateWordIndex + 1)))
                    .Select(w => w.Text)
                    .ToList();

                var rawDescription = StatementTextNormalizer.NormalizeHomoglyphs(string.Join(" ", descWords));
                if (rawDescription.Length == 0)
                    continue;

                // Check if next 1-2 lines are continuation text (no date, no right-column TL amount)
                var j = i + 1;
                while (j < lines.Count)
                {
                    var next = lines[j];
                    var nextMt = next.MatchText;
                    if (string.IsNullOrWhiteSpace(nextMt) || IsSummaryOrHeaderLine(nextMt, next))
                        break;
                    if (FindDateWord(next.Words, dateMaxX, out _) is not null)
                        break;
                    if (ExtractTransactionAmount(next.Words, -1, amountMinX) is not null)
                        break;

                    var contText = StatementTextNormalizer.NormalizeHomoglyphs(next.Text);
                    if (contText.Length > 0 && contText.Length <= 80 && !contText.Contains("SAYFA", StringComparison.OrdinalIgnoreCase))
                    {
                        rawDescription = $"{rawDescription} {contText}".Trim();
                        i = j;
                        j++;
                    }
                    else
                    {
                        break;
                    }
                }

                // Double-check merged description is not a summary row
                var mergedMatch = StatementTextNormalizer.NormalizeForMatching(rawDescription);
                if (SummaryIgnoreKeywords.Any(k => mergedMatch.Contains(k, StringComparison.Ordinal)))
                {
                    skippedSummaryCount++;
                    continue;
                }

                rawDescription = StatementTextNormalizer.StripPotentialPii(rawDescription);
                var (cleanedDesc, fxNote, instTag, instTotal) = ExtractAnnotations(rawDescription);
                var kind = ClassifyRowKind(cleanedDesc, signedAmount);
                var note = BuildNote(fxNote, instTag, instTotal, kind);
                var fingerprint = StatementTextNormalizer.ComputeFingerprint(txDate, Math.Abs(signedAmount), cleanedDesc, instTag);
                var suggestedCategory = ResolveInitialCategory(cleanedDesc, kind);

                lineItemsOnPage.Add(new BankStatementLineItem(
                    txDate,
                    cleanedDesc,
                    StatementTextNormalizer.NormalizeForMatching(cleanedDesc),
                    signedAmount,
                    Math.Abs(signedAmount),
                    kind,
                    suggestedCategory,
                    instTag,
                    instTotal,
                    fxNote,
                    note,
                    fingerprint,
                    IsDuplicate: false,
                    SelectedByDefault: kind is StatementRowKind.Expense or StatementRowKind.Refund,
                    PageNumber: pageGroup.Key));
                pageAddedAny = true;
            }

            if (pageAddedAny)
            {
                parsedPages++;
                items.AddRange(lineItemsOnPage);
            }
        }

        // Deduce period from transaction dates if header didn't carry explicit range
        var periodStart = headerPeriodStart ?? (items.Count > 0 ? items.Min(x => x.Date) : null);
        var periodEnd = headerPeriodEnd ?? (items.Count > 0 ? items.Max(x => x.Date) : null);

        var expenseSum = items.Where(x => x.Kind == StatementRowKind.Expense).Sum(x => x.SignedAmount);
        var refundSignedSum = items.Where(x => x.Kind == StatementRowKind.Refund).Sum(x => x.SignedAmount);
        var cardPaymentsSum = items.Where(x => x.Kind == StatementRowKind.CardPayment).Sum(x => x.SignedAmount);
        var parsedNetTotal = decimal.Round(expenseSum + refundSignedSum, 2);

        decimal? diff = null;
        var isReconciled = false;
        if (statementTotalDebt.HasValue)
        {
            var directDiff = decimal.Round(parsedNetTotal - statementTotalDebt.Value, 2);
            if (previousBalance.HasValue)
            {
                var carryOverDiff = decimal.Round((previousBalance.Value + cardPaymentsSum + parsedNetTotal) - statementTotalDebt.Value, 2);
                diff = Math.Abs(carryOverDiff) < Math.Abs(directDiff) ? carryOverDiff : directDiff;
            }
            else
            {
                diff = directDiff;
            }

            isReconciled = Math.Abs(diff.Value) <= 0.01m;
        }

        if (items.Count == 0)
            warnings.Add("Desteklenen tarih ve TL tutar sütunlarıyla eşleşen işlem satırı bulunamadı.");

        return new BankStatementParseResult(
            BankName,
            periodStart,
            periodEnd,
            statementTotalDebt,
            previousBalance,
            monthlyInstDebt,
            remainingInstDebt,
            parsedNetTotal,
            Math.Abs(cardPaymentsSum),
            diff,
            isReconciled,
            maskedLast4,
            items,
            skippedSummaryCount,
            totalPages,
            parsedPages,
            warnings);
    }

    private static bool IsSummaryOrHeaderLine(string matchText, CoordinateLine line)
    {
        if (matchText.Contains("TARIH", StringComparison.Ordinal) && matchText.Contains("TUTAR", StringComparison.Ordinal))
            return true;

        if (SummaryIgnoreKeywords.Any(k => matchText.Contains(k, StringComparison.Ordinal)))
            return true;

        if (matchText.Equals("TOPLAM", StringComparison.Ordinal) || matchText.StartsWith("TOPLAM ", StringComparison.Ordinal))
            return true;

        if (matchText.StartsWith("MUSTERI NO", StringComparison.Ordinal)
            || matchText.StartsWith("BELGE NO", StringComparison.Ordinal)
            || matchText.StartsWith("SAYIN ", StringComparison.Ordinal)
            || matchText.StartsWith("ADRES", StringComparison.Ordinal))
            return true;

        return false;
    }

    private static PdfTextWord? FindDateWord(IReadOnlyList<PdfTextWord> words, double dateMaxX, out int index)
    {
        index = -1;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Left > dateMaxX && i > 0)
                break;
            if (StatementTextNormalizer.TryParseTurkishDate(w.Text, out _))
            {
                index = i;
                return w;
            }
        }
        return null;
    }

    private static (decimal Amount, int StartIndex)? ExtractTransactionAmount(
        IReadOnlyList<PdfTextWord> words,
        int dateWordIndex,
        double amountMinX)
    {
        var searchStart = Math.Max(0, dateWordIndex + 1);
        for (var i = words.Count - 1; i >= searchStart; i--)
        {
            var w = words[i];
            var normalized = StatementTextNormalizer.NormalizeHomoglyphs(w.Text);

            // Handle trailing standalone "TL" / "TRY" / "₺" / "-" token next to numeric token
            var candidate = normalized;
            var startIdx = i;
            if (normalized is "TL" or "TRY" or "₺" or "-" or "A" or "B" && i > searchStart)
            {
                candidate = $"{StatementTextNormalizer.NormalizeHomoglyphs(words[i - 1].Text)} {normalized}";
                startIdx = i - 1;
            }

            if (words[startIdx].Left < amountMinX && i < words.Count - 1)
                continue;

            // Handle split leading minus sign: "-" "15.000,00"
            if (startIdx > searchStart && StatementTextNormalizer.NormalizeHomoglyphs(words[startIdx - 1].Text) == "-")
            {
                candidate = $"-{candidate}";
                startIdx--;
            }

            var compact = candidate.Replace(" ", string.Empty, StringComparison.Ordinal);
            if (!StandaloneTurkishAmountRegex().IsMatch(compact))
                continue;

            // Guard against picking an FX amount like "10,50 USD SATIŞ"
            if (i + 1 < words.Count)
            {
                var nextNorm = StatementTextNormalizer.NormalizeHomoglyphs(words[i + 1].Text).ToUpperInvariant();
                if (nextNorm is "USD" or "EUR" or "GBP" or "CHF" or "JPY")
                    continue;
            }

            if (StatementTextNormalizer.TryParseTurkishAmount(candidate, out var parsed))
            {
                // Avoid accidental bare integer years/installment counts on non-amount columns
                var hasDecimal = candidate.Contains(',', StringComparison.Ordinal) || candidate.Contains('.', StringComparison.Ordinal);
                if (!hasDecimal && words[startIdx].Left < amountMinX)
                    continue;
                if (!hasDecimal)
                    continue;

                return (parsed, startIdx);
            }
        }

        return null;
    }

    private static decimal? TryExtractRightmostAmount(IReadOnlyList<PdfTextWord> words, double amountMinX)
    {
        var extracted = ExtractTransactionAmount(words, -1, amountMinX);
        return extracted?.Amount;
    }

    private static (string CleanedDescription, string FxNote, string InstallmentTag, decimal? InstallmentTotal) ExtractAnnotations(string raw)
    {
        var desc = raw.Trim();
        var fxNote = string.Empty;
        var instTag = string.Empty;
        decimal? instTotal = null;

        var fxMatch = ForeignAmountRegex().Match(desc);
        if (fxMatch.Success && !fxMatch.Groups[2].Value.Equals("TL", StringComparison.OrdinalIgnoreCase) && !fxMatch.Groups[2].Value.Equals("TRY", StringComparison.OrdinalIgnoreCase))
        {
            fxNote = fxMatch.Value.Trim();
            desc = desc.Replace(fxMatch.Value, " ", StringComparison.Ordinal).Trim();
        }

        var instMatch = InstallmentRegex().Match(desc);
        if (instMatch.Success)
        {
            var cur = instMatch.Groups[1].Value;
            var totalCount = instMatch.Groups[2].Value;
            instTag = $"Taksit {cur}/{totalCount}";
            if (instMatch.Groups[3].Success && StatementTextNormalizer.TryParseTurkishAmount(instMatch.Groups[3].Value, out var parsedTotal))
                instTotal = Math.Abs(parsedTotal);
            desc = desc.Replace(instMatch.Value, " ", StringComparison.Ordinal).Trim();
        }

        desc = Regex.Replace(desc, @"\s+", " ").Trim(' ', '-', '—', '/', ':');
        if (desc.Length == 0)
            desc = raw.Trim();

        return (desc, fxNote, instTag, instTotal);
    }

    private static StatementRowKind ClassifyRowKind(string description, decimal signedAmount)
    {
        if (signedAmount >= 0m)
            return StatementRowKind.Expense;

        var norm = StatementTextNormalizer.NormalizeForMatching(description);

        // Check refund markers before generic "ODEME" check (e.g. "GERI ODEME" / "TAKSIT IADESI")
        if (RefundKeywords.Any(k => norm.Contains(k, StringComparison.Ordinal)))
            return StatementRowKind.Refund;

        if (PaymentKeywords.Any(k => norm.Contains(k, StringComparison.Ordinal)) || norm.Contains("ODEME", StringComparison.Ordinal))
            return StatementRowKind.CardPayment;

        return StatementRowKind.Refund;
    }

    private static string BuildNote(string fxNote, string instTag, decimal? instTotal, StatementRowKind kind)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(instTag))
        {
            parts.Add(instTotal is > 0m
                ? $"{instTag} (Toplam: {instTotal.Value:N2} TL)"
                : instTag);
        }
        if (!string.IsNullOrWhiteSpace(fxNote))
            parts.Add($"Orijinal: {fxNote}");
        if (kind == StatementRowKind.CardPayment)
            parts.Add("Kart ödemesi — çift sayımı önlemek için atlandı");
        return string.Join(" · ", parts);
    }

    private static string ResolveInitialCategory(string description, StatementRowKind kind)
    {
        if (kind == StatementRowKind.Refund)
            return "İade";
        if (kind == StatementRowKind.CardPayment)
            return "Transfer / Kart Ödemesi";

        var norm = StatementTextNormalizer.NormalizeForMatching(description);
        if (norm.Contains("YILLIK KART", StringComparison.Ordinal)
            || norm.Contains("KART AIDAT", StringComparison.Ordinal)
            || norm.Contains("KART UCRET", StringComparison.Ordinal)
            || norm.Contains("BSMV", StringComparison.Ordinal)
            || norm.Contains("KKDF", StringComparison.Ordinal))
        {
            return "Banka Ücretleri";
        }

        return "Diğer";
    }
}

internal sealed class IsBankMaximumStatementParser : BaseCoordinateBankStatementParser
{
    public override string BankName => "İş Bankası Maximum";
    public override int Priority => 100;

    public override bool CanParse(IReadOnlyList<PdfTextWord> allWords)
    {
        if (allWords.Count == 0)
            return false;

        var sample = StatementTextNormalizer.NormalizeForMatching(string.Join(" ", allWords.Take(400).Select(w => w.Text)));
        return sample.Contains("MAXIMUM", StringComparison.Ordinal)
            || sample.Contains("IS BANKASI", StringComparison.Ordinal)
            || sample.Contains("MAXIPUAN", StringComparison.Ordinal)
            || sample.Contains("AYLIK TAKSITLI BORC TOPLAMI", StringComparison.Ordinal)
            || sample.Contains("BIR ONCEKI HESAP OZETI", StringComparison.Ordinal);
    }
}

internal sealed class GenericTurkishBankStatementParser : BaseCoordinateBankStatementParser
{
    public override string BankName => "Genel Banka Ekstresi";
    public override int Priority => 10;
}
