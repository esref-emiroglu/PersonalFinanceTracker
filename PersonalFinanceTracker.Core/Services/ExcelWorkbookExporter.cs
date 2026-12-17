using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace PersonalFinanceTracker.Core;

internal sealed record ExcelWorkbookExportData(
    string WorkspaceName,
    DateTime StartDate,
    DateTime EndDate,
    string BaseCurrency,
    DateTime GeneratedAtLocal,
    FinancialReportResult Report,
    AdvancedFinancialAnalysis Analysis,
    FinancialHealthScoreBreakdown? HealthScore,
    IReadOnlyList<FinanceTransaction> Transactions,
    IReadOnlyDictionary<int, IReadOnlyList<string>> TransactionTags,
    IReadOnlyDictionary<int, string> AccountNames,
    IReadOnlyList<InvestmentHolding> Investments,
    PortfolioBaseValuation? PortfolioValuation,
    IReadOnlyList<InvestmentTransaction> InvestmentTransactions,
    IReadOnlyList<CreditCardStatementSummary> CardStatements,
    IReadOnlyList<InstallmentScheduleItem> UpcomingInstallments,
    IReadOnlyList<MonthlyBudget> Budgets,
    IReadOnlyList<Goal> Goals,
    IReadOnlyList<TagCostSummary> TagSummaries,
    IReadOnlyDictionary<int, IReadOnlyList<TransactionSplitItem>>? SplitsByTransaction = null,
    AnnualTaxSummaryReport? AnnualSummary = null);

