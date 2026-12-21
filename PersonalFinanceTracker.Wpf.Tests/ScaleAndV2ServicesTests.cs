using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class ScaleAndV2ServicesTests(ITestOutputHelper output)
{
    [Fact]
    public void ConsolidatedWealthService_AggregatesMultipleWorkspaces_AndRespectsExcludeDemoToggle()
    {
        var root = CreateTempRoot("ConsWealth");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);

            // Seed second Business workspace with bank balance + loan + receivable
            var businessId = new WorkspaceStore(db).Create("Yazılım A.Ş.", WorkspaceType.Business);
            var businessBank = new FinancialAccountStore(db, businessId).Create(new FinancialAccountInput(
                "Şirket Vadesiz", FinancialAccountType.Bank, "İş Bankası", "TRY", 200_000m, 0m, 0m));
            new LoanAndDebtStore(db, businessId).CreateLoan(new LoanInput(
                "Ticari Kredi", "Garanti", LoanTypes.Need, "TRY", 50_000m, 2.5m, InterestRatePeriod.Monthly, 12,
                DateTime.Today, DateTime.Today.AddMonths(1)));
            new LoanAndDebtStore(db, businessId).CreateDebt(new PersonalDebtInput(
                PersonalDebtDirection.Receivable, "Müşteri X", "Fatura Alacağı", "TRY", 30_000m, DateTime.Today,
                DateTime.Today.AddDays(15), businessBank));

            // Seed Demo workspace
            var demoId = new DemoWorkspaceSeeder(db).SeedOrResetDemoWorkspace();
            Assert.True(demoId > 0);

            var service = new ConsolidatedWealthService(db);

            // Exclude Demo
            var reportNoDemo = service.BuildReport(excludeDemoWorkspace: true, baseCurrency: "TRY");
            Assert.Equal("TRY", reportNoDemo.BaseCurrency);
            Assert.True(reportNoDemo.ExcludeDemoWorkspace);
            Assert.Equal(2, reportNoDemo.IncludedWorkspaceCount);
            Assert.DoesNotContain(reportNoDemo.Workspaces, w => w.IsDemoWorkspace);
            var bizBreakdown = Assert.Single(reportNoDemo.Workspaces, w => w.WorkspaceId == businessId);
            Assert.Equal(200_000m, bizBreakdown.LiquidAssets);
            Assert.Equal(30_000m, bizBreakdown.OpenReceivables);
            Assert.Equal(50_000m, bizBreakdown.LoanRemainingPrincipal);
            Assert.Equal(180_000m, bizBreakdown.NetWorth);
            var weightSum = reportNoDemo.Workspaces.Sum(w => w.WeightPercent);
            Assert.InRange(weightSum, 99.5m, 100.5m);

            // Include Demo
            var reportWithDemo = service.BuildReport(excludeDemoWorkspace: false, baseCurrency: "TRY");
            Assert.Equal(3, reportWithDemo.IncludedWorkspaceCount);
            Assert.Contains(reportWithDemo.Workspaces, w => w.IsDemoWorkspace && w.WorkspaceId == demoId);
            Assert.NotEqual(reportNoDemo.TotalNetWorth, reportWithDemo.TotalNetWorth);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void AnnualTaxAndSummaryService_ComputesRealizedPnLDividendsLoanInterestTaggedExpenses_AndExportsSixSheetExcel()
    {
        var root = CreateTempRoot("AnnualTax");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var xlsxPath = Path.Combine(root, "annual-v2.xlsx");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var container = FinanceServiceContainer.CreateForDatabase(db);
            var targetYear = DateTime.Today.Year;

            // Add investment holding, partial sell (realized P&L), and dividend in targetYear
            var tryBank = Assert.Single(container.CreateAccountStore().Load(), a => a.Type == FinancialAccountType.Bank && a.CurrencyCode == "TRY");
            var holdingId = container.CreateInvestmentStore().Create(new InvestmentHoldingInput(
                "THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, 100m, 200m, 300m, "TRY",
                new DateTime(targetYear, 2, 1), "Vergi test hissesi"));
            container.CreateInvestmentTransactionStore().Record(new InvestmentTransactionInput(
                holdingId, InvestmentTransactionType.Sell, 40m, 300m, 0m, tryBank.Id,
                new DateTime(targetYear, 6, 15), "Kısmi realizasyon"));
            container.CreateInvestmentTransactionStore().Record(new InvestmentTransactionInput(
                holdingId, InvestmentTransactionType.Dividend, 0m, 0m, 0m, tryBank.Id,
                new DateTime(targetYear, 7, 1), "Temettü", GrossDividendAmount: 1_500m));

            // Add loan and pay 1 installment in targetYear -> yields positive paid loan interest
            var loanId = container.CreateLoanAndDebtStore().CreateLoan(new LoanInput(
                "Eğitim Kredisi", "Akbank", LoanTypes.Need, "TRY", 60_000m, 3.0m, InterestRatePeriod.Monthly, 12,
                new DateTime(targetYear, 1, 1), new DateTime(targetYear, 2, 1), 0, tryBank.Id));
            container.CreateLoanAndDebtStore().RecordNextInstallmentPayment(loanId, tryBank.Id, new DateTime(targetYear, 2, 1));

            // Add tagged expense under #is-gideri and #egitim
            var txId = container.CreateTransactionWriteStore().Add(new FinanceTransaction(
                0, "Gider", "Yazılım Lisansı & Kurs", 8_500m, "Eğitim", new DateTime(targetYear, 5, 10), tryBank.Id));
            container.CreateTransactionTagStore().SetTagsForTransaction(txId, ["#is-gideri", "#egitim"]);

            var summary = container.AnnualTaxAndSummaryService.BuildAnnualSummary(db, 1, targetYear, "TRY");
            Assert.Equal(targetYear, summary.Year);
            Assert.Equal(12, summary.Months.Count);
            Assert.Equal(4_000m, summary.TotalRealizedProfitLossBase); // 40 * (300 - 200)
            Assert.Equal(1_500m, summary.TotalDividendIncomeBase);
            Assert.Equal(1_800m, summary.TotalLoanInterestPaidBase); // 60,000 * 3% = 1,800 interest on installment #1
            Assert.Contains(summary.HighlightedTaxTagExpenses, t => t.Tag == "#is-gideri" && t.ExpenseAmount >= 8_500m);
            Assert.Contains(summary.HighlightedTaxTagExpenses, t => t.Tag == "#egitim" && t.ExpenseAmount >= 8_500m);

            // Export 6-sheet Excel workbook from ReportsViewModel
            var reportsVm = container.GetRequiredService<ReportsViewModel>();
            reportsVm.SelectedTaxYear = targetYear;
            reportsVm.Refresh();
            var excelData = reportsVm.BuildExcelWorkbookData();
            Assert.NotNull(excelData.AnnualSummary);

            ExcelWorkbookExporter.Export(xlsxPath, excelData);
            using var zip = ZipFile.OpenRead(xlsxPath);
            var wbDoc = XDocument.Load(zip.GetEntry("xl/workbook.xml")!.Open());
            var ns = XNamespace.Get("http://schemas.openxmlformats.org/spreadsheetml/2006/main");
            var sheets = wbDoc.Descendants(ns + "sheet").Select(s => s.Attribute("name")?.Value).ToList();
            Assert.Equal(6, sheets.Count);
            Assert.Equal("Yıllık Mali Özet", sheets[5]);

            var sheet6 = XDocument.Load(zip.GetEntry("xl/worksheets/sheet6.xml")!.Open()).ToString();
            Assert.Contains("Gerçekleşen Yatırım Kâr/Zararı", sheet6, StringComparison.Ordinal);
            Assert.Contains("#is-gideri", sheet6, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task DatabaseMaintenanceService_CreatesIndexes_CleansOrphansAndFiles_AndVacuumsWithOkIntegrity()
    {
        var root = CreateTempRoot("DbMaint");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var container = FinanceServiceContainer.CreateForDatabase(db);

            // Create and then remove sidecar tables via legitimate entries, plus insert orphan rows directly for test
            var txId = container.CreateReadOnlyStore().Load().Transactions[0].Id;
            container.CreateTransactionSplitStore().SetSplits(txId, [new TransactionSplitInput("Market", container.CreateReadOnlyStore().Load().Transactions[0].Amount)]);
            container.CreateTransactionTagStore().SetTagsForTransaction(txId, ["#aktif"]);
            var debtId = container.CreateLoanAndDebtStore().CreateDebt(new PersonalDebtInput(
                PersonalDebtDirection.Payable, "Orphan Kişi", "Test", "TRY", 1_000m, DateTime.Today));
            container.CreateLoanAndDebtStore().RecordDebtSettlement(debtId, 200m, DateTime.Today);

            // Insert fake orphan rows pointing to nonexistent TransactionId = 999999 and DebtId = 999999
            using (var conn = db.OpenReadWrite())
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO TransactionSplits (WorkspaceId, TransactionId, Category, Amount, Notes, SortOrder) VALUES (1, 999999, 'Yetim', '10.00', '', 0);
                    INSERT INTO TransactionTags (WorkspaceId, TransactionId, Tag, CreatedAtUtc) VALUES (1, 999999, '#yetim', '2026-01-01T00:00:00Z');
                    INSERT INTO PersonalDebtPayments (WorkspaceId, DebtId, PaymentDate, Amount, AccountId, CreatedTransactionId, Notes, CreatedAtUtc) VALUES (1, 999999, '2026-01-01', '50.00', NULL, NULL, '', '2026-01-01T00:00:00Z');
                    """;
                cmd.ExecuteNonQuery();
            }

            // Drop an orphan PDF file inside Attachments/
            var attachmentsDir = container.CreateAttachmentService().AttachmentsDirectory;
            Directory.CreateDirectory(attachmentsDir);
            var orphanFilePath = Path.Combine(attachmentsDir, "orphan-receipt-999.pdf");
            File.WriteAllBytes(orphanFilePath, "%PDF-1.4 orphan"u8.ToArray());

            var versionBefore = ReadUserVersion(dbPath);

            // InspectHealth must detect orphans cleanly (strictly read-only)
            var preHealth = container.DatabaseMaintenanceService.InspectHealth();
            Assert.True(preHealth.IsHealthy);
            Assert.Equal("ok", preHealth.IntegrityStatus, ignoreCase: true);
            Assert.Equal(1, preHealth.OrphanSplitRows);
            Assert.Equal(1, preHealth.OrphanTagRows);
            Assert.Equal(1, preHealth.OrphanDebtPaymentRows);
            Assert.Equal(1, preHealth.OrphanAttachmentFiles);
            Assert.True(preHealth.TotalOrphanItems >= 4);

            // Optimize & clean
            var optResult = await container.DatabaseMaintenanceService.OptimizeAndCleanAsync();
            Assert.True(File.Exists(optResult.PreMaintenanceBackupPath));
            Assert.Equal("ok", optResult.PostIntegrityStatus, ignoreCase: true);
            Assert.True(optResult.CleanedOrphanRows >= 3);
            Assert.Equal(1, optResult.CleanedOrphanFiles);
            Assert.False(File.Exists(orphanFilePath));

            var postHealth = container.DatabaseMaintenanceService.InspectHealth();
            Assert.Equal(0, postHealth.MissingRecommendedIndexCount);
            Assert.Equal(0, postHealth.TotalOrphanItems);
            Assert.Equal(versionBefore, ReadUserVersion(dbPath));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void TenThousandTransactionsStressTest_DashboardTransactionsAndReports_CompleteWithinLatencyThresholds()
    {
        var root = CreateTempRoot("Stress10K");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);

            // Bulk-seed 10,000 synthetic transactions + 1,000 tags + 200 split lines inside a single fast SQLite transaction
            var baseDate = DateTime.Today;
            var categories = new[] { "Market", "Kira", "Ulaşım", "Faturalar", "Restoran", "Eğitim", "Sağlık", "Maaş" };
            var insertedIds = new List<int>(10_000);

            using (var conn = db.OpenReadWrite())
            using (var tx = conn.BeginTransaction(deferred: false))
            {
                using (var splitTable = conn.CreateCommand())
                {
                    splitTable.Transaction = tx;
                    splitTable.CommandText = """
                        CREATE TABLE IF NOT EXISTS TransactionSplits (
                            Id INTEGER PRIMARY KEY AUTOINCREMENT,
                            WorkspaceId INTEGER NOT NULL,
                            TransactionId INTEGER NOT NULL,
                            Category TEXT NOT NULL,
                            Amount TEXT NOT NULL,
                            Notes TEXT NOT NULL DEFAULT '',
                            SortOrder INTEGER NOT NULL DEFAULT 0
                        );
                        CREATE TABLE IF NOT EXISTS TransactionTags (
                            Id INTEGER PRIMARY KEY AUTOINCREMENT,
                            WorkspaceId INTEGER NOT NULL,
                            TransactionId INTEGER NOT NULL,
                            Tag TEXT NOT NULL,
                            CreatedAtUtc TEXT NOT NULL
                        );
                        """;
                    splitTable.ExecuteNonQuery();
                }

                using var insTx = conn.CreateCommand();
                insTx.Transaction = tx;
                insTx.CommandText =
                    "INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate, WorkspaceId, AccountId) " +
                    "VALUES ($type, $desc, $amt, $cat, $date, 1, NULL); SELECT last_insert_rowid();";
                var pType = insTx.Parameters.Add("$type", SqliteType.Text);
                var pDesc = insTx.Parameters.Add("$desc", SqliteType.Text);
                var pAmt = insTx.Parameters.Add("$amt", SqliteType.Text);
                var pCat = insTx.Parameters.Add("$cat", SqliteType.Text);
                var pDate = insTx.Parameters.Add("$date", SqliteType.Text);

                for (var i = 0; i < 10_000; i++)
                {
                    var isIncome = i % 10 == 0;
                    var cat = isIncome ? "Maaş" : categories[i % (categories.Length - 1)];
                    pType.Value = isIncome ? "Gelir" : "Gider";
                    pDesc.Value = $"StresTest Kayıt #{i:D5} {cat}";
                    pAmt.Value = (100m + (i % 500)).ToString("0.00", CultureInfo.InvariantCulture);
                    pCat.Value = cat;
                    pDate.Value = baseDate.AddDays(-(i % 730)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    insertedIds.Add(Convert.ToInt32(insTx.ExecuteScalar(), CultureInfo.InvariantCulture));
                }

                using var insTag = conn.CreateCommand();
                insTag.Transaction = tx;
                insTag.CommandText = "INSERT INTO TransactionTags (WorkspaceId, TransactionId, Tag, CreatedAtUtc) VALUES (1, $txId, $tag, '2026-01-01T00:00:00Z');";
                var ptId = insTag.Parameters.Add("$txId", SqliteType.Integer);
                var ptTag = insTag.Parameters.Add("$tag", SqliteType.Text);
                for (var i = 0; i < 1_000; i++)
                {
                    ptId.Value = insertedIds[i];
                    ptTag.Value = i % 2 == 0 ? "#test10k" : "#is-gideri";
                    insTag.ExecuteNonQuery();
                }

                using var insSplit = conn.CreateCommand();
                insSplit.Transaction = tx;
                insSplit.CommandText = "INSERT INTO TransactionSplits (WorkspaceId, TransactionId, Category, Amount, Notes, SortOrder) VALUES (1, $txId, $cat, $amt, '', $ord);";
                var psId = insSplit.Parameters.Add("$txId", SqliteType.Integer);
                var psCat = insSplit.Parameters.Add("$cat", SqliteType.Text);
                var psAmt = insSplit.Parameters.Add("$amt", SqliteType.Text);
                var psOrd = insSplit.Parameters.Add("$ord", SqliteType.Integer);
                for (var i = 1; i <= 100; i++)
                {
                    var id = insertedIds[i];
                    decimal half = Math.Round((100m + (i % 500)) / 2m, 2);
                    psId.Value = id; psCat.Value = "Market"; psAmt.Value = half.ToString("0.00", CultureInfo.InvariantCulture); psOrd.Value = 0;
                    insSplit.ExecuteNonQuery();
                    psId.Value = id; psCat.Value = "Ulaşım"; psAmt.Value = ((100m + (i % 500)) - half).ToString("0.00", CultureInfo.InvariantCulture); psOrd.Value = 1;
                    insSplit.ExecuteNonQuery();
                }

                tx.Commit();
            }

            var container = FinanceServiceContainer.CreateForDatabase(db);
            var createdIndexes = container.DatabaseMaintenanceService.EnsureRecommendedIndexes();
            Assert.True(createdIndexes > 0);

            // Benchmark 1: DashboardViewModel.Refresh()
            var dashVm = container.GetRequiredService<DashboardViewModel>();
            var swDash = Stopwatch.StartNew();
            dashVm.Refresh();
            swDash.Stop();
            Assert.True(dashVm.Transactions.Count >= 10_000);

            // Benchmark 2: TransactionsViewModel.Refresh() + search + category/tag filtering
            var txVm = container.GetRequiredService<TransactionsViewModel>();
            var swTx = Stopwatch.StartNew();
            txVm.Refresh();
            txVm.SelectedCategory = "Kira";
            txVm.SearchQuery = "StresTest";
            txVm.SelectedTag = "#test10k";
            swTx.Stop();
            Assert.True(txVm.AllTransactions.Count >= 10_000);
            Assert.True(txVm.FilteredCount > 0);

            // Benchmark 3: ReportsViewModel.Refresh() (annual + consolidated wealth + projections + insights)
            var repVm = container.GetRequiredService<ReportsViewModel>();
            var swRep = Stopwatch.StartNew();
            repVm.SetRange(baseDate.AddMonths(-6), baseDate);
            swRep.Stop();
            Assert.NotNull(repVm.CurrentReport);
            Assert.NotNull(repVm.AnnualTaxSummary);
            Assert.NotNull(repVm.ConsolidatedWealth);

            output.WriteLine(
                $"[10K Benchmark] IndexCount={createdIndexes} | TotalTx={txVm.AllTransactions.Count:N0} | " +
                $"Dashboard={swDash.ElapsedMilliseconds} ms | Transactions+Filter={swTx.ElapsedMilliseconds} ms | Reports={swRep.ElapsedMilliseconds} ms");

            Assert.True(swDash.ElapsedMilliseconds < 3_000, $"Dashboard 10K exceeded threshold: {swDash.ElapsedMilliseconds} ms");
            Assert.True(swTx.ElapsedMilliseconds < 2_000, $"Transactions 10K exceeded threshold: {swTx.ElapsedMilliseconds} ms");
            Assert.True(swRep.ElapsedMilliseconds < 4_000, $"Reports 10K exceeded threshold: {swRep.ElapsedMilliseconds} ms");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static int ReadUserVersion(string dbPath)
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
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
public sealed class V2WpfShowcaseAndVirtualizationTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void V2Screens_AndVirtualization_RenderCleanlyAt1920x1080_And1280x720()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.V2Showcase", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);

            // Seed rich loan & receivable/payable data so LoansAndDebtsView showcase is populated
            var loans = new LoanAndDebtStore(db, 1);
            var bankId = new FinancialAccountStore(db, 1).Load().FirstOrDefault(a => a.Type == FinancialAccountType.Bank)?.Id;
            loans.CreateLoan(new LoanInput("Konut Kredisi", "Garanti BBVA", LoanTypes.Mortgage, "TRY", 1_200_000m, 2.89m, InterestRatePeriod.Monthly, 120, DateTime.Today.AddMonths(-6), DateTime.Today.AddMonths(-5), 6, bankId));
            loans.CreateLoan(new LoanInput("Taşıt Kredisi", "İş Bankası", LoanTypes.Auto, "TRY", 450_000m, 3.35m, InterestRatePeriod.Monthly, 36, DateTime.Today.AddMonths(-3), DateTime.Today.AddMonths(-2), 3, bankId));
            loans.CreateDebt(new PersonalDebtInput(PersonalDebtDirection.Receivable, "Mert Kaya", "Proje Danışmanlık Alacağı", "TRY", 25_000m, DateTime.Today.AddDays(-10), DateTime.Today.AddDays(12), bankId));
            loans.CreateDebt(new PersonalDebtInput(PersonalDebtDirection.Payable, "Delta Donanım", "Sunucu Ekipman Bakiyesi", "TRY", 14_500m, DateTime.Today.AddDays(-5), DateTime.Today.AddDays(8), bankId));

            // Add a second business workspace so Consolidated Wealth renders multiple rows
            var bizId = new WorkspaceStore(db).Create("Portföy İşletme", WorkspaceType.Business);
            new FinancialAccountStore(db, bizId).Create(new FinancialAccountInput("Kurumsal Vadesiz", FinancialAccountType.Bank, "Yapı Kredi", "TRY", 185_000m, 0m, 0m));

            var captureRepoDocs = string.Equals(
                Environment.GetEnvironmentVariable("PFT_CAPTURE_SHOWCASE"),
                "1",
                StringComparison.Ordinal);

            var docsDir = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..", "docs", "screenshots"));

            wpf.Invoke(() =>
            {
                var main = new MainWindow(db)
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

                    // Verify virtualization flags on TransactionsView and LoansAndDebtsView
                    var txBtn = Assert.IsType<Button>(main.FindName("TransactionsNavButton"));
                    txBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txBtn));
                    main.UpdateLayout();
                    var txView = Assert.IsType<TransactionsView>(Assert.IsType<ContentControl>(main.FindName("TransactionsPage")).Content);
                    var txGrid = Assert.IsType<DataGrid>(txView.FindName("TransactionsGrid"));
                    Assert.True(txGrid.EnableRowVirtualization);
                    Assert.True(VirtualizingPanel.GetIsVirtualizing(txGrid));

                    var screens = new (string NavButtonName, string FileName)[]
                    {
                        ("OverviewNavButton", "dashboard.png"),
                        ("TransactionsNavButton", "transactions.png"),
                        ("AccountsNavButton", "accounts.png"),
                        ("LoansNavButton", "loans.png"),
                        ("InvestmentsNavButton", "investments.png"),
                        ("SavingsGoalsNavButton", "savings.png"),
                        ("ReportsNavButton", "reports.png"),
                        ("PaymentCalendarNavButton", "payment-calendar.png"),
                        ("SettingsNavButton", "settings.png")
                    };

                    foreach (var (navName, fileName) in screens)
                    {
                        var btn = Assert.IsType<Button>(main.FindName(navName));
                        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
                        main.UpdateLayout();

                        if (navName == "InvestmentsNavButton"
                            && Assert.IsType<ContentControl>(main.FindName("InvestmentsPage")).Content is InvestmentsView invView
                            && invView.DataContext is InvestmentsViewModel invVm
                            && invVm.AllHoldings.Count > 0)
                        {
                            // Capture full uncovered Holdings table first to verify zero right clipping
                            if (captureRepoDocs)
                            {
                                Directory.CreateDirectory(docsDir);
                                SavePng(main, Path.Combine(docsDir, fileName));
                            }
                            invView.OpenAssetDetail(invVm.AllHoldings[0]);
                            if (invView.FindName("InvestmentsScrollViewer") is ScrollViewer sv)
                                sv.ScrollToTop();
                            invView.UpdateLayout();
                            main.UpdateLayout();
                            invView.CloseAssetDrawer();
                            if (invView.FindName("InvestmentsScrollViewer") is ScrollViewer sv2)
                                sv2.ScrollToTop();

                            invView.SwitchToTerminalTab("THYAO");
                            invView.UpdateLayout();
                            main.UpdateLayout();
                            if (captureRepoDocs)
                            {
                                Directory.CreateDirectory(docsDir);
                                SavePng(main, Path.Combine(docsDir, "market-terminal.png"));

                                var modalWs = new WorkspaceContext();
                                var firstWs = new WorkspaceStore(db).LoadCatalog().Workspaces.FirstOrDefault()
                                    ?? new WorkspaceRecord(1, "Kişisel", WorkspaceType.Personal, DateTime.UtcNow);
                                modalWs.Select(firstWs);
                                var modalServices = FinanceServiceContainer.CreateForDatabase(db, modalWs);
                                var entryModal = new InvestmentEntryWindow(services: modalServices)
                                {
                                    Owner = main,
                                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                                };
                                try
                                {
                                    entryModal.SelectCatalogSymbol(InvestmentAssetType.Stock, "THYAO");
                                    if (entryModal.FindName("QuantityBox") is TextBox qtyBox)
                                        qtyBox.Text = "100";
                                    if (entryModal.FindName("AverageCostBox") is TextBox costBox)
                                        costBox.Text = "285";
                                    entryModal.Show();
                                    entryModal.UpdateLayout();
                                    SavePng(entryModal, Path.Combine(docsDir, "investment-entry-modal.png"));
                                }
                                finally
                                {
                                    entryModal.Close();
                                }
                            }
                            invView.SwitchToPortfolioTab();
                            continue;
                        }

                        if (captureRepoDocs)
                        {
                            Directory.CreateDirectory(docsDir);
                            SavePng(main, Path.Combine(docsDir, fileName));
                        }
                    }

                    // Check LoansAndDebtsView virtualization and 1280x720 responsiveness
                    var loansBtn = Assert.IsType<Button>(main.FindName("LoansNavButton"));
                    loansBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, loansBtn));
                    main.UpdateLayout();
                    var loansView = Assert.IsType<LoansAndDebtsView>(Assert.IsType<ContentControl>(main.FindName("LoansPage")).Content);
                    Assert.True(VirtualizingPanel.GetIsVirtualizing(Assert.IsType<DataGrid>(loansView.FindName("LoansGrid"))));
                    Assert.True(VirtualizingPanel.GetIsVirtualizing(Assert.IsType<DataGrid>(loansView.FindName("AmortizationGrid"))));

                    main.Width = 1280;
                    main.Height = 720;
                    main.UpdateLayout();
                    loansView.UpdateLayout();
                    var simBtn = Assert.IsType<Button>(loansView.FindName("ApplyPayoffButton"));
                    var topLeft = simBtn.TransformToAncestor(main).Transform(new Point(0, 0));
                    Assert.True(topLeft.X + simBtn.ActualWidth <= 1282d, $"LoansAndDebtsView clipped at 1280px: right={topLeft.X + simBtn.ActualWidth}");
                }
                finally
                {
                    main.Close();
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
