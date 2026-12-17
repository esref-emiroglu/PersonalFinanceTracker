using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PersonalFinanceTracker.Core.Infrastructure;
using PersonalFinanceTracker.Core.Services;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class PdfParserAndLocalizationTests
{
    [Fact]
    public void ParseBytes_CompressedTurkishEInvoiceWithToUnicodeCMap_ExtractsAllFieldsAndRuleAutoTag()
    {
        var parser = new PdfReceiptParserService();
        var pdfBytes = BuildCompressedTurkishEInvoicePdf();
        var rules = new List<CategoryRule>
        {
            new(1, 1, "migros", "Market", "Gider", 10, DateTime.UtcNow, "market-fisi")
        };

        var draft = parser.ParseBytes(pdfBytes, "gib-efatura-2026.pdf", rules);

        Assert.True(draft.Success, draft.StatusMessage);
        Assert.Equal(1485.75m, draft.Amount);
        Assert.Equal(new DateTime(2026, 4, 18), draft.Date);
        Assert.Equal("TRY", draft.CurrencyCode);
        Assert.Equal("Gider", draft.SuggestedTransactionType);
        Assert.Equal("Market", draft.SuggestedCategory);
        Assert.Contains("MIGROS", draft.Description.Replace('İ', 'I'), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#e-fatura", draft.SuggestedTags, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("#market-fisi", draft.SuggestedTags, StringComparer.OrdinalIgnoreCase);
        Assert.True(draft.ConfidenceScore >= 0.85d, $"Unexpected confidence score: {draft.ConfidenceScore}");
    }

    [Fact]
    public void ParseBytes_BankReceiptDekont_DetectsCurrencyDateAmountAndTag()
    {
        var parser = new PdfReceiptParserService();
        var content = """
            BT
            /F1 11 Tf
            50 750 Td
            (GARANTI BBVA HAVALE DEKONTU) Tj
            0 -18 Td
            (Description: Consultant Payout) Tj
            0 -18 Td
            (Transaction Date: 2026-05-02) Tj
            0 -18 Td
            (Amount Due: 450.00 USD) Tj
            0 -18 Td
            (Maas Iadesi Dekont) Tj
            ET
            """;
        var pdfBytes = Encoding.Latin1.GetBytes($"%PDF-1.4\n1 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n%%EOF");

        var draft = parser.ParseBytes(pdfBytes, "banka-dekont.pdf");

        Assert.True(draft.Success, draft.StatusMessage);
        Assert.Equal(450.00m, draft.Amount);
        Assert.Equal(new DateTime(2026, 5, 2), draft.Date);
        Assert.Equal("USD", draft.CurrencyCode);
        Assert.Equal("Gelir", draft.SuggestedTransactionType);
        Assert.Contains("#dekont", draft.SuggestedTags, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseBytes_CorruptEncryptedAndTextlessPdf_ReturnsFailureSafely()
    {
        var parser = new PdfReceiptParserService();

        var invalid = parser.ParseBytes(Encoding.UTF8.GetBytes("not a pdf header"), "bad.pdf");
        Assert.False(invalid.Success);
        Assert.False(string.IsNullOrWhiteSpace(invalid.StatusMessage));

        var encrypted = parser.ParseBytes(Encoding.Latin1.GetBytes("%PDF-1.4\n/Encrypt 5 0 R\n%%EOF"), "locked.pdf");
        Assert.False(encrypted.Success);
        Assert.Contains("Encrypt", encrypted.StatusMessage, StringComparison.OrdinalIgnoreCase);

        var imageOnly = parser.ParseBytes(Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj\n<< /Length 12 >>\nstream\nq 1 0 0 1 cm Q\nendstream\nendobj\n%%EOF"), "scan.pdf");
        Assert.False(imageOnly.Success);
        Assert.False(string.IsNullOrWhiteSpace(imageOnly.StatusMessage));
    }

    [Fact]
    public void CategoryRuleStore_AutoTagPreservesSchemaVersion4AndTagsCsvImportedTransactions()
    {
        var root = CreateTempRoot("AutoTagCsv");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            using (var conn = db.OpenReadOnly())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA user_version;";
                Assert.Equal(4L, Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
            }

            var services = FinanceServiceContainer.CreateForDatabase(db);
            var ruleStore = services.CreateCategoryRuleStore();
            ruleStore.AddRule(new CategoryRuleInput("acik-egitim", "Eğitim", "Gider", 25, "egitim2026"));

            var customRules = ruleStore.LoadCustomRules();
            var savedRule = Assert.Single(customRules);
            Assert.Equal("#egitim2026", savedRule.AutoTag);

            using (var conn = db.OpenReadOnly())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA user_version;";
                Assert.Equal(4L, Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
            }

            var csvContent = "Tarih;Açıklama;Tutar\r\n19.04.2026;ACIK-EGITIM KURSU ODEMESI;-1.250,00\r\n";

            var analysis = new SmartCsvImportService().AnalyzeCsv(csvContent, customMapping: null, [], customRules);
            var preview = analysis.Preview;
            Assert.Single(preview.Rows);
            var row = preview.Rows[0];
            Assert.Equal("Eğitim", row.Category);
            Assert.Equal("#egitim2026", row.SuggestedTag);

            var importedCount = new TransactionImportService().CommitImport(db, services.WorkspaceContext.Selected.Id, preview.Rows, accountId: null);
            Assert.Equal(1, importedCount);

            var txVm = services.GetRequiredService<TransactionsViewModel>();
            txVm.Refresh();
            var insertedTx = txVm.AllTransactions.First(t => t.Description.Contains("ACIK-EGITIM", StringComparison.OrdinalIgnoreCase));
            var tagMap = services.CreateTransactionTagStore().LoadAllTagsByTransaction();
            Assert.True(tagMap.TryGetValue(insertedTx.Id, out var tags));
            Assert.Contains("#egitim2026", tags, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void LocalizationService_HasCompleteKeyParityAndSwitchesCoreOutputsToEnglish()
    {
        var root = CreateTempRoot("LocalizationCore");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            var loc = new LocalizationService();
            var trKeys = loc.GetAllKeys(LocalizationService.TurkishLanguageCode);
            var enKeys = loc.GetAllKeys(LocalizationService.EnglishLanguageCode);

            Assert.Equal(trKeys.Count, enKeys.Count);
            foreach (var key in trKeys)
            {
                Assert.Contains(key, enKeys);
                Assert.False(string.IsNullOrWhiteSpace(loc.Get(key, LocalizationService.TurkishLanguageCode)));
                Assert.False(string.IsNullOrWhiteSpace(loc.Get(key, LocalizationService.EnglishLanguageCode)));
            }

            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var services = FinanceServiceContainer.CreateForDatabase(db);
            var settingsVm = new SettingsViewModel(services);
            settingsVm.Refresh();
            Assert.Equal("tr-TR", settingsVm.LanguageCode);

            settingsVm.SetLanguageCode("en-US");
            Assert.Equal("en-US", services.AppPreferenceStore.Load().LanguageCode);
            Assert.True(services.LocalizationService.IsEnglish);

            var alertSvc = services.CreateAlertCenterService();
            var alerts = alertSvc.EvaluateAlerts(DateTime.Today);
            Assert.Contains(alerts, a => a.Title.Contains("Backup", StringComparison.OrdinalIgnoreCase)
                                      || a.Title.Contains("Budget", StringComparison.OrdinalIgnoreCase)
                                      || a.Title.Contains("Recurring", StringComparison.OrdinalIgnoreCase));

            var txVm = services.GetRequiredService<TransactionsViewModel>();
            txVm.Refresh();
            var insights = new SmartInsightsEngine(services.LocalizationService).Analyze(
                DateTime.Today,
                txVm.AllTransactions,
                [],
                [],
                [],
                "TRY");
            Assert.Contains(insights.Cards, i => i.CategoryTag is "Cash Flow" or "Anomaly" or "Investment");

            settingsVm.SetLanguageCode("tr-TR");
            Assert.False(services.LocalizationService.IsEnglish);
        }
        finally
        {
            Cleanup(root);
        }
    }

    internal static byte[] BuildCompressedTurkishEInvoicePdf()
    {
        // Unicode Turkish glyph mapping via CMap ToUnicode + FlateDecode streams
        var cmap = """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CMapType 2 def
            4 beginbfchar
            <01> <00D6>
            <02> <0130>
            <03> <015E>
            <04> <00FC>
            endbfchar
            endcmap
            CMapName currentdict /CMap defineresource pop
            end
            end
            """;

        // 01='Ö', 02='İ', 03='Ş'
        var content = """
            BT
            /F1 11 Tf
            50 750 Td
            (SATICI: M) Tj <02> Tj (GROS T) Tj <02> Tj (CARET A.) Tj <03> Tj (.) Tj
            0 -18 Td
            (e-Fatura No: GIB2026000012345) Tj
            0 -18 Td
            (Fatura Tarihi: 18.04.2026) Tj
            0 -18 Td
            <01> Tj (denecek Tutar: 1.485,75 TL) Tj
            ET
            """;

        var compressedCmap = CompressZlib(Encoding.ASCII.GetBytes(cmap));
        var compressedContent = CompressZlib(Encoding.ASCII.GetBytes(content));

        using var ms = new MemoryStream();
        void WriteAscii(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }

        WriteAscii("%PDF-1.4\n");
        WriteAscii($"1 0 obj\n<< /Filter /FlateDecode /Length {compressedCmap.Length} >>\nstream\n");
        ms.Write(compressedCmap, 0, compressedCmap.Length);
        WriteAscii("\nendstream\nendobj\n");
        WriteAscii($"2 0 obj\n<< /Filter /FlateDecode /Length {compressedContent.Length} >>\nstream\n");
        ms.Write(compressedContent, 0, compressedContent.Length);
        WriteAscii("\nendstream\nendobj\n%%EOF");
        return ms.ToArray();
    }

    private static byte[] CompressZlib(byte[] raw)
    {
        using var outMs = new MemoryStream();
        using (var zlib = new ZLibStream(outMs, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);
        return outMs.ToArray();
    }

    private static string CreateTempRoot(string prefix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"PersonalFinanceTracker.{prefix}", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
    }
}

[Collection(WpfUiTestCollection.Name)]
public sealed class PdfParserAndLocalizationWpfTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void BilingualResourceDictionaries_ScanPdfAutofill_AndOptionalLightShowcaseCapture()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.PdfLocWpf", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        var pdfPath = Path.Combine(root, "migros-efatura.pdf");
        File.WriteAllBytes(pdfPath, PdfParserAndLocalizationTests.BuildCompressedTurkishEInvoicePdf());

        var captureLightShowcase = string.Equals(
            Environment.GetEnvironmentVariable("PFT_CAPTURE_LIGHT_SHOWCASE"),
            "1",
            StringComparison.Ordinal);

        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var services = FinanceServiceContainer.CreateForDatabase(db);
            services.CreateCategoryRuleStore().AddRule(new CategoryRuleInput("migros", "Market", "Gider", 10, "market-fisi"));

            wpf.Invoke(() =>
            {
                try
                {
                    var trDict = new ResourceDictionary { Source = new Uri("pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/Strings.tr-TR.xaml", UriKind.Absolute) };
                    var enDict = new ResourceDictionary { Source = new Uri("pack://application:,,,/PersonalFinanceTracker.Wpf;component/Styles/Strings.en-US.xaml", UriKind.Absolute) };

                    Assert.Equal(trDict.Keys.Count, enDict.Keys.Count);
                    foreach (var key in trDict.Keys)
                    {
                        Assert.True(enDict.Contains(key), $"Strings.en-US.xaml is missing resource key '{key}'.");
                        Assert.False(string.IsNullOrWhiteSpace(trDict[key]?.ToString()), $"Strings.tr-TR.xaml key '{key}' is empty.");
                        Assert.False(string.IsNullOrWhiteSpace(enDict[key]?.ToString()), $"Strings.en-US.xaml key '{key}' is empty.");
                    }

                    // 1. Verify TransactionEntryWindow.ApplyScannedPdf autofill + Attachment queueing
                    var customRules = services.CreateCategoryRuleStore().LoadCustomRules();
                    var entry = new TransactionEntryWindow(
                        ["Diğer", "Market", "Faturalar"],
                        pdfParser: services.PdfReceiptParserService,
                        customRules: customRules);
                    try
                    {
                        var draft = entry.ApplyScannedPdf(pdfPath);
                        Assert.True(draft.Success, draft.StatusMessage);

                        var amountBox = Assert.IsType<TextBox>(entry.FindName("AmountBox"));
                        var descBox = Assert.IsType<TextBox>(entry.FindName("DescriptionBox"));
                        var catBox = Assert.IsType<ComboBox>(entry.FindName("CategoryBox"));
                        var tagsBox = Assert.IsType<TextBox>(entry.FindName("TagsBox"));
                        var dateBox = Assert.IsType<DatePicker>(entry.FindName("DateBox"));

                        Assert.Contains("1.485,75", amountBox.Text, StringComparison.Ordinal);
                        Assert.Equal(new DateTime(2026, 4, 18), dateBox.SelectedDate);
                        Assert.Contains("MIGROS", descBox.Text.Replace('İ', 'I'), StringComparison.OrdinalIgnoreCase);
                        Assert.Equal("Market", catBox.Text);
                        Assert.Contains("#e-fatura", tagsBox.Text, StringComparison.OrdinalIgnoreCase);
                        Assert.Contains("#market-fisi", tagsBox.Text, StringComparison.OrdinalIgnoreCase);
                        Assert.Contains(pdfPath, entry.PendingAttachmentPaths);
                    }
                    finally
                    {
                        entry.Close();
                    }

                    // 2. Verify live EN language swap on open MainWindow
                    var main = new MainWindow(services)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = 0,
                        Top = 0,
                        Width = 1920,
                        Height = 1080
                    };
                    try
                    {
                        main.Show();
                        main.UpdateLayout();

                        var headerTitle = Assert.IsType<TextBlock>(main.FindName("HeaderPageTitle"));
                        Assert.Equal("Genel Bakış", headerTitle.Text);

                        LocalizationManager.ApplyLanguage("en-US", services.LocalizationService);
                        main.UpdateLayout();
                        Assert.Equal("Overview", headerTitle.Text);
                        Assert.Equal("Financial Dashboard", Application.Current.Resources["Str.Dashboard.Title"]);

                        var settingsBtn = Assert.IsType<Button>(main.FindName("SettingsNavButton"));
                        settingsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, settingsBtn));
                        main.UpdateLayout();
                        Assert.Equal("Settings & Backups", headerTitle.Text);

                        // Switch back to Turkish + apply Light Theme (and optionally capture 1920x1080 light showcase)
                        LocalizationManager.ApplyLanguage("tr-TR", services.LocalizationService);
                        ThemeManager.ApplyTheme(AppThemeMode.Light);
                        Assert.True(ThemeManager.IsLightActive);

                        var overviewBtn = Assert.IsType<Button>(main.FindName("OverviewNavButton"));
                        overviewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, overviewBtn));
                        main.UpdateLayout();

                        if (captureLightShowcase)
                        {
                            var docsDir = Path.GetFullPath(Path.Combine(
                                AppContext.BaseDirectory,
                                "..", "..", "..", "..", "docs", "screenshots"));
                            Directory.CreateDirectory(docsDir);
                            SavePng(main, Path.Combine(docsDir, "dashboard-light.png"));

                            var reportsBtn = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                            reportsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, reportsBtn));
                            main.UpdateLayout();
                            SavePng(main, Path.Combine(docsDir, "reports-light.png"));
                        }
                    }
                    finally
                    {
                        main.Close();
                    }
                }
                finally
                {
                    LocalizationManager.ApplyLanguage("tr-TR", services.LocalizationService);
                    ThemeManager.ApplyTheme(AppThemeMode.Dark);
                }
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static void SavePng(Window window, string outputPath)
    {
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
