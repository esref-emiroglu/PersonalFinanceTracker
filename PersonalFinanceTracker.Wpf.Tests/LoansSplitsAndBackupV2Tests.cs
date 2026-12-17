using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class LoansSplitsAndBackupV2Tests
{
    private const string BackupPassword = "V2ArşivParolası!2026";

    [Fact]
    public void LoanAmortization_AndEarlyPayoff_AndPersonalDebts_IntegrateIntoNetWorthCalendarAlertsAndViewModel()
    {
        var root = CreateTempRoot("LoansAndDebts");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(dbPath, root);
            var container = FinanceServiceContainer.CreateForDatabase(database);

            // 13th Core ViewModel resolves cleanly
            var loansVm = container.GetRequiredService<LoansAndDebtsViewModel>();
            var accounts = container.CreateAccountStore().Load(includeArchived: false);
            var bankAccount = Assert.Single(accounts, a => a.Type == FinancialAccountType.Bank && a.CurrencyCode == "TRY");

            // Pure amortization principal sum must equal exact original principal (monthly & annual)
            var monthlySched = container.LoanAmortizationService.BuildSchedule(120_000m, 3.25m, InterestRatePeriod.Monthly, 12, DateTime.Today.AddDays(2));
            Assert.Equal(12, monthlySched.Rows.Count);
            Assert.Equal(120_000.00m, monthlySched.Rows.Sum(r => r.PrincipalComponent));
            Assert.Equal(0m, monthlySched.Rows[^1].RemainingPrincipal);

            var annualSched = container.LoanAmortizationService.BuildSchedule(250_000m, 42m, InterestRatePeriod.Annual, 24, DateTime.Today.AddMonths(1));
            Assert.Equal(250_000.00m, annualSched.Rows.Sum(r => r.PrincipalComponent));

            // Create loan via ViewModel (due in 2 days so AlertCenter + PaymentCalendar see it)
            var loanId = loansVm.CreateLoan(new LoanInput(
                "Taşıt Kredisi",
                "Garanti BBVA",
                LoanTypes.Auto,
                "TRY",
                120_000m,
                3.25m,
                InterestRatePeriod.Monthly,
                12,
                DateTime.Today,
                DateTime.Today.AddDays(2),
                0,
                bankAccount.Id,
                "v1.6 Test Kredisi"));
            Assert.True(loanId > 0);
            Assert.Equal(120_000m, loansVm.TotalLoanRemainingBase);

            // Early payoff simulation (partial & full)
            var partialSim = loansVm.SimulateEarlyPayoff(loanId, 40_000m, EarlyPayoffStrategy.ShortenTerm);
            Assert.False(partialSim.IsFullPayoff);
            Assert.True(partialSim.InterestSaved > 0m);
            Assert.True(partialSim.MonthsSaved > 0);

            var fullSim = loansVm.SimulateEarlyPayoff(loanId, 120_000m);
            Assert.True(fullSim.IsFullPayoff);
            Assert.Equal(partialSim.RemainingOriginalInterest, fullSim.InterestSaved);

            // Create receivable & payable via ViewModel
            var receivableId = loansVm.CreateDebt(new PersonalDebtInput(
                PersonalDebtDirection.Receivable,
                "Ahmet Yılmaz",
                "Proje Avansı",
                "TRY",
                10_000m,
                DateTime.Today,
                DateTime.Today.AddDays(3),
                bankAccount.Id));

            var payableId = loansVm.CreateDebt(new PersonalDebtInput(
                PersonalDebtDirection.Payable,
                "Mehmet Demir",
                "Ofis Ekipman Borcu",
                "TRY",
                4_000m,
                DateTime.Today,
                DateTime.Today.AddDays(4),
                bankAccount.Id));

            Assert.Equal(10_000m, loansVm.TotalReceivablesBase);
            Assert.Equal(4_000m, loansVm.TotalPayablesBase);

            // Verify PaymentCalendar & AlertCenter & GlobalSearch include Loan & Debt
            var calendarVm = container.GetRequiredService<PaymentCalendarViewModel>();
            calendarVm.Refresh();
            Assert.Contains(calendarVm.UpcomingLoanPayments, p => p.LoanId == loanId);
            Assert.Contains(calendarVm.UpcomingDebts, d => d.Id == receivableId);
            Assert.Contains(calendarVm.VisibleOccurrences, o => o.PlanId == -(1_000_000 + loanId));

            var alerts = container.CreateAlertCenterService().EvaluateAlerts(DateTime.Now, includeSnoozed: true);
            Assert.Contains(alerts, a => a.Category == AlertCategory.LoanDue && a.TargetPage == "loans");
            Assert.Contains(alerts, a => a.Category == AlertCategory.DebtDue && a.TargetPage == "loans");

            var searchHits = container.GlobalSearchService.Search("Taşıt Kredisi");
            Assert.Contains(searchHits, x => x.Kind == CommandPaletteItemKind.Loan && x.TargetPage == "loans");
            Assert.Contains(container.GlobalSearchService.Search("Krediler"), x => x.Id == "nav:loans");

            // Pay next loan installment & partial early payoff -> verifies linked Gider transactions & remaining principal drop
            var afterInstallment = loansVm.PayNextInstallment(loanId, bankAccount.Id, DateTime.Today);
            Assert.Equal(1, afterInstallment.PaidInstallments);
            Assert.True(afterInstallment.RemainingPrincipal < 120_000m);

            var afterEarly = loansVm.ApplyEarlyPayoff(loanId, 30_000m, bankAccount.Id, DateTime.Today);
            Assert.True(afterEarly.RemainingPrincipal < afterInstallment.RemainingPrincipal);

            // Partial receivable settlement creates linked Gelir transaction
            var txCountBefore = container.CreateReadOnlyStore().Load().Transactions.Count;
            var settled = loansVm.SettleDebt(receivableId, 3_000m, DateTime.Today, bankAccount.Id, "İlk tahsilat");
            Assert.Equal(7_000m, settled.RemainingAmount);
            Assert.False(settled.IsSettled);

            var txsAfter = container.CreateReadOnlyStore().Load().Transactions;
            Assert.Equal(txCountBefore + 1, txsAfter.Count);
            Assert.Contains(txsAfter, t => t.Type == "Gelir" && t.Category == "Alacak Tahsilatı" && t.Amount == 3_000m);

            // Verify Net Worth reflection in FinancialInsightsService
            var rates = container.CreateExchangeRateStore().LoadAll();
            var loanDebtMap = container.CreateLoanAndDebtStore().LoadActiveLoanRemainingByCurrency();
            var recMap = container.CreateLoanAndDebtStore().LoadOpenReceivablesByCurrency();
            var payMap = container.CreateLoanAndDebtStore().LoadOpenPayablesByCurrency();
            var baseBreakdown = container.FinancialInsightsService.Evaluate(
                DateTime.Today, txsAfter, container.CreateAccountStore().Load(),
                container.CreateReadOnlyStore().LoadBudgets(DateTime.Today.Year, DateTime.Today.Month),
                container.CreateInvestmentStore().Load(), rates, []);
            var withLoansBreakdown = container.FinancialInsightsService.Evaluate(
                DateTime.Today, txsAfter, container.CreateAccountStore().Load(),
                container.CreateReadOnlyStore().LoadBudgets(DateTime.Today.Year, DateTime.Today.Month),
                container.CreateInvestmentStore().Load(), rates, [], "TRY",
                loanDebtMap, recMap, payMap);

            var expectedDelta = recMap.GetValueOrDefault("TRY") - loanDebtMap.GetValueOrDefault("TRY") - payMap.GetValueOrDefault("TRY");
            Assert.Equal(decimal.Round(baseBreakdown.NetWorth + expectedDelta, 2), withLoansBreakdown.NetWorth);
            Assert.True(payableId > 0);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void SplitTransactions_ValidateSum_AndDistributeAcrossBudgetsReportsDashboardAndExcel()
    {
        var root = CreateTempRoot("SplitTx");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var xlsxPath = Path.Combine(root, "split-report.xlsx");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(dbPath, root);
            var container = FinanceServiceContainer.CreateForDatabase(database);
            var txVm = container.GetRequiredService<TransactionsViewModel>();
            var budgetWrite = container.CreateBudgetWriteStore();
            var today = DateTime.Today;

            budgetWrite.Add(new BudgetWriteRecord(0, "SplitMarketTest", today.Year, today.Month, 5_000m));
            budgetWrite.Add(new BudgetWriteRecord(0, "SplitEvTest", today.Year, today.Month, 3_000m));

            var txId = txVm.AddTransaction(new FinanceTransaction(
                0, "Gider", "Büyük Alışveriş Fişi", 4_500m, "Genel", today));

            // Mismatched split sum must be rejected
            Assert.Throws<ArgumentException>(() => txVm.SetTransactionSplits(txId,
            [
                new TransactionSplitInput("SplitMarketTest", 3_000m),
                new TransactionSplitInput("SplitEvTest", 1_000m)
            ]));

            // Valid split matching exact 4,500.00 TL
            txVm.SetTransactionSplits(txId,
            [
                new TransactionSplitInput("SplitMarketTest", 3_000m),
                new TransactionSplitInput("SplitEvTest", 1_500m)
            ]);

            Assert.Equal(2, txVm.LoadTransactionSplits(txId).Count);

            // Budgets distribute split amounts to sub-categories
            var budgets = container.CreateReadOnlyStore().LoadBudgets(today.Year, today.Month);
            Assert.Equal(3_000m, Assert.Single(budgets, b => b.Category == "SplitMarketTest").SpentAmount);
            Assert.Equal(1_500m, Assert.Single(budgets, b => b.Category == "SplitEvTest").SpentAmount);

            // Reports & Dashboard & AdvancedAnalysis reflect split categories
            var dashboardVm = container.GetRequiredService<DashboardViewModel>();
            dashboardVm.Refresh();
            Assert.Contains(dashboardVm.CategoryExpenses, c => c.Category == "SplitMarketTest" && c.Amount == 3_000m);
            Assert.Contains(dashboardVm.CategoryExpenses, c => c.Category == "SplitEvTest" && c.Amount == 1_500m);

            var reportsVm = container.GetRequiredService<ReportsViewModel>();
            reportsVm.Refresh();
            Assert.Contains(reportsVm.CurrentReport!.Categories, c => c.Category == "SplitMarketTest" && c.Expense == 3_000m);
            Assert.Contains(reportsVm.CurrentReport.Categories, c => c.Category == "SplitEvTest" && c.Expense == 1_500m);
            Assert.Contains(reportsVm.LastAnalysis!.Categories, c => c.Category == "SplitMarketTest" && c.CurrentExpense == 3_000m);

            // Excel workbook includes split annotation in Transactions sheet
            var excelData = reportsVm.BuildExcelWorkbookData();
            ExcelWorkbookExporter.Export(xlsxPath, excelData);
            Assert.True(File.Exists(xlsxPath));
            using (var zip = ZipFile.OpenRead(xlsxPath))
            {
                var sheet2 = zip.GetEntry("xl/worksheets/sheet2.xml");
                Assert.NotNull(sheet2);
                using var reader = new StreamReader(sheet2!.Open());
                var xml = reader.ReadToEnd();
                Assert.Contains("Bölünmüş:", xml, StringComparison.Ordinal);
                Assert.Contains("SplitMarketTest", xml, StringComparison.Ordinal);
            }

            // Deleting parent transaction cleans up splits
            txVm.DeleteTransaction(txId);
            Assert.Empty(container.CreateTransactionSplitStore().LoadForTransaction(txId));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void FxAccountTransfer_UpdatesBothNativeCurrencyBalances_WithoutInflatingIncomeExpense_OrSchemaVersion()
    {
        var root = CreateTempRoot("FxTransfer");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(dbPath, root);
            var versionBefore = ReadUserVersion(dbPath);
            var container = FinanceServiceContainer.CreateForDatabase(database);
            var accountsVm = container.GetRequiredService<AccountsViewModel>();

            var tryAccountId = accountsVm.CreateAccount(new FinancialAccountInput(
                "TRY VadesizFX", FinancialAccountType.Bank, "Garanti", "TRY", 100_000m, 0m, 0m));
            var usdAccountId = accountsVm.CreateAccount(new FinancialAccountInput(
                "USD DövizFX", FinancialAccountType.Bank, "Garanti", "USD", 100m, 0m, 0m));

            var txsBefore = container.CreateReadOnlyStore().Load().Transactions;
            var incomeBefore = txsBefore.Where(t => t.Type == "Gelir").Sum(t => t.Amount);
            var expenseBefore = txsBefore.Where(t => t.Type == "Gider").Sum(t => t.Amount);

            // Same-currency transfer through FxAccountTransferStore must be rejected
            var trySecondId = accountsVm.CreateAccount(new FinancialAccountInput(
                "TRY İkinci", FinancialAccountType.Cash, null, "TRY", 1_000m, 0m, 0m));
            Assert.Throws<InvalidOperationException>(() => accountsVm.CreateFxTransfer(
                new FxAccountTransferInput(tryAccountId, trySecondId, 100m, 100m, 1m, DateTime.Today, "Invalid")));

            // Execute valid TRY -> USD transfer (35,000 TRY -> 1,000 USD)
            var transferId = accountsVm.CreateFxTransfer(new FxAccountTransferInput(
                tryAccountId,
                usdAccountId,
                35_000m,
                1_000m,
                0.028571m,
                DateTime.Today,
                "Döviz Hesabına Aktarım"));
            Assert.True(transferId > 0);

            var tryAccount = Assert.Single(accountsVm.AllAccounts, a => a.Id == tryAccountId);
            var usdAccount = Assert.Single(accountsVm.AllAccounts, a => a.Id == usdAccountId);
            Assert.Equal(65_000m, tryAccount.Balance);
            Assert.Equal(1_100m, usdAccount.Balance);

            // Verify Income/Expense transaction totals are completely untouched
            var txsAfter = container.CreateReadOnlyStore().Load().Transactions;
            Assert.Equal(incomeBefore, txsAfter.Where(t => t.Type == "Gelir").Sum(t => t.Amount));
            Assert.Equal(expenseBefore, txsAfter.Where(t => t.Type == "Gider").Sum(t => t.Amount));

            // Timeline includes the FX transfer
            accountsVm.SelectAccount(usdAccountId);
            Assert.Contains(accountsVm.SelectedAccountTimeline, x => x.Title == "Döviz transfer girişi" && x.CurrencyCode == "USD" && x.Amount == 1_000m);

            // Insufficient funds rejected
            Assert.Throws<InvalidOperationException>(() => accountsVm.CreateFxTransfer(
                new FxAccountTransferInput(tryAccountId, usdAccountId, 70_000m, 2_000m, 0.028571m, DateTime.Today, "Too large")));

            // Cancel restores both balances cleanly
            accountsVm.CancelFxTransfer(transferId);
            Assert.Equal(100_000m, Assert.Single(accountsVm.AllAccounts, a => a.Id == tryAccountId).Balance);
            Assert.Equal(100m, Assert.Single(accountsVm.AllAccounts, a => a.Id == usdAccountId).Balance);

            // PRAGMA user_version must stay intact
            Assert.Equal(versionBefore, ReadUserVersion(dbPath));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void EncryptedBackupV2_RoundTrip_RestoresDatabaseAndAttachmentsByteForByte_AndSupportsV1LegacyImport()
    {
        var root = CreateTempRoot("BackupV2");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var samplePdfPath = Path.Combine(root, "source-receipt.pdf");
        var v2PackagePath = Path.Combine(root, "portable", "full-v2.pftbak");
        var v1PackagePath = Path.Combine(root, "portable", "legacy-v1.pftbak");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var pdfBytes = "%PDF-1.4\n%Test Receipt Content Byte-For-Byte\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n"u8.ToArray();
            File.WriteAllBytes(samplePdfPath, pdfBytes);

            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(dbPath, root));
            var firstTx = container.CreateReadOnlyStore().Load().Transactions[0];
            var attachment = container.CreateAttachmentService().AttachFile(firstTx.Id, samplePdfPath);
            var storedPath = container.CreateAttachmentService().ResolveAttachmentPath(attachment.StoredFileName);
            Assert.True(File.Exists(storedPath));
            var originalSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(storedPath)));

            // Capture raw SQLite snapshot before adding v1 test
            var snapshotPath = Path.Combine(root, "v1-raw-snapshot.db");
            container.BackupRestoreService.CreateManualBackup();
            File.Copy(dbPath, snapshotPath, overwrite: true);

            // Export .pftbak v2 (DB + Attachments/)
            var exportV2 = container.EncryptedBackupService.ExportEncryptedBackup(v2PackagePath, BackupPassword);
            Assert.Equal(1, exportV2.AttachmentMetadataCount);
            var header = File.ReadAllBytes(v2PackagePath);
            Assert.Equal("PFTB"u8.ToArray(), header[..4]);
            Assert.Equal(EncryptedBackupService.FormatVersion, header[4]);
            Assert.Equal(2, header[4]);

            // Mutate live DB AND delete physical attachment file
            container.CreateTransactionWriteStore().Add(new FinanceTransaction(0, "Gider", "Silinecek V2 Kayıt", 999m, "Market", DateTime.Today));
            File.Delete(storedPath);
            Assert.False(File.Exists(storedPath));

            // Import .pftbak v2 -> restores DB and attachment byte-for-byte
            var importV2 = container.EncryptedBackupService.ImportEncryptedBackup(v2PackagePath, BackupPassword);
            Assert.Equal(1, importV2.RestoredAttachmentCount);
            Assert.DoesNotContain(container.CreateReadOnlyStore().Load().Transactions, t => t.Description == "Silinecek V2 Kayıt");
            Assert.True(File.Exists(storedPath));
            Assert.Equal(pdfBytes, File.ReadAllBytes(storedPath));
            Assert.Equal(originalSha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(storedPath))));

            // Construct legacy v1 .pftbak package (raw SQLite encrypted with formatVersion = 1)
            var v1Payload = EncryptedBackupService.EncryptPayload(
                File.ReadAllBytes(snapshotPath),
                BackupPassword,
                EncryptedBackupService.DefaultIterations,
                EncryptedBackupService.LegacyFormatVersionV1);
            File.WriteAllBytes(v1PackagePath, v1Payload);
            Assert.Equal(1, v1Payload[4]);

            // Mutate DB again and restore from legacy v1 archive cleanly
            container.CreateTransactionWriteStore().Add(new FinanceTransaction(0, "Gelir", "V1 Ile Geri Alınacak", 5_555m, "Maaş", DateTime.Today));
            var importV1 = container.EncryptedBackupService.ImportEncryptedBackup(v1PackagePath, BackupPassword);
            Assert.Equal(0, importV1.RestoredAttachmentCount);
            Assert.DoesNotContain(container.CreateReadOnlyStore().Load().Transactions, t => t.Description == "V1 Ile Geri Alınacak");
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
        return Convert.ToInt32(cmd.ExecuteScalar());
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
