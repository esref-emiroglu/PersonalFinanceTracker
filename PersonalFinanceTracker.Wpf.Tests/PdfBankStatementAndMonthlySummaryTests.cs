using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using PersonalFinanceTracker.Core;
using PersonalFinanceTracker.Core.Services;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class PdfBankStatementAndMonthlySummaryTests
{
    [Fact]
    public void HomoglyphNormalizer_AndBankFeeCategorization_WorkDeterministically()
    {
        // Synthetic Greek homoglyphs: U+0399 'Ι', U+03A5 'Υ'
        var greekInput = "\u0399\u03A5-ODEME";
        Assert.Equal("IY-ODEME", StatementTextNormalizer.NormalizeHomoglyphs(greekInput));

        // Synthetic Cyrillic homoglyph check
        var cyrillicInput = "\u0410\u0415\u041E-MARKET";
        Assert.Equal("AEO-MARKET", StatementTextNormalizer.NormalizeHomoglyphs(cyrillicInput));

        // Bank fees & BSMV map to "Banka Ücretleri"
        var suggester = new SmartCategorySuggestionService();
        var feeSuggestion = suggester.Suggest("Yıllık Kart Ücreti", "Gider", []);
        Assert.NotNull(feeSuggestion);
        Assert.Equal("Banka Ücretleri", feeSuggestion!.Category);

        var bsmvSuggestion = suggester.Suggest("BSMV TAHSİLATI", "Gider", []);
        Assert.NotNull(bsmvSuggestion);
        Assert.Equal("Banka Ücretleri", bsmvSuggestion!.Category);

        // PII scrubber removes full PAN / TR IBAN / 11-digit IDs if accidentally present in merchant text
        var scrubbed = StatementTextNormalizer.StripPotentialPii("ORNEK MAGAZA 4543 1234 5678 9012 TR330006100519786457841326");
        Assert.DoesNotContain("4543 1234 5678 9012", scrubbed);
        Assert.DoesNotContain("TR330006100519786457841326", scrubbed);
        Assert.Contains("**** 9012", scrubbed);
        Assert.Contains("[IBAN]", scrubbed);
    }

    [Fact]
    public void CoordinateParser_HandlesShuffledXY_FXColumn_Installments_Payments_ContractPage_AndReconcilesZero()
    {
        // Build a synthetic multi-page Is Bankasi Maximum PDF with PdfPig writer (zero real PII)
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var p1 = builder.AddPage(PageSize.A4);

        // Intentionally draw tokens in shuffled X/Y order to prove coordinate clustering works
        p1.AddText("IS BANKASI MAXIMUM", 12, new PdfPoint(40, 800), font);
        p1.AddText("**** 4321", 10, new PdfPoint(480, 800), font);
        p1.AddText("DONEM: 01.12.2026 - 31.12.2026", 10, new PdfPoint(40, 782), font);

        // Table header
        p1.AddText("TUTAR", 9, new PdfPoint(500, 745), font);
        p1.AddText("TARIH", 9, new PdfPoint(40, 745), font);
        p1.AddText("ACIKLAMA", 9, new PdfPoint(130, 745), font);

        // Summary line to ignore
        p1.AddText("15.000,00", 9, new PdfPoint(495, 722), font);
        p1.AddText("BIR ONCEKI HESAP OZETI BAKIYENIZ", 9, new PdfPoint(40, 722), font);

        // Row 1: Card payment (excluded, default unchecked; Standard14 Helvetica lacks Greek glyphs so Greek homoglyphs are verified via ParseWords below)
        p1.AddText("-15.000,00", 9, new PdfPoint(490, 698), font);
        p1.AddText("02.12.2026", 9, new PdfPoint(40, 698), font);
        p1.AddText("HESAPTAN AKTARIM IY-ODEME", 9, new PdfPoint(130, 698), font);

        // Row 2: Foreign currency purchase (must pick TL column 420,50, NOT 10,50 USD)
        p1.AddText("420,50", 9, new PdfPoint(500, 676), font);
        p1.AddText("05.12.2026", 9, new PdfPoint(40, 676), font);
        p1.AddText("CLOUD SERVICE 10,50 USD SATIS", 9, new PdfPoint(130, 676), font);

        // Row 3: Installment 1/3 (period amount 1.000,00, total 3.000,00)
        p1.AddText("1.000,00", 9, new PdfPoint(495, 654), font);
        p1.AddText("10.12.2026", 9, new PdfPoint(40, 654), font);
        p1.AddText("ORNEK TEKNOLOJI 1/3 taksidi (Toplam: 3.000,00 TL)", 9, new PdfPoint(130, 654), font);

        // Row 4: Installment refund (-250,00)
        p1.AddText("-250,00", 9, new PdfPoint(497, 632), font);
        p1.AddText("14.12.2026", 9, new PdfPoint(40, 632), font);
        p1.AddText("ORNEK MAGAZA TAKSIT IADESI", 9, new PdfPoint(130, 632), font);

        // Row 5: Annual card fee (Banka Ucretleri)
        p1.AddText("350,00", 9, new PdfPoint(500, 610), font);
        p1.AddText("18.12.2026", 9, new PdfPoint(40, 610), font);
        p1.AddText("YILLIK KART UCRETI", 9, new PdfPoint(130, 610), font);

        // Summary footer (net = 420.50 + 1000.00 - 250.00 + 350.00 = 1520.50)
        p1.AddText("AYLIK TAKSITLI BORC TOPLAMI", 9, new PdfPoint(40, 560), font);
        p1.AddText("1.000,00", 9, new PdfPoint(495, 560), font);
        p1.AddText("KALAN TAKSITLI BORC TOPLAMI", 9, new PdfPoint(40, 540), font);
        p1.AddText("2.000,00", 9, new PdfPoint(495, 540), font);
        p1.AddText("DONEM BORCU", 10, new PdfPoint(40, 515), font);
        p1.AddText("1.520,50", 10, new PdfPoint(495, 515), font);

        // Page 2: Contract / interest disclosure page (MUST be ignored)
        var p2 = builder.AddPage(PageSize.A4);
        p2.AddText("SOZLESME VE GENEL BILGILENDIRME", 12, new PdfPoint(40, 780), font);
        p2.AddText("AKDI FAIZ VE GECIKME FAIZI ORANLARI", 10, new PdfPoint(40, 755), font);
        p2.AddText("20.12.2026", 9, new PdfPoint(40, 720), font);
        p2.AddText("ORNEK YASAL METIN", 9, new PdfPoint(130, 720), font);
        p2.AddText("999,00", 9, new PdfPoint(495, 720), font);

        var pdfBytes = builder.Build();
        var root = Path.Combine(Path.GetTempPath(), "pft-pdf-stmt-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var services = FinanceServiceContainer.CreateForDatabase(db);

            var result = services.PdfBankStatementImportService.ParsePdfBytes(pdfBytes, null, services);

            Assert.Equal("İş Bankası Maximum", result.ParserName);
            Assert.Equal("4321", result.MaskedCardLast4);
            Assert.Equal(2, result.TotalPageCount);
            Assert.Equal(1, result.ParsedPageCount);
            Assert.Equal(15_000.00m, result.PreviousStatementBalance);
            Assert.Equal(1_000.00m, result.MonthlyInstallmentDebtTotal);
            Assert.Equal(2_000.00m, result.RemainingInstallmentDebtTotal);
            Assert.Equal(1_520.50m, result.StatementTotalDebt);
            Assert.Equal(1_520.50m, result.ParsedNetTotal);
            Assert.Equal(0.00m, result.ReconciliationDifference);
            Assert.True(result.IsReconciled);

            // Payment line is classified & unselected
            var payment = Assert.Single(result.Items, i => i.Kind == StatementRowKind.CardPayment);
            Assert.Contains("IY-ODEME", payment.Description);
            Assert.False(payment.SelectedByDefault);

            // Direct coordinate ParseWords check with Greek homoglyphs (U+0399 'Ι', U+03A5 'Υ') in shuffled order
            var homoglyphWords = new List<PdfTextWord>
            {
                new("TUTAR", 500, 535, 745, 755, 1),
                new("ACIKLAMA", 130, 190, 745, 755, 1),
                new("TARIH", 40, 75, 745, 755, 1),
                new("-15.000,00", 490, 545, 695, 705, 1),
                new("\u0399\u03A5-ODEME", 210, 270, 695, 705, 1),
                new("02.12.2026", 40, 95, 695, 705, 1),
                new("AKTARIM", 165, 205, 695, 705, 1),
                new("HESAPTAN", 130, 162, 695, 705, 1),
            };
            var homoglyphResult = services.PdfBankStatementImportService.ParseWords(homoglyphWords, services);
            var homoglyphPayment = Assert.Single(homoglyphResult.Items, i => i.Kind == StatementRowKind.CardPayment);
            Assert.Contains("IY-ODEME", homoglyphPayment.Description);

            // FX line uses TL column (420.50) and keeps FX text in Note
            var fxItem = Assert.Single(result.Items, i => i.Description.Contains("CLOUD SERVICE", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(420.50m, fxItem.AbsoluteAmount);
            Assert.Contains("10,50 USD SATIS", fxItem.ForeignCurrencyNote);
            Assert.Contains("10,50 USD SATIS", fxItem.Note);

            // Installment line
            var instItem = Assert.Single(result.Items, i => i.InstallmentTag == "Taksit 1/3");
            Assert.Equal(1_000.00m, instItem.AbsoluteAmount);
            Assert.Equal(3_000.00m, instItem.InstallmentTotalAmount);

            // Installment refund line
            var refundItem = Assert.Single(result.Items, i => i.Kind == StatementRowKind.Refund);
            Assert.Equal(-250.00m, refundItem.SignedAmount);
            Assert.True(refundItem.SelectedByDefault);

            // Annual fee categorized as Banka Ücretleri
            var feeItem = Assert.Single(result.Items, i => i.Description.Contains("YILLIK KART", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Banka Ücretleri", feeItem.SuggestedCategory);

            // Contract page ignored
            Assert.DoesNotContain(result.Items, i => i.AbsoluteAmount == 999.00m);

            // First import persists 4 items (excludes CardPayment) and keeps PRAGMA user_version == 4
            var toImport = result.Items
                .Where(i => i.SelectedByDefault)
                .Select(i => new BankStatementImportSelection(i.Date, i.Description, i.AbsoluteAmount, i.SuggestedCategory, i.Kind, i.Note, i.InstallmentTag, i.ForeignCurrencyNote, i.Fingerprint))
                .ToList();
            var importRes = services.PdfBankStatementImportService.ImportSelected(toImport, RefundImportMode.AsRefundTagged, null, "Kredi Kartı", services);
            Assert.Equal(4, importRes.ImportedCount);
            using (var verConn = db.OpenReadOnly())
            using (var verCmd = verConn.CreateCommand())
            {
                verCmd.CommandText = "PRAGMA user_version;";
                Assert.Equal(4L, Convert.ToInt64(verCmd.ExecuteScalar()));
            }

            // Second parse flags all 4 imported items as Duplicate & unselected
            var secondParse = services.PdfBankStatementImportService.ParsePdfBytes(pdfBytes, null, services);
            Assert.All(secondParse.Items.Where(i => i.Kind != StatementRowKind.CardPayment), i =>
            {
                Assert.True(i.IsDuplicate);
                Assert.False(i.SelectedByDefault);
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MonthlyStatementSummaryService_ComputesTotals_SavingsRate_MoM_Top5_Installments_AndRefunds()
    {
        var service = new MonthlyStatementSummaryService();
        var txs = new List<FinanceTransaction>
        {
            // Previous month (Nov 2026)
            new(1, "Gider", "Market", 2000m, "Market & Gıda", new DateTime(2026, 11, 10)),
            new(2, "Gider", "Fatura", 500m, "Faturalar", new DateTime(2026, 11, 15)),
            // Current month (Dec 2026)
            new(3, "Gelir", "Maaş", 40000m, "Maaş", new DateTime(2026, 12, 1)),
            new(4, "Gelir", "Mağaza İadesi", 500m, "İade", new DateTime(2026, 12, 14)),
            new(5, "Gider", "Market Büyük", 3000m, "Market & Gıda", new DateTime(2026, 12, 5)),
            new(6, "Gider", "Laptop 1/3 taksidi", 5000m, "Alışveriş", new DateTime(2026, 12, 8)),
            new(7, "Gider", "Yemek 1", 800m, "Yeme & İçme", new DateTime(2026, 12, 9)),
            new(8, "Gider", "Kira", 12000m, "Kira & Aidat", new DateTime(2026, 12, 2)),
            new(9, "Gider", "Ulaşım", 600m, "Ulaşım & Yakıt", new DateTime(2026, 12, 18)),
            new(10, "Gider", "Kahve", 150m, "Yeme & İçme", new DateTime(2026, 12, 20))
        };

        var meta = new Dictionary<int, StatementImportMetadataRecord>
        {
            [4] = new(1, 1, 4, "fp1", "", "", "", true, "Kredi Kartı", DateTime.UtcNow),
            [6] = new(2, 1, 6, "fp2", "Taksit 1/3", "Taksit 1/3", "", false, "Kredi Kartı", DateTime.UtcNow)
        };

        var summary = service.Build(2026, 12, txs, null, null, meta);
        Assert.Equal(40500m, summary.TotalIncome);
        Assert.Equal(21550m, summary.TotalExpense);
        Assert.Equal(18950m, summary.NetAmount);
        Assert.Equal(46.8m, summary.SavingsRatePercent);
        Assert.Equal(5000m, summary.InstallmentExpenseTotal);
        Assert.Equal(1, summary.InstallmentExpenseCount);
        Assert.Equal(500m, summary.RefundTotal);
        Assert.Equal(1, summary.RefundCount);
        Assert.Equal(5, summary.TopExpenses.Count);
        Assert.Equal("Kira", summary.TopExpenses[0].Description);
        Assert.Equal(31, summary.DailyPace.Count);
        Assert.True(summary.WeeklyPace.Count >= 4);

        var marketRow = Assert.Single(summary.Categories, c => c.Category == "Market & Gıda");
        Assert.Equal(3000m, marketRow.CurrentAmount);
        Assert.Equal(2000m, marketRow.PreviousAmount);
        Assert.Equal(50.0m, marketRow.ChangePercent);
    }
}

[Collection(WpfUiTestCollection.Name)]
public sealed class PdfStatementAndMonthlySummaryWpfTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void TransactionsHeader_PdfImportWindow_AndMonthlySummaryTab_FitAt1280_AndMaskInPrivacyMode()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-pdf-wpf-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var captureDark = string.Equals(Environment.GetEnvironmentVariable("PFT_CAPTURE_SHOWCASE"), "1", StringComparison.Ordinal);
        var captureLight = string.Equals(Environment.GetEnvironmentVariable("PFT_CAPTURE_LIGHT_SHOWCASE"), "1", StringComparison.Ordinal);
        var docsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "docs", "screenshots"));

        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            wpf.Invoke(() =>
            {
                var services = FinanceServiceContainer.CreateForDatabase(db);
                var main = new MainWindow(services)
                {
                    Width = 1280,
                    Height = 760
                };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    // 1. Transactions toolbar fit at 1280px including "PDF Ekstre" & "Yeni İşlem"
                    var txBtn = Assert.IsType<Button>(main.FindName("TransactionsNavButton"));
                    txBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txBtn));
                    main.UpdateLayout();
                    var txView = Assert.IsType<TransactionsView>(Assert.IsType<ContentControl>(main.FindName("TransactionsPage")).Content);
                    var pdfBtn = Assert.IsType<Button>(txView.FindName("ImportPdfStatementButton"));
                    var newTxBtn = Assert.IsType<Button>(txView.FindName("NewTransactionButton"));
                    var pdfRight = pdfBtn.TransformToAncestor(main).Transform(new Point(pdfBtn.ActualWidth, 0)).X;
                    var newRight = newTxBtn.TransformToAncestor(main).Transform(new Point(newTxBtn.ActualWidth, 0)).X;
                    Assert.True(pdfRight <= 1280d, $"ImportPdfStatementButton clipped: {pdfRight}");
                    Assert.True(newRight <= 1280d, $"NewTransactionButton clipped: {newRight}");

                    // 2. Reports -> Monthly Summary tab + Privacy Mode check
                    var reportsBtn = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                    reportsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, reportsBtn));
                    main.UpdateLayout();
                    var reportsView = Assert.IsType<ReportsView>(Assert.IsType<ContentControl>(main.FindName("ReportsPage")).Content);
                    reportsView.SwitchToMonthlySummaryTab(2026, 12);
                    main.UpdateLayout();

                    var incomeText = Assert.IsType<TextBlock>(reportsView.FindName("MonthlyIncomeText"));
                    Assert.DoesNotContain("••", incomeText.Text);

                    if (captureDark)
                    {
                        Directory.CreateDirectory(docsDir);
                        SavePng(main, Path.Combine(docsDir, "monthly-summary.png"));
                    }

                    // Privacy Mode masks all amounts in Monthly Summary
                    services.AppSecurityService.SetPrivacyMode(true);
                    main.UpdateLayout();
                    Assert.Contains("••", incomeText.Text);
                    services.AppSecurityService.SetPrivacyMode(false);
                    main.UpdateLayout();

                    if (captureLight)
                    {
                        ThemeManager.ApplyTheme(AppThemeMode.Light);
                        main.UpdateLayout();
                        SavePng(main, Path.Combine(docsDir, "monthly-summary-light.png"));
                        ThemeManager.ApplyTheme(AppThemeMode.Dark);
                        main.UpdateLayout();
                    }

                    // 3. Synthetic PDF Import Preview window fit & capture
                    var previewWin = new PdfStatementImportWindow(services)
                    {
                        Owner = main,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner
                    };
                    var sampleResult = new BankStatementParseResult(
                        "İş Bankası Maximum",
                        new DateTime(2026, 12, 1),
                        new DateTime(2026, 12, 31),
                        1_520.50m,
                        15_000.00m,
                        1_000.00m,
                        2_000.00m,
                        1_520.50m,
                        15_000.00m,
                        0.00m,
                        true,
                        "4321",
                        [
                            new(new DateTime(2026, 12, 2), "HESAPTAN AKTARIM IY-ODEME", "HESAPTAN AKTARIM IY-ODEME", -15000m, 15000m, StatementRowKind.CardPayment, "Transfer / Kart Ödemesi", "", null, "", "Kart ödemesi — çift sayımı önlemek için atlandı", "fp1", false, false, 1),
                            new(new DateTime(2026, 12, 5), "CLOUD SERVICE", "CLOUD SERVICE", 420.50m, 420.50m, StatementRowKind.Expense, "Eğlence & Abonelik", "", null, "10,50 USD SATIS", "Orijinal: 10,50 USD SATIS", "fp2", false, true, 1),
                            new(new DateTime(2026, 12, 10), "ORNEK TEKNOLOJI", "ORNEK TEKNOLOJI", 1000m, 1000m, StatementRowKind.Expense, "Alışveriş", "Taksit 1/3", 3000m, "", "Taksit 1/3 (Toplam: 3.000,00 TL)", "fp3", false, true, 1),
                            new(new DateTime(2026, 12, 14), "ORNEK MAGAZA TAKSIT IADESI", "ORNEK MAGAZA TAKSIT IADESI", -250m, 250m, StatementRowKind.Refund, "İade", "", null, "", "", "fp4", false, true, 1),
                            new(new DateTime(2026, 12, 18), "YILLIK KART UCRETI", "YILLIK KART UCRETI", 350m, 350m, StatementRowKind.Expense, "Banka Ücretleri", "", null, "", "", "fp5", false, true, 1)
                        ],
                        2, 2, 1, []);
                    try
                    {
                        previewWin.Show();
                        previewWin.LoadParsedResultForPreview(sampleResult);
                        previewWin.UpdateLayout();
                        var importBtn = Assert.IsType<Button>(previewWin.FindName("ImportButton"));
                        var btnRight = importBtn.TransformToAncestor(previewWin).Transform(new Point(importBtn.ActualWidth, 0)).X;
                        Assert.True(btnRight <= previewWin.ActualWidth + 2d, $"ImportButton clipped: {btnRight} > {previewWin.ActualWidth}");
                        if (captureDark)
                        {
                            Directory.CreateDirectory(docsDir);
                            SavePng(previewWin, Path.Combine(docsDir, "pdf-import-preview.png"));
                        }
                    }
                    finally
                    {
                        previewWin.Close();
                    }
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PdfImportBannerBridge_NavigatesDirectlyToMonthlySummary_ForImportedMonth()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-pdf-bridge-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            wpf.Invoke(() =>
            {
                var services = FinanceServiceContainer.CreateForDatabase(db);
                var main = new MainWindow(services) { Width = 1280, Height = 760 };
                try
                {
                    main.Show();
                    var txNav = Assert.IsType<Button>(main.FindName("TransactionsNavButton"));
                    txNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txNav));
                    main.UpdateLayout();

                    var txPage = Assert.IsType<ContentControl>(main.FindName("TransactionsPage"));
                    var txView = Assert.IsType<TransactionsView>(txPage.Content);

                    LocalizationManager.ApplyLanguage("tr-TR");
                    txView.ShowPdfImportBanner(4, 2026, 11);
                    txView.UpdateLayout();

                    var banner = Assert.IsType<Border>(txView.FindName("PdfImportSuccessBanner"));
                    Assert.Equal(Visibility.Visible, banner.Visibility);
                    var bannerText = Assert.IsType<TextBlock>(txView.FindName("PdfImportBannerText"));
                    Assert.Contains("4", bannerText.Text);
                    Assert.Contains("Kasım 2026", bannerText.Text, StringComparison.OrdinalIgnoreCase);

                    var viewBtn = Assert.IsType<Button>(txView.FindName("ViewMonthlySummaryButton"));
                    viewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, viewBtn));
                    main.UpdateLayout();

                    Assert.Equal(Visibility.Collapsed, banner.Visibility);
                    var reportsPage = Assert.IsType<ContentControl>(main.FindName("ReportsPage"));
                    Assert.Equal(Visibility.Visible, reportsPage.Visibility);

                    var reportsView = Assert.IsType<ReportsView>(reportsPage.Content);
                    var monthlyTabBtn = Assert.IsType<Button>(reportsView.FindName("ReportsMonthlyTabButton"));
                    var monthlyPanel = Assert.IsType<StackPanel>(reportsView.FindName("ReportsMonthlyPanel"));
                    var periodText = Assert.IsType<TextBlock>(reportsView.FindName("MonthlySummaryPeriodText"));
                    Assert.Equal("Active", monthlyTabBtn.Tag);
                    Assert.Equal(Visibility.Visible, monthlyPanel.Visibility);
                    Assert.Contains("Kasım 2026", periodText.Text, StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SubTabStyling_ReportsAndInvestments_MaintainSingleActiveTab_WithoutLocalOverrides()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-subtab-style-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);

            wpf.Invoke(() =>
            {
                var services = FinanceServiceContainer.CreateForDatabase(db);
                var subTabStyle = (Style)Application.Current.FindResource("Fintech.SubTabButton");

                var repView = new ReportsView(services);
                Button[] repTabs =
                [
                    Assert.IsType<Button>(repView.FindName("ReportsCashflowTabButton")),
                    Assert.IsType<Button>(repView.FindName("ReportsProjectionTabButton")),
                    Assert.IsType<Button>(repView.FindName("ReportsConsolidatedTabButton")),
                    Assert.IsType<Button>(repView.FindName("ReportsMonthlyTabButton"))
                ];

                for (var activeIdx = 0; activeIdx < repTabs.Length; activeIdx++)
                {
                    repView.SelectReportsSubTab(activeIdx);
                    for (var i = 0; i < repTabs.Length; i++)
                    {
                        Assert.Same(subTabStyle, repTabs[i].Style);
                        Assert.Equal(i == activeIdx ? "Active" : null, repTabs[i].Tag);
                        Assert.Equal(DependencyProperty.UnsetValue, repTabs[i].ReadLocalValue(Control.ForegroundProperty));
                        Assert.Equal(DependencyProperty.UnsetValue, repTabs[i].ReadLocalValue(Control.FontWeightProperty));
                    }
                }
                repView.DetachEvents();

                var invView = new InvestmentsView(services);
                Button[] invTabs =
                [
                    Assert.IsType<Button>(invView.FindName("PortfolioTabButton")),
                    Assert.IsType<Button>(invView.FindName("TerminalTabButton")),
                    Assert.IsType<Button>(invView.FindName("StrategyTabButton"))
                ];

                invView.SwitchToPortfolioTab();
                AssertSingleActive(invTabs, 0, subTabStyle);
                invView.SwitchToTerminalTab();
                AssertSingleActive(invTabs, 1, subTabStyle);
                invView.SwitchToStrategyTab();
                AssertSingleActive(invTabs, 2, subTabStyle);
                invView.DetachEvents();
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }

        static void AssertSingleActive(Button[] tabs, int expectedActive, Style expectedStyle)
        {
            for (var i = 0; i < tabs.Length; i++)
            {
                Assert.Same(expectedStyle, tabs[i].Style);
                Assert.Equal(i == expectedActive ? "Active" : null, tabs[i].Tag);
                Assert.Equal(DependencyProperty.UnsetValue, tabs[i].ReadLocalValue(Control.ForegroundProperty));
                Assert.Equal(DependencyProperty.UnsetValue, tabs[i].ReadLocalValue(Control.FontWeightProperty));
            }
        }
    }

    [Fact]
    public void MonthlySummaryAnimation_RespectsPrivacyMode_CleansUpTimers_AndEscapeClosesDrawers()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-motion-esc-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);

            wpf.Invoke(() =>
            {
                var services = FinanceServiceContainer.CreateForDatabase(db);
                var prevForce = MotionHelper.ForceAnimationsForTest;
                MotionHelper.ForceAnimationsForTest = true;
                var main = new MainWindow(services) { Width = 1280, Height = 760 };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var repNav = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                    repNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, repNav));
                    main.UpdateLayout();

                    var repPage = Assert.IsType<ContentControl>(main.FindName("ReportsPage"));
                    var repView = Assert.IsType<ReportsView>(repPage.Content);

                    // 1. Privacy Mode ON -> Monthly Summary animation MUST NOT start count-ups or corrupt masks
                    services.AppSecurityService.SetPrivacyMode(true);
                    repView.SelectReportsSubTab(3);
                    main.UpdateLayout();
                    Assert.Equal(0, MotionHelper.ActiveCountUpCount);
                    Assert.Contains("•", Assert.IsType<TextBlock>(repView.FindName("MonthlyIncomeText")).Text);
                    Assert.Contains("•", Assert.IsType<TextBlock>(repView.FindName("MonthlyExpenseText")).Text);
                    Assert.Contains("•", Assert.IsType<TextBlock>(repView.FindName("MonthlyNetText")).Text);
                    Assert.Contains("•", Assert.IsType<TextBlock>(repView.FindName("MonthlyInstallmentText")).Text);

                    // 2. Rapid tab switches with Privacy Mode OFF -> toggling privacy stops all count-up timers cleanly
                    services.AppSecurityService.SetPrivacyMode(false);
                    repView.SelectReportsSubTab(0);
                    repView.SelectReportsSubTab(1);
                    repView.SelectReportsSubTab(2);
                    repView.SelectReportsSubTab(3);
                    Assert.True(MotionHelper.ActiveCountUpCount <= 1);
                    services.AppSecurityService.TogglePrivacyMode();
                    main.UpdateLayout();
                    Assert.Equal(0, MotionHelper.ActiveCountUpCount);
                    Assert.Contains("•", Assert.IsType<TextBlock>(repView.FindName("MonthlyIncomeText")).Text);

                    // 3. ESC closes Investments AssetDetailDrawerOverlay
                    var invNav = Assert.IsType<Button>(main.FindName("InvestmentsNavButton"));
                    invNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, invNav));
                    main.UpdateLayout();
                    var invPage = Assert.IsType<ContentControl>(main.FindName("InvestmentsPage"));
                    var invView = Assert.IsType<InvestmentsView>(invPage.Content);
                    var firstHolding = services.CreateInvestmentStore().Load().First();
                    invView.OpenAssetDetail(firstHolding);
                    var assetOverlay = Assert.IsType<Grid>(invView.FindName("AssetDetailDrawerOverlay"));
                    Assert.Equal(Visibility.Visible, assetOverlay.Visibility);
                    RaiseEscape(invView);
                    Assert.Equal(Visibility.Collapsed, assetOverlay.Visibility);

                    // 4. ESC closes LoansAndDebts CreateEntryDrawerOverlay
                    var loansNav = Assert.IsType<Button>(main.FindName("LoansNavButton"));
                    loansNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, loansNav));
                    main.UpdateLayout();
                    var loansPage = Assert.IsType<ContentControl>(main.FindName("LoansPage"));
                    var loansView = Assert.IsType<LoansAndDebtsView>(loansPage.Content);
                    var openLoanDrawerBtn = Assert.IsType<Button>(loansView.FindName("OpenCreateDrawerButton"));
                    openLoanDrawerBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, openLoanDrawerBtn));
                    var createOverlay = Assert.IsType<Grid>(loansView.FindName("CreateEntryDrawerOverlay"));
                    Assert.Equal(Visibility.Visible, createOverlay.Visibility);
                    RaiseEscape(loansView);
                    Assert.Equal(Visibility.Collapsed, createOverlay.Visibility);
                }
                finally
                {
                    MotionHelper.StopActiveAnimations();
                    MotionHelper.ForceAnimationsForTest = prevForce;
                    main.Close();
                }
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }

        static void RaiseEscape(UIElement target)
        {
            var source = PresentationSource.FromVisual(target);
            Assert.NotNull(source);
            var keyArgs = new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                source!,
                0,
                System.Windows.Input.Key.Escape)
            {
                RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent
            };
            target.RaiseEvent(keyArgs);
        }
    }

    private static void SavePng(Window window, string outputPath)
    {
        window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
        window.UpdateLayout();
        var w = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var h = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(window);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }
}
