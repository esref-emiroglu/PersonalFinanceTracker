using System.IO;
using PersonalFinanceTracker.Core.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace PersonalFinanceTracker.Core;

internal sealed class PdfBankStatementImportService
{
    private readonly IReadOnlyList<IBankStatementParser> _parsers;
    private readonly SmartCategorySuggestionService _categorySuggester;

    internal PdfBankStatementImportService(
        SmartCategorySuggestionService? categorySuggester = null,
        IEnumerable<IBankStatementParser>? parsers = null)
    {
        _categorySuggester = categorySuggester ?? new SmartCategorySuggestionService();
        _parsers = (parsers ?? [new IsBankMaximumStatementParser(), new GenericTurkishBankStatementParser()])
            .OrderByDescending(p => p.Priority)
            .ToList();
    }

    /// <summary>
    /// Reads and parses a PDF bank statement strictly in-memory. No raw bytes or PII are persisted or logged.
    /// </summary>
    internal BankStatementParseResult ParsePdfBytes(
        byte[] pdfBytes,
        string? password,
        IFinanceServices services)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        ArgumentNullException.ThrowIfNull(services);

        if (pdfBytes.Length == 0)
            throw new InvalidDataException("PDF dosyası boş.");

        var words = new List<PdfTextWord>(512);
        try
        {
            var options = string.IsNullOrEmpty(password)
                ? new ParsingOptions { UseLenientParsing = true }
                : new ParsingOptions { UseLenientParsing = true, Password = password };

            using var doc = PdfDocument.Open(pdfBytes, options);
            foreach (var page in doc.GetPages())
            {
                foreach (var word in page.GetWords())
                {
                    if (string.IsNullOrWhiteSpace(word.Text))
                        continue;

                    var bb = word.BoundingBox;
                    words.Add(new PdfTextWord(word.Text, bb.Left, bb.Right, bb.Bottom, bb.Top, page.Number));
                }
            }
        }
        catch (PdfDocumentEncryptedException ex)
        {
            throw new PdfPasswordRequiredException(
                string.IsNullOrEmpty(password)
                    ? "Bu PDF hesap özeti parola korumalı. Devam etmek için PDF parolasını girin."
                    : "Girilen PDF parolası hatalı. Lütfen tekrar deneyin.",
                isWrongPassword: !string.IsNullOrEmpty(password),
                innerException: ex);
        }

