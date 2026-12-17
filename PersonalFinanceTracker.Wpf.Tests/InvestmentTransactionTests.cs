using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class InvestmentTransactionTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void Load_OnSchemaFourDatabaseWithoutInvestmentTransactionsTable_ReturnsEmptyWithoutModifyingFile()
    {
        var root = CreateTempRoot("InvTxReadOnly");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var hashBefore = HashFile(path);

            var database = FinanceDatabase.ForTest(path, root);
            var rows = new InvestmentTransactionStore(database, 1).Load();

            Assert.Empty(rows);
            Assert.Equal(hashBefore, HashFile(path));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Buy_RecalculatesWeightedAverageCost_DebitsAccount_PreservesNetWorth_AndCancelRestoresBoth()
    {
        var root = CreateTempRoot("InvTxBuy");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var accountStore = new FinancialAccountStore(database, 1);
            var investmentStore = new InvestmentStore(database, 1);
            var txStore = new InvestmentTransactionStore(database, 1);

            var bankId = accountStore.Create(new FinancialAccountInput(
                "Yatırım Bankası", FinancialAccountType.Bank, "Test Bank", "TRY", 100_000m, 0m, 0m));
            var holdingId = investmentStore.Create(new InvestmentHoldingInput(
                "THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, 100m, 200m, 260m, "TRY",
                new DateTime(2026, 6, 1), ""));

            var baselineAnalysis = new AdvancedFinancialAnalysisService().Create(
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 31),
                [], accountStore.Load(), [], [], investmentStore.Load());
            var baselineCash = baselineAnalysis.CashAndBankAssets["TRY"];
            var baselineNetWorth = baselineAnalysis.TotalNetWorth["TRY"];

            var txId = txStore.Record(new InvestmentTransactionInput(
                holdingId, InvestmentTransactionType.Buy, 50m, 260m, 50m, bankId,
                new DateTime(2026, 12, 1), "Ek alım"));

            var updatedHolding = Assert.Single(investmentStore.Load());
            Assert.Equal(150m, updatedHolding.Quantity);
            var expectedAvg = (20_000m + 13_050m) / 150m;
            Assert.Equal(expectedAvg, updatedHolding.AverageCost);

            var updatedBank = accountStore.Load().Single(a => a.Id == bankId);
            Assert.Equal(13_050m, updatedBank.InvestmentOut);
            Assert.Equal(86_950m, updatedBank.Balance);

            // Net worth check: cash drops by 13050, investment market value increases by 13000 -> total net worth changes only by the 50 TRY commission fee
            var analysis = new AdvancedFinancialAnalysisService().Create(
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 31),
                [], accountStore.Load(), [], [], investmentStore.Load());
            Assert.Equal(baselineCash - 13_050m, analysis.CashAndBankAssets["TRY"]);
            Assert.Equal(39_000m, analysis.InvestmentAssets["TRY"]);
            Assert.Equal(baselineNetWorth - 50m, analysis.TotalNetWorth["TRY"]);

            txStore.Cancel(txId);

            var restoredHolding = Assert.Single(investmentStore.Load());
            Assert.Equal(100m, restoredHolding.Quantity);
            Assert.Equal(200m, restoredHolding.AverageCost);

            var restoredBank = accountStore.Load().Single(a => a.Id == bankId);
            Assert.Equal(0m, restoredBank.InvestmentOut);
            Assert.Equal(100_000m, restoredBank.Balance);

            var cancelledRow = Assert.Single(txStore.Load(holdingId));
            Assert.True(cancelledRow.IsCancelled);
            Assert.Empty(txStore.Load(holdingId, includeCancelled: false));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Sell_CalculatesRealizedProfitLoss_CreditsAccount_ClosesPositionAtZero_AndCancelReopens()
    {
        var root = CreateTempRoot("InvTxSell");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var accountStore = new FinancialAccountStore(database, 1);
            var investmentStore = new InvestmentStore(database, 1);
            var txStore = new InvestmentTransactionStore(database, 1);

            var usdBankId = accountStore.Create(new FinancialAccountInput(
                "USD Hesap", FinancialAccountType.Bank, "Test Bank", "USD", 500m, 0m, 0m));
            var holdingId = investmentStore.Create(new InvestmentHoldingInput(
                "AAPL", "Apple Inc.", InvestmentAssetType.Stock, 10m, 100m, 150m, "USD",
                new DateTime(2026, 5, 1), ""));

            var partialSellId = txStore.Record(new InvestmentTransactionInput(
                holdingId, InvestmentTransactionType.Sell, 4m, 150m, 10m, usdBankId,
                new DateTime(2026, 12, 2), "Kısmi kâr al"));

            var afterPartial = Assert.Single(investmentStore.Load());
            Assert.Equal(6m, afterPartial.Quantity);
            Assert.Equal(100m, afterPartial.AverageCost);
            Assert.Equal(1090m, accountStore.Load().Single(a => a.Id == usdBankId).Balance);

            var partialTx = Assert.Single(txStore.Load(holdingId));
            Assert.Equal(590m, partialTx.TotalAmount);
            Assert.Equal(190m, partialTx.RealizedProfitLoss);

            var fullSellId = txStore.Record(new InvestmentTransactionInput(
                holdingId, InvestmentTransactionType.Sell, 6m, 120m, 0m, usdBankId,
                new DateTime(2026, 12, 5), "Pozisyon kapat"));

            Assert.Empty(investmentStore.Load());
            var closed = Assert.Single(investmentStore.Load(includeClosed: true));
            Assert.Equal(0m, closed.Quantity);
            Assert.Equal(1810m, accountStore.Load().Single(a => a.Id == usdBankId).Balance);

            var realized = Assert.Single(InvestmentTransactionAnalytics.SummarizeByCurrency(txStore.Load()));
            Assert.Equal("USD", realized.CurrencyCode);
            Assert.Equal(310m, realized.RealizedTradeProfitLoss); // 190 + 120

            txStore.Cancel(fullSellId);

            var reopened = Assert.Single(investmentStore.Load());
            Assert.Equal(6m, reopened.Quantity);
            Assert.Equal(100m, reopened.AverageCost);
            Assert.Equal(1090m, accountStore.Load().Single(a => a.Id == usdBankId).Balance);
            Assert.NotEqual(0, partialSellId);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Dividend_CreditsAccountWithoutMutatingHolding_AndCancelReverses()
    {
        var root = CreateTempRoot("InvTxDiv");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var accountStore = new FinancialAccountStore(database, 1);
            var investmentStore = new InvestmentStore(database, 1);
            var txStore = new InvestmentTransactionStore(database, 1);

            var bankId = accountStore.Create(new FinancialAccountInput(
                "Temettü Bankası", FinancialAccountType.Bank, "Test", "TRY", 1_000m, 0m, 0m));
            var holdingId = investmentStore.Create(new InvestmentHoldingInput(
                "TUPRS", "Tüpraş", InvestmentAssetType.Stock, 100m, 150m, 175m, "TRY",
                new DateTime(2026, 3, 1), ""));

            var divId = txStore.Record(new InvestmentTransactionInput(
                holdingId, InvestmentTransactionType.Dividend, 0m, 0m, 150m, bankId,
                new DateTime(2026, 12, 3), "2026 temettü", GrossDividendAmount: 1_500m));

            var holding = Assert.Single(investmentStore.Load());
            Assert.Equal(100m, holding.Quantity);
            Assert.Equal(150m, holding.AverageCost);
            Assert.Equal(2_350m, accountStore.Load().Single(a => a.Id == bankId).Balance);

            var summary = Assert.Single(InvestmentTransactionAnalytics.SummarizeByCurrency(txStore.Load()));
            Assert.Equal(1_350m, summary.TotalDividends);
            Assert.Equal(1_350m, summary.TotalRealizedGain);

            txStore.Cancel(divId);

            Assert.Equal(1_000m, accountStore.Load().Single(a => a.Id == bankId).Balance);
            Assert.Empty(InvestmentTransactionAnalytics.SummarizeByCurrency(txStore.Load()));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Validation_RejectsOversell_CurrencyMismatch_CreditCard_ArchivedAccount_AndOutOfOrderCancel()
    {
        var root = CreateTempRoot("InvTxVal");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var accountStore = new FinancialAccountStore(database, 1);
            var investmentStore = new InvestmentStore(database, 1);
            var txStore = new InvestmentTransactionStore(database, 1);

            var usdBankId = accountStore.Create(new FinancialAccountInput(
                "USD Hesap", FinancialAccountType.Bank, "Test", "USD", 500m, 0m, 0m));
            var archivedTryId = accountStore.Create(new FinancialAccountInput(
                "Arşiv TRY", FinancialAccountType.Cash, null, "TRY", 500m, 0m, 0m));
            accountStore.SetArchived(archivedTryId, true);
            var creditCardId = accountStore.Load().Single(a => a.Type == FinancialAccountType.CreditCard).Id;

            var tryHoldingId = investmentStore.Create(new InvestmentHoldingInput(
                "ASELS", "Aselsan", InvestmentAssetType.Stock, 10m, 60m, 75m, "TRY",
                DateTime.Today, ""));

            Assert.Throws<InvalidOperationException>(() => txStore.Record(new InvestmentTransactionInput(
                tryHoldingId, InvestmentTransactionType.Sell, 11m, 75m, 0m, null, DateTime.Today, "")));
            Assert.Throws<InvalidOperationException>(() => txStore.Record(new InvestmentTransactionInput(
                tryHoldingId, InvestmentTransactionType.Buy, 2m, 75m, 0m, usdBankId, DateTime.Today, "")));
            Assert.Throws<InvalidOperationException>(() => txStore.Record(new InvestmentTransactionInput(
                tryHoldingId, InvestmentTransactionType.Buy, 2m, 75m, 0m, creditCardId, DateTime.Today, "")));
            Assert.Throws<InvalidOperationException>(() => txStore.Record(new InvestmentTransactionInput(
                tryHoldingId, InvestmentTransactionType.Buy, 2m, 75m, 0m, archivedTryId, DateTime.Today, "")));

            var firstBuyId = txStore.Record(new InvestmentTransactionInput(
                tryHoldingId, InvestmentTransactionType.Buy, 5m, 70m, 0m, null, DateTime.Today, ""));
            var secondBuyId = txStore.Record(new InvestmentTransactionInput(
                tryHoldingId, InvestmentTransactionType.Buy, 5m, 80m, 0m, null, DateTime.Today, ""));

            // Older Buy cannot be cancelled while a newer active Buy exists
            Assert.Throws<InvalidOperationException>(() => txStore.Cancel(firstBuyId));
            // Latest Buy cancels cleanly, then the first Buy becomes cancellable
            txStore.Cancel(secondBuyId);
            txStore.Cancel(firstBuyId);

            var restored = Assert.Single(investmentStore.Load());
            Assert.Equal(10m, restored.Quantity);
            Assert.Equal(60m, restored.AverageCost);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void AccountAndHoldingProtection_BlocksDeletingOrMutatingLinkedAccount_AndDeletingHoldingWithActiveTrades()
    {
        var root = CreateTempRoot("InvTxProtect");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var accountStore = new FinancialAccountStore(database, 1);
            var investmentStore = new InvestmentStore(database, 1);
            var txStore = new InvestmentTransactionStore(database, 1);

            var bankId = accountStore.Create(new FinancialAccountInput(
                "Bağlı Yatırım Hesabı", FinancialAccountType.Bank, "Test", "TRY", 25_000m, 0m, 0m));
            var holdingId = investmentStore.Create(new InvestmentHoldingInput(
                "KCHOL", "Koç Holding", InvestmentAssetType.Stock, 20m, 180m, 200m, "TRY",
                DateTime.Today, ""));

            var txId = txStore.Record(new InvestmentTransactionInput(
                holdingId, InvestmentTransactionType.Buy, 10m, 200m, 0m, bankId, DateTime.Today, ""));

            Assert.Throws<InvalidOperationException>(() => accountStore.Delete(bankId));
            Assert.Throws<InvalidOperationException>(() => accountStore.Update(bankId, new FinancialAccountInput(
                "Bağlı Yatırım Hesabı", FinancialAccountType.Bank, "Test", "USD", 25_000m, 0m, 0m)));
            Assert.Throws<InvalidOperationException>(() => investmentStore.Delete(holdingId));

            txStore.Cancel(txId);
            investmentStore.Delete(holdingId);
            Assert.Empty(investmentStore.Load(includeClosed: true));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void TradeEntryAndHistoryWindows_RenderLivePreview_RecordAndDisplayTransactions()
    {
        var root = CreateTempRoot("InvTxUi");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);
            var holding = new InvestmentStore(database, 1).Load().First(h => h.Symbol == "THYAO");
            var accounts = new FinancialAccountStore(database, 1).Load()
                .Where(a => a.Type != FinancialAccountType.CreditCard && a.CurrencyCode == "TRY")
                .ToList();
            var txStore = new InvestmentTransactionStore(database, 1);
            txStore.Record(new InvestmentTransactionInput(
                holding.Id, InvestmentTransactionType.Buy, 10m, 300m, 15m, accounts[0].Id, DateTime.Today, "Test alım"));
            txStore.Record(new InvestmentTransactionInput(
                holding.Id, InvestmentTransactionType.Sell, 5m, 340m, 10m, accounts[0].Id, DateTime.Today, "Test satış"));

            wpf.Invoke(() =>
            {
                var entry = new InvestmentTransactionEntryWindow(holding, accounts);
                try
                {
                    entry.Show();
                    entry.UpdateLayout();

                    Assert.IsType<TextBox>(entry.FindName("QuantityBox")).Text = "10";
                    Assert.IsType<TextBox>(entry.FindName("UnitPriceBox")).Text = "320";
                    Assert.IsType<TextBox>(entry.FindName("FeeBox")).Text = "20";
                    entry.UpdateLayout();

                    Assert.Contains("3.220,00", Assert.IsType<TextBlock>(entry.FindName("PreviewCashFlowText")).Text, StringComparison.Ordinal);
                    Assert.Contains("110", Assert.IsType<TextBlock>(entry.FindName("PreviewPositionText")).Text, StringComparison.Ordinal);

                    var typeBox = Assert.IsType<ComboBox>(entry.FindName("TransactionTypeBox"));
                    typeBox.SelectedIndex = 2; // Dividend
                    entry.UpdateLayout();
                    Assert.IsType<TextBox>(entry.FindName("GrossDividendBox")).Text = "1000";
                    Assert.IsType<TextBox>(entry.FindName("FeeBox")).Text = "100";
                    entry.UpdateLayout();
                    Assert.Contains("900,00", Assert.IsType<TextBlock>(entry.FindName("PreviewRealizedText")).Text, StringComparison.Ordinal);
                }
                finally { entry.Close(); }

                var history = new InvestmentHistoryWindow(database, 1);
                try
                {
                    history.Show();
                    history.UpdateLayout();

                    Assert.Equal(2, Assert.IsType<DataGrid>(history.FindName("HistoryGrid")).Items.Count);
                    Assert.Equal("2 işlem", Assert.IsType<TextBlock>(history.FindName("CountText")).Text);
                    Assert.Contains("Gerçekleşen K/Z", Assert.IsType<TextBlock>(history.FindName("RealizedSummaryText")).Text, StringComparison.Ordinal);
                }
                finally { history.Close(); }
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
