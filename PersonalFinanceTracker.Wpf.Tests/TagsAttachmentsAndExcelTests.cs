using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class TagsAttachmentsAndExcelTests
{
    [Fact]
    public void TransactionTagStore_NormalizesMultiTags_ComputesCostSummaries_AndGlobalSearchFindsHashtags()
    {
        var root = CreateTempRoot("Tags");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(path, root);
            var container = FinanceServiceContainer.CreateForDatabase(db);
            var txStore = container.CreateTransactionWriteStore();
            var tagStore = container.CreateTransactionTagStore();

            var hotelId = txStore.Add(new FinanceTransaction(0, "Gider", "Otel Rezervasyonu", 8_500m, "Seyahat", new DateTime(2026, 12, 5)));
            var flightId = txStore.Add(new FinanceTransaction(0, "Gider", "Uçak Bileti", 4_200m, "Seyahat", new DateTime(2026, 12, 6)));
            var refundId = txStore.Add(new FinanceTransaction(0, "Gelir", "İş Seyahati İadesi", 1_500m, "İade", new DateTime(2026, 12, 7)));

            tagStore.SetTagsForTransaction(hotelId, ["tatil2026", "#İş Gideri"]);
            tagStore.SetTagsForTransaction(flightId, ["#TATİL2026"]);
            tagStore.SetTagsForTransaction(refundId, ["#tatil2026"]);

            var hotelTags = tagStore.LoadTagsForTransaction(hotelId);
            Assert.Contains("#tatil2026", hotelTags);
            Assert.Contains("#iş-gideri", hotelTags);

            var allTxs = container.CreateReadOnlyStore().Load().Transactions;
            var summaries = tagStore.BuildTagCostSummaries(allTxs);
            var holidaySummary = Assert.Single(summaries, s => s.Tag == "#tatil2026");
            Assert.Equal(3, holidaySummary.TransactionCount);
            Assert.Equal(12_700m, holidaySummary.ExpenseTotal);
            Assert.Equal(1_500m, holidaySummary.IncomeTotal);
            Assert.Equal(-11_200m, holidaySummary.NetTotal);

            // TransactionsViewModel filters by SelectedTag and hashtag search
            var txVm = container.GetRequiredService<TransactionsViewModel>();
            txVm.Refresh();
            txVm.SelectedTag = "#iş-gideri";
            Assert.Single(txVm.FilteredTransactions, t => t.Id == hotelId);

            txVm.SelectedTag = null;
            txVm.SearchQuery = "#tatil2026";
            Assert.Equal(3, txVm.FilteredCount);

            // GlobalSearchService finds #etiket summary + tagged transactions
            var searchResults = container.GlobalSearchService.Search("#tatil2026");
            Assert.Contains(searchResults, r => r.Kind == CommandPaletteItemKind.Tag && r.Title == "#tatil2026");
            Assert.Contains(searchResults, r => r.Kind == CommandPaletteItemKind.Transaction && r.Title == "Otel Rezervasyonu");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void AttachmentService_ValidatesExtensions_BlocksTraversal_AndDeletesFilesWithTransaction()
    {
        var root = CreateTempRoot("Attachments");
        var path = Path.Combine(root, "transactions-preview.db");
        var sampleDir = Path.Combine(root, "Samples");
        Directory.CreateDirectory(sampleDir);

        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(path, root);
            var container = FinanceServiceContainer.CreateForDatabase(db);
            var txId = container.CreateTransactionWriteStore().Add(
                new FinanceTransaction(0, "Gider", "Bilgisayar Faturası", 19_500m, "Teknoloji", DateTime.Today));

            var attachments = container.CreateAttachmentService();

            // Invalid extension rejected
            var badFile = Path.Combine(sampleDir, "malware.exe");
            File.WriteAllBytes(badFile, [0x4D, 0x5A, 0x90]);
            Assert.Throws<ArgumentException>(() => attachments.AttachFile(txId, badFile));

            // Path traversal rejected
            Assert.Throws<UnauthorizedAccessException>(() => attachments.ResolveAttachmentPath("..\\secret.pdf"));
            Assert.Throws<UnauthorizedAccessException>(() => attachments.ResolveAttachmentPath("../evil/fatura.png"));

            // Valid PDF & PNG attachment stored under Attachments/ with SHA-256
            var pdfPath = Path.Combine(sampleDir, "fatura.pdf");
            File.WriteAllBytes(pdfPath, "%PDF-1.4 sample receipt"u8.ToArray());
            var pdfMeta = attachments.AttachFile(txId, pdfPath);

            var pngPath = Path.Combine(sampleDir, "fis.png");
            File.WriteAllBytes(pngPath, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            var pngMeta = attachments.AttachFile(txId, pngPath);

            var storedPdfFullPath = attachments.ResolveAttachmentPath(pdfMeta.StoredFileName);
            var storedPngFullPath = attachments.ResolveAttachmentPath(pngMeta.StoredFileName);
            Assert.True(File.Exists(storedPdfFullPath));
            Assert.True(File.Exists(storedPngFullPath));
            Assert.Equal(2, attachments.LoadForTransaction(txId).Count);

            // Encrypted backup reports preserved attachment metadata count
            var pftbakPath = Path.Combine(root, "with-attachments.pftbak");
            var exportRes = container.EncryptedBackupService.ExportEncryptedBackup(pftbakPath, "StrongPass#2026");
            Assert.Equal(2, exportRes.AttachmentMetadataCount);

            // Deleting parent transaction cleans up physical receipt files and DB rows automatically
            container.CreateTransactionWriteStore().Delete(txId);
            Assert.Empty(attachments.LoadForTransaction(txId));
            Assert.False(File.Exists(storedPdfFullPath));
            Assert.False(File.Exists(storedPngFullPath));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void ExcelWorkbookExporter_ProducesValidOpenXmlArchive_WithAllFivePopulatedSheets()
    {
        var root = CreateTempRoot("ExcelExport");
        var path = Path.Combine(root, "transactions-preview.db");
        var xlsxPath = Path.Combine(root, "rapor.xlsx");

        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(path, root);
            var demoId = new DemoWorkspaceSeeder(db).SeedOrResetDemoWorkspace();

            var container = FinanceServiceContainer.CreateForDatabase(db);
            container.WorkspaceContext.Load(container.WorkspaceStore.LoadCatalog());
            container.WorkspaceContext.Select(container.WorkspaceStore.LoadCatalog().Workspaces.Single(w => w.Id == demoId));

            var reportsVm = container.GetRequiredService<ReportsViewModel>();
            reportsVm.SetRange(DateTime.Today.AddMonths(-6), DateTime.Today);
            var data = reportsVm.BuildExcelWorkbookData();

            ExcelWorkbookExporter.Export(xlsxPath, data);
            Assert.True(File.Exists(xlsxPath));
            Assert.True(new FileInfo(xlsxPath).Length > 2_000);

            using var archive = ZipFile.OpenRead(xlsxPath);
            Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
            Assert.NotNull(archive.GetEntry("_rels/.rels"));
            Assert.NotNull(archive.GetEntry("xl/workbook.xml"));
            Assert.NotNull(archive.GetEntry("xl/styles.xml"));

            var workbookXml = XDocument.Load(archive.GetEntry("xl/workbook.xml")!.Open());
            var ns = XNamespace.Get("http://schemas.openxmlformats.org/spreadsheetml/2006/main");
            var sheetNames = workbookXml.Descendants(ns + "sheet")
                .Select(el => el.Attribute("name")?.Value)
                .ToList();

            Assert.Equal(
                ["Yönetici Özeti", "İşlemler", "Yatırımlar & Portföy", "Kredi Kartları & Taksitler", "Bütçeler & Hedefler", "Yıllık Mali Özet"],
                sheetNames);

            for (var i = 1; i <= 6; i++)
            {
                var entry = archive.GetEntry($"xl/worksheets/sheet{i}.xml");
                Assert.NotNull(entry);
                var doc = XDocument.Load(entry!.Open());
                Assert.True(doc.Descendants(ns + "row").Count() >= 2, $"Sheet {i} rows expected >= 2");
            }

            // Confirm Demo transactions & #etiket tags appear in sheet2 (İşlemler)
            var txSheetXml = XDocument.Load(archive.GetEntry("xl/worksheets/sheet2.xml")!.Open()).ToString();
            Assert.Contains("Netflix Premium Abonelik", txSheetXml, StringComparison.Ordinal);
            Assert.Contains("#abonelik", txSheetXml, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void AppPreferenceStore_AndDailySilentBackup_RoundTripTrayAndBackupSchedule()
    {
        var root = CreateTempRoot("PrefsTrayBackup");
        var path = Path.Combine(root, "transactions-preview.db");

        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(path, root);
            var container = FinanceServiceContainer.CreateForDatabase(db);

            var settingsVm = container.GetRequiredService<SettingsViewModel>();
            settingsVm.MinimizeToTrayOnClose = true;
            settingsVm.DailySilentBackupEnabled = true;
            settingsVm.SaveSettings();

            var reloaded = container.AppPreferenceStore.Load();
            Assert.True(reloaded.MinimizeToTrayOnClose);
            Assert.True(reloaded.DailySilentBackupEnabled);

            // Clear any backups created during SaveSettings so EnsureDailyBackupIfDue runs cleanly
            var backupDir = container.BackupRestoreService.BackupDirectory;
            if (Directory.Exists(backupDir))
            {
                foreach (var f in Directory.GetFiles(backupDir, "*.db"))
                    File.Delete(f);
            }

            var firstRun = container.BackupRestoreService.EnsureDailyBackupIfDue(DateTime.Now);
            Assert.NotNull(firstRun);
            var secondRunSameDay = container.BackupRestoreService.EnsureDailyBackupIfDue(DateTime.Now);
            Assert.Null(secondRunSameDay);
        }
        finally
        {
            Cleanup(root);
        }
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