/// <summary>
/// Generates a clean 5-sheet OpenXML (.xlsx) workbook using pure System.IO.Compression + System.Xml.Linq
/// without COM interop, external NuGet packages, or Office installation requirements.
/// </summary>
internal static class ExcelWorkbookExporter
{
    private static readonly XNamespace NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace NsR = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace NsRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace NsCt = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static void Export(string path, ExcelWorkbookExportData data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Report);
        ArgumentNullException.ThrowIfNull(data.Analysis);

        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var sheets = BuildSheets(data);
        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                WriteXmlEntry(archive, "[Content_Types].xml", BuildContentTypesXml(sheets.Count));
                WriteXmlEntry(archive, "_rels/.rels", BuildRootRelsXml());
                WriteXmlEntry(archive, "xl/workbook.xml", BuildWorkbookXml(sheets));
                WriteXmlEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(sheets.Count));
                WriteXmlEntry(archive, "xl/styles.xml", BuildStylesXml());

                for (var i = 0; i < sheets.Count; i++)
                {
                    WriteXmlEntry(archive, $"xl/worksheets/sheet{i + 1}.xml", BuildWorksheetXml(sheets[i]));
                }
            }

            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch (IOException) { }
            throw;
        }
    }

    private static List<SheetModel> BuildSheets(ExcelWorkbookExportData data)
    {
        return
        [
            BuildExecutiveSummarySheet(data),
            BuildTransactionsSheet(data),
            BuildInvestmentsSheet(data),
            BuildCreditCardsAndInstallmentsSheet(data),
            BuildBudgetsAndGoalsSheet(data),
            BuildAnnualTaxSummarySheet(data)
        ];
    }

    private static SheetModel BuildExecutiveSummarySheet(ExcelWorkbookExportData data)
    {
        var sheet = new SheetModel("Yönetici Özeti");
        sheet.AddTitleRow($"Personal Finance Tracker — Yönetici Özeti ({data.WorkspaceName})");
        sheet.AddRow(Cell.Text("Dönem"), Cell.Text($"{data.StartDate:dd.MM.yyyy} - {data.EndDate:dd.MM.yyyy}"), Cell.Text("Baz Para Birimi"), Cell.Text(data.BaseCurrency));
        sheet.AddRow(Cell.Text("Oluşturulma"), Cell.Text(data.GeneratedAtLocal.ToString("dd.MM.yyyy HH:mm", Invariant)));
        sheet.AddEmptyRow();

        sheet.AddHeaderRow("Metrik", "Değer", "Birim / Not");
        sheet.AddRow(Cell.Text("Dönem Geliri"), Cell.Money(data.Report.Income), Cell.Text("TRY"));
        sheet.AddRow(Cell.Text("Dönem Gideri"), Cell.Money(data.Report.Expense), Cell.Text("TRY"));
        sheet.AddRow(Cell.Text("Net Nakit Akışı"), Cell.Money(data.Report.NetCashFlow), Cell.Text("TRY"));
        sheet.AddRow(Cell.Text("Dönem İşlem Sayısı"), Cell.Int(data.Report.TransactionCount), Cell.Text("Adet"));

        if (data.HealthScore is { } h)
        {
            sheet.AddEmptyRow();
            sheet.AddHeaderRow("Finansal Sağlık Göstergesi", "Skor / Değer", "Detay");
            sheet.AddRow(Cell.Text("Genel Sağlık Skoru"), Cell.Int(h.OverallScore), Cell.Text($"100 üzerinden · {h.GradeLabel}"));
            sheet.AddRow(Cell.Text("Net Varlık"), Cell.Money(h.NetWorth), Cell.Text(h.BaseCurrency));
            sheet.AddRow(Cell.Text("Tasarruf Oranı (%)"), Cell.Percent(h.SavingsRatePercent), Cell.Text($"Skor {h.SavingsScore}/30"));
            sheet.AddRow(Cell.Text("Acil Durum Fonu Ömrü (Ay)"), Cell.Number(h.EmergencyRunwayMonths), Cell.Text($"Skor {h.RunwayScore}/25"));
            sheet.AddRow(Cell.Text("Borç / Varlık Oranı (%)"), Cell.Percent(h.DebtToAssetRatioPercent), Cell.Text($"Skor {h.DebtScore}/25"));
            sheet.AddRow(Cell.Text("Likit Varlıklar"), Cell.Money(h.LiquidAssets), Cell.Text(h.BaseCurrency));
            sheet.AddRow(Cell.Text("Yatırım Portföyü"), Cell.Money(h.InvestmentAssets), Cell.Text(h.BaseCurrency));
            sheet.AddRow(Cell.Text("Toplam Kart Borcu"), Cell.Money(h.TotalDebt), Cell.Text(h.BaseCurrency));
        }

        if (data.TagSummaries.Count > 0)
        {
            sheet.AddEmptyRow();
            sheet.AddHeaderRow("Etiket (#etiket)", "İşlem Adedi", "Toplam Gider", "Toplam Gelir", "Net Etki");
            foreach (var tag in data.TagSummaries)
            {
                sheet.AddRow(
                    Cell.Text(tag.Tag),
                    Cell.Int(tag.TransactionCount),
                    Cell.Money(tag.ExpenseTotal),
                    Cell.Money(tag.IncomeTotal),
                    Cell.Money(tag.NetTotal));
            }
        }

        return sheet;
    }

    private static SheetModel BuildTransactionsSheet(ExcelWorkbookExportData data)
    {
        var sheet = new SheetModel("İşlemler");
        sheet.AddHeaderRow("Tarih", "Açıklama", "Kategori", "Etiketler", "Hesap", "Tür", "Tutar");
        foreach (var tx in data.Transactions.OrderByDescending(x => x.Date).ThenByDescending(x => x.Id))
        {
            var tags = data.TransactionTags.TryGetValue(tx.Id, out var list) && list.Count > 0
                ? string.Join(" ", list)
                : string.Empty;
            var categoryDisplay = data.SplitsByTransaction is not null
                && data.SplitsByTransaction.TryGetValue(tx.Id, out var splits)
                && splits.Count > 0
                ? $"Bölünmüş: {string.Join(" + ", splits.Select(s => $"{s.Category} ({s.Amount:N2})"))}"
                : tx.Category;
            var accountName = tx.AccountId.HasValue && data.AccountNames.TryGetValue(tx.AccountId.Value, out var name)
                ? name
                : "Belirtilmedi";

            sheet.AddRow(
                Cell.Text(tx.Date.ToString("yyyy-MM-dd", Invariant)),
                Cell.Text(tx.Description),
                Cell.Text(categoryDisplay),
                Cell.Text(tags),
                Cell.Text(accountName),
                Cell.Text(tx.Type),
                Cell.Money(tx.Amount));
        }
        return sheet;
    }

    private static SheetModel BuildInvestmentsSheet(ExcelWorkbookExportData data)
    {
        var sheet = new SheetModel("Yatırımlar & Portföy");
        sheet.AddHeaderRow(
            "Sembol", "Varlık Adı", "Tür", "Para Birimi",
            "Adet", "Ort. Maliyet", "Güncel Fiyat", "Güncel Değer",
            "Gerçekleşmemiş K/Z", "Gerçekleşen K/Z", "Temettü Geliri");

        var realizedByHolding = data.InvestmentTransactions
            .Where(t => !t.IsCancelled)
            .GroupBy(t => t.HoldingId)
            .ToDictionary(
                g => g.Key,
                g => (
                    Realized: g.Where(x => x.TransactionType == InvestmentTransactionType.Sell).Sum(x => x.RealizedProfitLoss),
                    Dividend: g.Where(x => x.TransactionType == InvestmentTransactionType.Dividend).Sum(x => x.TotalAmount)));

        foreach (var h in data.Investments.OrderByDescending(x => x.MarketValue))
        {
            realizedByHolding.TryGetValue(h.Id, out var ledger);
            sheet.AddRow(
                Cell.Text(h.Symbol),
                Cell.Text(h.Name),
                Cell.Text(h.AssetTypeLabel),
                Cell.Text(h.CurrencyCode),
                Cell.Number(h.Quantity),
                Cell.Money(h.AverageCost),
                Cell.Money(h.CurrentPrice),
                Cell.Money(h.MarketValue),
                Cell.Money(h.ProfitLoss),
                Cell.Money(ledger.Realized),
                Cell.Money(ledger.Dividend));
        }

        if (data.PortfolioValuation is { } v)
        {
            sheet.AddEmptyRow();
            sheet.AddHeaderRow($"Konsolide Baz Özet ({v.BaseCurrency})", "Tutar");
            sheet.AddRow(Cell.Text("Toplam Piyasa Değeri"), Cell.Money(v.TotalMarketValue));
            sheet.AddRow(Cell.Text("Toplam Maliyet"), Cell.Money(v.TotalCost));
            sheet.AddRow(Cell.Text("Gerçekleşmemiş Kâr/Zarar"), Cell.Money(v.UnrealizedProfitLoss));
            sheet.AddRow(Cell.Text("Gerçekleşen Kâr/Zarar"), Cell.Money(v.RealizedProfitLoss));
            sheet.AddRow(Cell.Text("Toplam Temettü / Kupon"), Cell.Money(v.TotalDividends));
        }

        return sheet;
    }

    private static SheetModel BuildCreditCardsAndInstallmentsSheet(ExcelWorkbookExportData data)
    {
        var sheet = new SheetModel("Kredi Kartları & Taksitler");
        sheet.AddHeaderRow(
            "Kart Adı", "Para Birimi", "Kesim Günü", "Son Ödeme",
            "Kredi Limiti", "Kesilmiş Ekstre", "Güncel Dönem", "Gelecek Taksitler", "Toplam Borç", "Kullanılabilir Limit");

        foreach (var card in data.CardStatements)
        {
            sheet.AddRow(
                Cell.Text(card.AccountName),
                Cell.Text(card.CurrencyCode),
                Cell.Int(card.StatementDay),
                Cell.Text(card.Cycle.ClosedDueDate.ToString("yyyy-MM-dd", Invariant)),
                Cell.Money(card.CreditLimit),
                Cell.Money(card.ClosedStatementDebt),
                Cell.Money(card.CurrentPeriodDebt),
                Cell.Money(card.FutureInstallmentDebt),
                Cell.Money(card.TotalDebt),
                Cell.Money(card.AvailableCredit));
        }

        if (data.UpcomingInstallments.Count > 0)
        {
            sheet.AddEmptyRow();
            sheet.AddHeaderRow("Kart", "Harcama", "Kategori", "Taksit", "Kesim Tarihi", "Son Ödeme", "Tutar", "Durum");
            foreach (var inst in data.UpcomingInstallments)
            {
                sheet.AddRow(
                    Cell.Text(inst.AccountName),
                    Cell.Text(inst.Description),
                    Cell.Text(inst.Category),
                    Cell.Text($"{inst.InstallmentNumber}/{inst.TotalInstallments}"),
                    Cell.Text(inst.StatementDate.ToString("yyyy-MM-dd", Invariant)),
                    Cell.Text(inst.DueDate.ToString("yyyy-MM-dd", Invariant)),
                    Cell.Money(inst.Amount),
                    Cell.Text(inst.Status.ToString()));
            }
        }

        return sheet;
    }

    private static SheetModel BuildBudgetsAndGoalsSheet(ExcelWorkbookExportData data)
    {
        var sheet = new SheetModel("Bütçeler & Hedefler");
        sheet.AddHeaderRow("Bütçe Kategorisi", "Dönem", "Limit", "Harcanan", "Kalan", "Kullanım (%)");
        var periodLabel = $"{data.EndDate:yyyy-MM}";
        foreach (var b in data.Budgets)
        {
            var remaining = b.LimitAmount - b.SpentAmount;
            var pct = b.LimitAmount > 0m ? (b.SpentAmount / b.LimitAmount) * 100m : 0m;
            sheet.AddRow(
                Cell.Text(b.Category),
                Cell.Text(periodLabel),
                Cell.Money(b.LimitAmount),
                Cell.Money(b.SpentAmount),
                Cell.Money(remaining),
                Cell.Percent(pct));
        }

        sheet.AddEmptyRow();
        sheet.AddHeaderRow("Birikim Hedefi", "Hedef Tutar", "Biriken Tutar", "Kalan Tutar", "Tamamlanma (%)");
        foreach (var g in data.Goals)
        {
            var rem = Math.Max(0m, g.Target - g.Saved);
            var pct = g.Target > 0m ? Math.Clamp((g.Saved / g.Target) * 100m, 0m, 100m) : 0m;
            sheet.AddRow(
                Cell.Text(g.Name),
                Cell.Money(g.Target),
                Cell.Money(g.Saved),
                Cell.Money(rem),
                Cell.Percent(pct));
        }

        return sheet;
    }

    private static SheetModel BuildAnnualTaxSummarySheet(ExcelWorkbookExportData data)
    {
        var sheet = new SheetModel("Yıllık Mali Özet");
        var annual = data.AnnualSummary;
        if (annual is null)
        {
            sheet.AddTitleRow($"Personal Finance Tracker — Yıllık Mali & Vergi Özeti ({data.WorkspaceName})");
            sheet.AddHeaderRow("Bilgi", "Durum");
            sheet.AddRow(Cell.Text("Dönem"), Cell.Text($"{data.StartDate:yyyy} Mali Yılı"));
            sheet.AddRow(Cell.Text("Durum"), Cell.Text("Seçili yıl için özet verisi bulunmuyor."));
            return sheet;
        }

        sheet.AddTitleRow($"Personal Finance Tracker — {annual.Year} Mali Yılı & Vergi Özeti ({data.WorkspaceName})");
        sheet.AddHeaderRow("Yıllık Gösterge", "Tutar / Oran", "Baz Para Birimi");
        sheet.AddRow(Cell.Text("Toplam Yıllık Gelir"), Cell.Money(annual.TotalIncome), Cell.Text(annual.BaseCurrency));
        sheet.AddRow(Cell.Text("Toplam Yıllık Gider"), Cell.Money(annual.TotalExpense), Cell.Text(annual.BaseCurrency));
        sheet.AddRow(Cell.Text("Net Yıllık Tasarruf"), Cell.Money(annual.NetSavings), Cell.Text(annual.BaseCurrency));
        sheet.AddRow(Cell.Text("Ortalama Tasarruf Oranı (%)"), Cell.Percent(annual.AverageSavingsRatePercent), Cell.Text("%"));
        sheet.AddRow(Cell.Text("Gerçekleşen Yatırım Kâr/Zararı"), Cell.Money(annual.TotalRealizedProfitLossBase), Cell.Text(annual.BaseCurrency));
        sheet.AddRow(Cell.Text("Temettü / Kupon Gelirleri"), Cell.Money(annual.TotalDividendIncomeBase), Cell.Text(annual.BaseCurrency));
        sheet.AddRow(Cell.Text("Ödenen Kredi Faizi"), Cell.Money(annual.TotalLoanInterestPaidBase), Cell.Text(annual.BaseCurrency));

        sheet.AddEmptyRow();
        sheet.AddHeaderRow("Ay", "Gelir", "Gider", "Net Tasarruf", "Tasarruf Oranı (%)");
        foreach (var m in annual.Months)
        {
            sheet.AddRow(
                Cell.Text(m.MonthName),
                Cell.Money(m.Income),
                Cell.Money(m.Expense),
                Cell.Money(m.NetSavings),
                Cell.Percent(m.SavingsRatePercent));
        }

        if (annual.RealizedByAssetClass.Count > 0)
        {
            sheet.AddEmptyRow();
            sheet.AddHeaderRow("Varlık Sınıfı", "Gerçekleşen K/Z", "Temettü / Kupon", "Satış Adedi", "Temettü Adedi");
            foreach (var asset in annual.RealizedByAssetClass)
            {
                sheet.AddRow(
                    Cell.Text(asset.AssetTypeLabel),
                    Cell.Money(asset.RealizedProfitLossBase),
                    Cell.Money(asset.DividendIncomeBase),
                    Cell.Int(asset.SellCount),
                    Cell.Int(asset.DividendCount));
            }
        }

        if (annual.TaggedExpenses.Count > 0)
        {
            sheet.AddEmptyRow();
            sheet.AddHeaderRow("Etiket (#etiket)", "Yıllık Gider", "İşlem Adedi", "Vergi / İndirim Odağı");
            var highlightSet = annual.HighlightedTaxTagExpenses.Select(x => x.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var t in annual.TaggedExpenses)
            {
                sheet.AddRow(
                    Cell.Text(t.Tag),
                    Cell.Money(t.ExpenseAmount),
                    Cell.Int(t.TransactionCount),
                    Cell.Text(highlightSet.Contains(t.Tag) ? "Evet" : "Genel"));
            }
        }

        return sheet;
    }

    private static XDocument BuildContentTypesXml(int sheetCount)
    {
        var root = new XElement(NsCt + "Types",
            new XElement(NsCt + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(NsCt + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(NsCt + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(NsCt + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")));

        for (var i = 1; i <= sheetCount; i++)
        {
            root.Add(new XElement(NsCt + "Override",
                new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildRootRelsXml()
    {
        var root = new XElement(NsRel + "Relationships",
            new XElement(NsRel + "Relationship",
                new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                new XAttribute("Target", "xl/workbook.xml")));
        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildWorkbookXml(IReadOnlyList<SheetModel> sheets)
    {
        var sheetsEl = new XElement(NsMain + "sheets");
        for (var i = 0; i < sheets.Count; i++)
        {
            sheetsEl.Add(new XElement(NsMain + "sheet",
                new XAttribute("name", SanitizeSheetName(sheets[i].Name)),
                new XAttribute("sheetId", (i + 1).ToString(Invariant)),
                new XAttribute(NsR + "id", $"rId{i + 1}")));
        }

        var root = new XElement(NsMain + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", NsR),
            sheetsEl);

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildWorkbookRelsXml(int sheetCount)
    {
        var root = new XElement(NsRel + "Relationships");
        for (var i = 1; i <= sheetCount; i++)
        {
            root.Add(new XElement(NsRel + "Relationship",
                new XAttribute("Id", $"rId{i}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i}.xml")));
        }

        root.Add(new XElement(NsRel + "Relationship",
            new XAttribute("Id", $"rId{sheetCount + 1}"),
            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
            new XAttribute("Target", "styles.xml")));

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildStylesXml()
    {
        // Style indices:
        // 0 = default body text
        // 1 = title row (bold 13pt cobalt text)
        // 2 = table header (bold white text on midnight fill)
        // 3 = money/number format (#,##0.00)
        // 4 = integer format (#,##0)
        var root = new XElement(NsMain + "styleSheet",
            new XElement(NsMain + "numFmts", new XAttribute("count", "1"),
                new XElement(NsMain + "numFmt", new XAttribute("numFmtId", "164"), new XAttribute("formatCode", "#,##0.00"))),
            new XElement(NsMain + "fonts", new XAttribute("count", "3"),
                new XElement(NsMain + "font",
                    new XElement(NsMain + "sz", new XAttribute("val", "10")),
                    new XElement(NsMain + "name", new XAttribute("val", "Segoe UI"))),
                new XElement(NsMain + "font",
                    new XElement(NsMain + "b"),
                    new XElement(NsMain + "sz", new XAttribute("val", "10")),
                    new XElement(NsMain + "color", new XAttribute("rgb", "FFFFFFFF")),
                    new XElement(NsMain + "name", new XAttribute("val", "Segoe UI"))),
                new XElement(NsMain + "font",
                    new XElement(NsMain + "b"),
                    new XElement(NsMain + "sz", new XAttribute("val", "13")),
                    new XElement(NsMain + "color", new XAttribute("rgb", "FF0F172A")),
                    new XElement(NsMain + "name", new XAttribute("val", "Segoe UI")))),
            new XElement(NsMain + "fills", new XAttribute("count", "3"),
                new XElement(NsMain + "fill", new XElement(NsMain + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(NsMain + "fill", new XElement(NsMain + "patternFill", new XAttribute("patternType", "gray125"))),
                new XElement(NsMain + "fill", new XElement(NsMain + "patternFill", new XAttribute("patternType", "solid"),
                    new XElement(NsMain + "fgColor", new XAttribute("rgb", "FF0F172A"))))),
            new XElement(NsMain + "borders", new XAttribute("count", "1"),
                new XElement(NsMain + "border",
                    new XElement(NsMain + "left"), new XElement(NsMain + "right"),
                    new XElement(NsMain + "top"), new XElement(NsMain + "bottom"), new XElement(NsMain + "diagonal"))),
            new XElement(NsMain + "cellStyleXfs", new XAttribute("count", "1"),
                new XElement(NsMain + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"))),
            new XElement(NsMain + "cellXfs", new XAttribute("count", "5"),
                new XElement(NsMain + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0")),
                new XElement(NsMain + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "2"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyFont", "1")),
                new XElement(NsMain + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "1"), new XAttribute("fillId", "2"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyFont", "1"), new XAttribute("applyFill", "1")),
                new XElement(NsMain + "xf", new XAttribute("numFmtId", "164"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyNumberFormat", "1")),
                new XElement(NsMain + "xf", new XAttribute("numFmtId", "3"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyNumberFormat", "1"))));

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static XDocument BuildWorksheetXml(SheetModel model)
    {
        var maxCols = model.Rows.Count == 0 ? 1 : Math.Max(1, model.Rows.Max(r => r.Cells.Count));
        var colWidths = new double[maxCols];
        for (var c = 0; c < maxCols; c++)
            colWidths[c] = 14d;

        foreach (var row in model.Rows)
        {
            for (var c = 0; c < row.Cells.Count; c++)
            {
                var len = row.Cells[c].DisplayLength;
                colWidths[c] = Math.Max(colWidths[c], Math.Min(48d, len + 4d));
            }
        }

        var colsEl = new XElement(NsMain + "cols");
        for (var c = 0; c < maxCols; c++)
        {
            colsEl.Add(new XElement(NsMain + "col",
                new XAttribute("min", (c + 1).ToString(Invariant)),
                new XAttribute("max", (c + 1).ToString(Invariant)),
                new XAttribute("width", colWidths[c].ToString("0.##", Invariant)),
                new XAttribute("customWidth", "1")));
        }

        var sheetData = new XElement(NsMain + "sheetData");
        for (var rIdx = 0; rIdx < model.Rows.Count; rIdx++)
        {
            var rowModel = model.Rows[rIdx];
            var rowNum = rIdx + 1;
            var rowEl = new XElement(NsMain + "row", new XAttribute("r", rowNum.ToString(Invariant)));

            for (var cIdx = 0; cIdx < rowModel.Cells.Count; cIdx++)
            {
                var cell = rowModel.Cells[cIdx];
                var cellRef = $"{ColumnLetter(cIdx)}{rowNum}";
                if (cell.IsNumeric)
                {
                    rowEl.Add(new XElement(NsMain + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("s", cell.StyleIndex.ToString(Invariant)),
                        new XAttribute("t", "n"),
                        new XElement(NsMain + "v", cell.NumericValue.ToString(Invariant))));
                }
                else
                {
                    rowEl.Add(new XElement(NsMain + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("s", cell.StyleIndex.ToString(Invariant)),
                        new XAttribute("t", "inlineStr"),
                        new XElement(NsMain + "is",
                            new XElement(NsMain + "t", cell.TextValue))));
                }
            }

            sheetData.Add(rowEl);
        }

        var root = new XElement(NsMain + "worksheet",
            colsEl,
            sheetData);

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
    }

    private static void WriteXmlEntry(ZipArchive archive, string entryPath, XDocument doc)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        doc.Save(writer, SaveOptions.DisableFormatting);
    }

    private static string ColumnLetter(int zeroBasedIndex)
    {
        var sb = new StringBuilder();
        var n = zeroBasedIndex + 1;
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    private static string SanitizeSheetName(string name)
    {
        var cleaned = new string(name.Where(c => c is not (':' or '\\' or '/' or '?' or '*' or '[' or ']')).ToArray()).Trim();
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }

    private static string SafeText(string? value)
    {
        value ??= string.Empty;
        var span = value.AsSpan().TrimStart();
        if (value.Length > 0 && (value[0] is '\t' or '\r' or '\n'
            || (span.Length > 0 && span[0] is '=' or '+' or '-' or '@')))
        {
            return "'" + value;
        }
        return value;
    }

    private sealed class SheetModel(string name)
    {
        public string Name { get; } = name;
        public List<RowModel> Rows { get; } = [];

        public void AddTitleRow(string title) => Rows.Add(new RowModel([Cell.Title(title)]));
        public void AddEmptyRow() => Rows.Add(new RowModel([]));
        public void AddRow(params Cell[] cells) => Rows.Add(new RowModel(cells));
        public void AddHeaderRow(params string[] headers) =>
            Rows.Add(new RowModel(headers.Select(Cell.Header).ToArray()));
    }

    private sealed record RowModel(IReadOnlyList<Cell> Cells);

    private readonly struct Cell
    {
        public bool IsNumeric { get; }
        public string TextValue { get; }
        public decimal NumericValue { get; }
        public int StyleIndex { get; }
        public int DisplayLength => IsNumeric ? NumericValue.ToString("N2", Invariant).Length : TextValue.Length;

        private Cell(bool isNumeric, string textValue, decimal numericValue, int styleIndex)
        {
            IsNumeric = isNumeric;
            TextValue = textValue;
            NumericValue = numericValue;
            StyleIndex = styleIndex;
        }

        public static Cell Title(string text) => new(false, SafeText(text), 0m, 1);
        public static Cell Header(string text) => new(false, SafeText(text), 0m, 2);
        public static Cell Text(string? text) => new(false, SafeText(text), 0m, 0);
        public static Cell Money(decimal value) => new(true, string.Empty, Math.Round(value, 2), 3);
        public static Cell Number(decimal value) => new(true, string.Empty, Math.Round(value, 4), 3);
        public static Cell Percent(decimal value) => new(true, string.Empty, Math.Round(value, 2), 3);
        public static Cell Int(int value) => new(true, string.Empty, value, 4);
    }
}