        return ParseWords(words, services);
    }

    internal BankStatementParseResult ParsePdfFile(
        string filePath,
        string? password,
        IFinanceServices services)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("Seçilen PDF dosyası bulunamadı.", filePath);

        // Read strictly into memory; never copy or store the raw PDF file inside app storage.
        var bytes = File.ReadAllBytes(filePath);
        try
        {
            return ParsePdfBytes(bytes, password, services);
        }
        finally
        {
            Array.Clear(bytes, 0, bytes.Length);
        }
    }

    internal BankStatementParseResult ParseWords(
        IReadOnlyList<PdfTextWord> words,
        IFinanceServices? services = null)
    {
        ArgumentNullException.ThrowIfNull(words);

        var parser = _parsers.FirstOrDefault(p => p.CanParse(words)) ?? new GenericTurkishBankStatementParser();
        var raw = parser.Parse(words);

        if (services is null)
            return raw;

        return EnrichWithCategoriesAndDuplicates(raw, services);
    }

    internal BankStatementParseResult EnrichWithCategoriesAndDuplicates(
        BankStatementParseResult parsed,
        IFinanceServices services)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(services);

        var readStore = services.CreateReadOnlyStore();
        IReadOnlyList<FinanceTransaction> history = [];
        try { history = readStore.Load().Transactions; } catch { }

        IReadOnlyList<CategoryRule> customRules = [];
        try { customRules = services.CreateCategoryRuleStore().LoadCustomRules(); } catch { }

        var existingFingerprints = services.CreateStatementImportMetadataStore().LoadFingerprints();
        foreach (var tx in history)
        {
            existingFingerprints.Add(StatementTextNormalizer.ComputeFingerprint(tx.Date, tx.Amount, tx.Description, null));
        }

        var langCode = services.LocalizationService.CurrentLanguageCode;
        var enriched = new List<BankStatementLineItem>(parsed.Items.Count);
        var seenInBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in parsed.Items)
        {
            var isDup = existingFingerprints.Contains(item.Fingerprint)
                || !seenInBatch.Add(item.Fingerprint)
                || history.Any(h =>
                    h.Date.Date == item.Date.Date
                    && Math.Abs(h.Amount - item.AbsoluteAmount) <= 0.01m
                    && string.Equals(
                        StatementTextNormalizer.NormalizeForFingerprint(h.Description),
                        StatementTextNormalizer.NormalizeForFingerprint(item.Description),
                        StringComparison.OrdinalIgnoreCase));

            var category = item.SuggestedCategory;
            if (item.Kind == StatementRowKind.Expense && (string.IsNullOrWhiteSpace(category) || category is "Diğer" or "Other"))
            {
                var suggestion = _categorySuggester.Suggest(item.Description, "Gider", history, customRules, langCode);
                if (suggestion is not null && !string.IsNullOrWhiteSpace(suggestion.Category))
                    category = suggestion.Category;
            }
            else if (item.Kind == StatementRowKind.Refund)
            {
                category = langCode.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "Refund" : "İade";
            }

            var selected = item.Kind is StatementRowKind.Expense or StatementRowKind.Refund && !isDup;

            enriched.Add(item with
            {
                SuggestedCategory = category,
                IsDuplicate = isDup,
                SelectedByDefault = selected
            });
        }

        return parsed with { Items = enriched };
    }

    internal BankStatementImportResult ImportSelected(
        IReadOnlyList<BankStatementImportSelection> selections,
        RefundImportMode refundMode,
        int? accountId,
        string? sourceAccountLabel,
        IFinanceServices services)
    {
        ArgumentNullException.ThrowIfNull(selections);
        ArgumentNullException.ThrowIfNull(services);

        var metaStore = services.CreateStatementImportMetadataStore();
        var existingFingerprints = metaStore.LoadFingerprints();

        var txToInsert = new List<FinanceTransaction>();
        var pendingMeta = new List<(string Fingerprint, string Note, string InstallmentTag, string OriginalCurrencyNote, bool IsRefund)>();
        var skippedDuplicates = 0;

        var isEnglish = services.LocalizationService.CurrentLanguageCode.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var defaultRefundCategory = isEnglish ? "Refund" : "İade";
        var defaultExpenseCategory = isEnglish ? "Other" : "Diğer";

        foreach (var sel in selections)
        {
            if (sel.Kind is StatementRowKind.CardPayment or StatementRowKind.SummaryIgnored)
                continue;

            var absAmount = Math.Abs(decimal.Round(sel.Amount, 2));
            if (absAmount <= 0m)
                continue;

            var fp = string.IsNullOrWhiteSpace(sel.Fingerprint)
                ? StatementTextNormalizer.ComputeFingerprint(sel.Date, absAmount, sel.Description, sel.InstallmentTag)
                : sel.Fingerprint;

            if (!existingFingerprints.Add(fp))
            {
                skippedDuplicates++;
                continue;
            }

            var isRefund = sel.Kind == StatementRowKind.Refund;
            var txType = isRefund ? "Gelir" : "Gider";
            var category = isRefund
                ? (refundMode == RefundImportMode.AsRefundTagged
                    ? defaultRefundCategory
                    : (string.IsNullOrWhiteSpace(sel.Category) ? defaultRefundCategory : sel.Category.Trim()))
                : (string.IsNullOrWhiteSpace(sel.Category) ? defaultExpenseCategory : sel.Category.Trim());

            var safeDesc = StatementTextNormalizer.StripPotentialPii(sel.Description);
            if (safeDesc.Length > 200) safeDesc = safeDesc[..200];

            txToInsert.Add(new FinanceTransaction(
                Id: 0,
                Type: txType,
                Description: safeDesc,
                Amount: absAmount,
                Category: category,
                Date: sel.Date.Date,
                AccountId: accountId));

            pendingMeta.Add((fp, sel.Note ?? string.Empty, sel.InstallmentTag ?? string.Empty, sel.ForeignCurrencyNote ?? string.Empty, isRefund));
        }

        if (txToInsert.Count == 0)
            return new BankStatementImportResult(0, skippedDuplicates, []);

        var insertedIds = services.CreateTransactionWriteStore().AddBatchWithIds(txToInsert);
        var cleanSourceLabel = string.IsNullOrWhiteSpace(sourceAccountLabel)
            ? "Kredi Kartı"
            : StatementTextNormalizer.StripPotentialPii(sourceAccountLabel);

        var metaBatch = new List<(int TransactionId, string Fingerprint, string Note, string InstallmentTag, string OriginalCurrencyNote, bool IsRefund, string SourceAccountLabel)>(insertedIds.Count);
        var tagMap = new Dictionary<int, IReadOnlyList<string>>();

        for (var i = 0; i < insertedIds.Count && i < pendingMeta.Count; i++)
        {
            var txId = insertedIds[i];
            var pm = pendingMeta[i];
            metaBatch.Add((txId, pm.Fingerprint, pm.Note, pm.InstallmentTag, pm.OriginalCurrencyNote, pm.IsRefund, cleanSourceLabel));

            var tags = new List<string>(2);
            if (pm.IsRefund)
                tags.Add("#iade");
            if (!string.IsNullOrWhiteSpace(pm.InstallmentTag))
                tags.Add("#taksit");
            if (tags.Count > 0)
                tagMap[txId] = tags;
        }

        if (tagMap.Count > 0)
            services.CreateTransactionTagStore().BulkAddTagMap(tagMap);

        metaStore.AddBatch(metaBatch);
        services.DataVersion.MarkDirty("pdf-statement-import");

        return new BankStatementImportResult(insertedIds.Count, skippedDuplicates, insertedIds);
    }
}
