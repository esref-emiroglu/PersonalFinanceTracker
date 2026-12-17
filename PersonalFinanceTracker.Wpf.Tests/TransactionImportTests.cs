using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class TransactionImportTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void CsvStatementParser_HandlesSemicolonCommaQuotesTurkishDatesAndSignedAmounts()
    {
        var csv = "\uFEFFİşlem Tarihi;Açıklama;Tutar\r\n"
            + "05.12.2026;\"MİGROS; TİCARET A.Ş.\";-1.250,75 TL\r\n"
            + "06.12.2026;\"\"\"ACME\"\" Maaş Ödemesi\";+45.000,00\r\n";

        var parsed = CsvStatementParser.Parse(csv);
        Assert.Equal(';', parsed.Delimiter);
        Assert.Equal(3, parsed.Headers.Count);
        Assert.Equal(2, parsed.Rows.Count);
        Assert.Equal("MİGROS; TİCARET A.Ş.", parsed.Rows[0][1]);
        Assert.Equal("\"ACME\" Maaş Ödemesi", parsed.Rows[1][1]);

        var mapping = CsvStatementParser.GuessMapping(parsed.Headers);
        Assert.Equal(0, mapping.DateColumn);
        Assert.Equal(1, mapping.DescriptionColumn);
        Assert.Equal(2, mapping.AmountColumn);

        Assert.True(CsvStatementParser.TryParseDate(parsed.Rows[0][0], out var date));
        Assert.Equal(new DateTime(2026, 12, 5), date);
        Assert.True(CsvStatementParser.TryParseSignedAmount(parsed.Rows[0][2], out var neg));
        Assert.Equal(-1250.75m, neg);
        Assert.True(CsvStatementParser.TryParseSignedAmount(parsed.Rows[1][2], out var pos));
        Assert.Equal(45000.00m, pos);
    }

    [Fact]
    public void CategoryRuleStore_OnSchemaFourDbWithoutTable_IsReadOnly_AndCustomRulesOverrideBuiltInRules()
    {
        var root = CreateTempRoot("CatRules");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var hashBefore = HashFile(path);

            var database = FinanceDatabase.ForTest(path, root);
            var ruleStore = new CategoryRuleStore(database, 1);
            Assert.Empty(ruleStore.LoadCustomRules());
            Assert.Equal(hashBefore, HashFile(path));

            // Built-in match
            var (builtInCat, builtInKw) = CategoryRuleStore.ResolveCategory("Migros Kadıköy", "Gider", []);
            Assert.Equal("Market", builtInCat);
            Assert.Equal("migros", builtInKw);

            // Custom rule overrides built-in priority
            var id = ruleStore.AddRule(new CategoryRuleInput("migros", "Ev Alışverişi", "Gider", 200));
            var custom = ruleStore.LoadCustomRules();
            var (overrideCat, overrideKw) = CategoryRuleStore.ResolveCategory("Migros Kadıköy", "Gider", custom);
            Assert.Equal("Ev Alışverişi", overrideCat);
            Assert.Equal("migros", overrideKw);

            ruleStore.DeleteRule(id);
            Assert.Empty(ruleStore.LoadCustomRules());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void TransactionImportService_DeduplicatesAgainstExistingDbAndInFile_AndCommitsAtomicallyWithAccountBalance()
    {
        var root = CreateTempRoot("ImportBatch");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var accountStore = new FinancialAccountStore(database, 1);
            var bankId = accountStore.Create(new FinancialAccountInput(
                "Ekstre Bankası", FinancialAccountType.Bank, "Test", "TRY", 10_000m, 0m, 0m));

            var existing = new ReadOnlyFinanceStore(database, 1).Load().Transactions;
            var firstExisting = existing[0];

            var csv = $"Tarih;Açıklama;Tutar\n"
                + $"{firstExisting.Date:dd.MM.yyyy};{firstExisting.Description};-{firstExisting.Amount:0.00}\n" // DB duplicate if Gider matches
                + "07.12.2026;Starbucks Kahve;-185,50\n"
                + "07.12.2026;Starbucks Kahve;-185,50\n" // In-file duplicate
                + "08.12.2026;Aylık Prim;+5.000,00\n"
                + "gecersiz-tarih;Hatalı Satır;-100\n";

            var table = CsvStatementParser.Parse(csv);
            var mapping = CsvStatementParser.GuessMapping(table.Headers);
            var service = new TransactionImportService();
            var preview = service.BuildPreview(table, mapping, existing, []);

            // Check statuses
            Assert.Equal(1, preview.InvalidCount);
            Assert.True(preview.DuplicateCount >= 1);
            Assert.Equal(2, preview.ReadyCount);

            var readyRows = preview.Rows.Where(r => r.Status == ImportRowStatus.Ready).ToList();
            Assert.Contains(readyRows, r => r.Category == "Yeme İçme" && r.Type == "Gider" && r.Amount == 185.50m);
            Assert.Contains(readyRows, r => r.Category == "Maaş" && r.Type == "Gelir" && r.Amount == 5000m);

            var inserted = service.CommitImport(database, 1, readyRows, bankId);
            Assert.Equal(2, inserted);

            // Bank balance: 10000 - 185.50 + 5000 = 14814.50
            var updatedBank = accountStore.Load().Single(a => a.Id == bankId);
            Assert.Equal(14_814.50m, updatedBank.Balance);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void TransactionImportWindow_LoadsPreview_AddsCustomRule_AndImportsSelectedRows()
    {
        var root = CreateTempRoot("ImportUi");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);

            var csv = "Tarih;Açıklama;Tutar\n"
                + "08.12.2026;Trendyol Sipariş;-740,00\n"
                + "08.12.2026;Netflix Üyelik;-229,99\n";

            wpf.Invoke(() =>
            {
                var window = new TransactionImportWindow(database, 1);
                try
                {
                    window.Show();
                    window.LoadCsvContent(csv, "ornek-ekstre.csv");
                    window.UpdateLayout();

                    var grid = Assert.IsType<DataGrid>(window.FindName("PreviewGrid"));
                    Assert.Equal(2, grid.Items.Count);
                    Assert.Contains("2 hazır", Assert.IsType<TextBlock>(window.FindName("SummaryText")).Text, StringComparison.Ordinal);

                    // Add custom rule for Trendyol -> Alışveriş
                    Assert.IsType<TextBox>(window.FindName("RuleKeywordBox")).Text = "Trendyol";
                    Assert.IsType<TextBox>(window.FindName("RuleCategoryBox")).Text = "Alışveriş";
                    var addBtn = Assert.IsType<Button>(window.FindName("AddRuleButton"));
                    addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, addBtn));
                    window.UpdateLayout();

                    var firstRow = Assert.IsType<TransactionImportWindow.ImportPreviewRowVm>(grid.Items[0]);
                    Assert.Equal("Alışveriş", firstRow.Category);

                    var imported = window.ExecuteImport();
                    Assert.Equal(2, imported);

                    var txList = new ReadOnlyFinanceStore(database, 1).Load().Transactions;
                    Assert.Contains(txList, t => t.Description == "Trendyol Sipariş" && t.Category == "Alışveriş");
                    Assert.Contains(txList, t => t.Description == "Netflix Üyelik" && t.Category == "Abonelik");
                }
                finally { window.Close(); }
            });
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

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
