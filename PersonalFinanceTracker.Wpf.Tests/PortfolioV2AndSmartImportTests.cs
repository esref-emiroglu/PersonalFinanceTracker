using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class PortfolioV2AndSmartImportTests
{
    [Fact]
    public async Task MarketDataService_LiveFxConversion_ConsolidatesMultiCurrencyPortfolioIntoConfiguredBaseCurrency()
    {
        var root = CreateTempRoot("PortfolioBaseFx");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var database = FinanceDatabase.ForTest(path, root);
            var investmentStore = new InvestmentStore(database, 1);

            investmentStore.Create(new InvestmentHoldingInput("THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, 100m, 250m, 300m, "TRY", DateTime.Today.AddMonths(-2), ""));
            investmentStore.Create(new InvestmentHoldingInput("AAPL", "Apple", InvestmentAssetType.Stock, 10m, 180m, 200m, "USD", DateTime.Today.AddMonths(-1), ""));
            investmentStore.Create(new InvestmentHoldingInput("GAU", "Gram Altın", InvestmentAssetType.GoldCommodity, 10m, 2_800m, 3_000m, "TRY", DateTime.Today.AddDays(-20), ""));
            investmentStore.Create(new InvestmentHoldingInput("BTC", "Bitcoin", InvestmentAssetType.Crypto, 0.05m, 80_000m, 90_000m, "USD", DateTime.Today.AddDays(-10), ""));

            var now = DateTime.UtcNow;
            var provider = new FakeProvider(
                ratesHandler: (_, _) => Task.FromResult<IReadOnlyList<ExchangeRateQuote>>(
                [
                    new ExchangeRateQuote("USD", "TRY", 35.00m, "TCMB", now),
                    new ExchangeRateQuote("EUR", "TRY", 38.00m, "TCMB", now),
                    new ExchangeRateQuote("GBP", "TRY", 44.00m, "TCMB", now)
                ]),
                priceHandler: (holding, _, _) => Task.FromResult<MarketPriceQuote?>(holding.Symbol switch
                {
                    "THYAO" => new MarketPriceQuote("THYAO", "TRY", 320m, "Yahoo", now),
                    "AAPL" => new MarketPriceQuote("AAPL", "USD", 210m, "Yahoo", now),
                    "GAU" => new MarketPriceQuote("GAU", "TRY", 3_100m, "Yahoo+FX", now),
                    "BTC" => new MarketPriceQuote("BTC", "USD", 100_000m, "CoinGecko", now),
                    _ => null
                }));

            var prefStore = new AppPreferenceStore(database);
            prefStore.Save(new AppSettings("USD", true, 6, "dd.MM.yyyy"));

            var service = new MarketDataService(database, 1, provider);
            var result = await service.RefreshPortfolioAndRatesAsync();
            Assert.Equal(4, result.UpdatedHoldingsCount);
            Assert.Equal(3, result.UpdatedRatesCount);
            Assert.False(result.UsedOfflineFallback);

            var holdings = investmentStore.Load();
            var txs = new InvestmentTransactionStore(database, 1).Load();
            var rates = new ExchangeRateStore(database).LoadAll();

            // Configured BaseCurrency = USD:
            // THYAO: 100*320=32000 TRY / 35 = 914.2857 USD (cost: 25000/35 = 714.2857 USD)
            // GAU:   10*3100=31000 TRY / 35 = 885.7143 USD (cost: 28000/35 = 800.0000 USD)
            // AAPL:  10*210=2100 USD (cost: 1800 USD)
            // BTC:   0.05*100000=5000 USD (cost: 4000 USD)
            // Total USD = 8900.00 USD; Total Cost USD = 7314.29 USD
            var usdValuation = service.EvaluatePortfolioInBaseCurrency(holdings, txs, rates);
            Assert.Equal("USD", usdValuation.BaseCurrency);
            Assert.Equal(8_900.00m, usdValuation.TotalMarketValue);
            Assert.Equal(7_314.29m, usdValuation.TotalCost);
            Assert.Empty(usdValuation.MissingRateCurrencies);

            // Switch base preference to EUR and evaluate via pivot rate TRY
            prefStore.Save(new AppSettings("EUR", true, 6, "dd.MM.yyyy"));
            var eurValuation = service.EvaluatePortfolioInBaseCurrency(holdings, txs, rates);
            Assert.Equal("EUR", eurValuation.BaseCurrency);
            Assert.Equal(decimal.Round((8_900m * 35m) / 38m, 2), eurValuation.TotalMarketValue);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MarketDataService_RetriesTransientHttpErrors_AndFallsBackToCachedDbRatesWhenOffline()
    {
        var root = CreateTempRoot("RetryOffline");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var database = FinanceDatabase.ForTest(path, root);
            var investmentStore = new InvestmentStore(database, 1);
            investmentStore.Create(new InvestmentHoldingInput("BTC", "Bitcoin", InvestmentAssetType.Crypto, 0.2m, 2_500_000m, 2_600_000m, "TRY", DateTime.Today, ""));

            var tcmbXml = """
                <Tarih_Date>
                  <Currency CurrencyCode="USD"><Unit>1</Unit><ForexSelling>35.5000</ForexSelling></Currency>
                  <Currency CurrencyCode="EUR"><Unit>1</Unit><ForexSelling>38.5000</ForexSelling></Currency>
                  <Currency CurrencyCode="GBP"><Unit>1</Unit><ForexSelling>45.0000</ForexSelling></Currency>
                </Tarih_Date>
                """;
            var coinGeckoJson = """{"bitcoin":{"try":3400000}}""";

            var fxAttempts = 0;
            var cryptoAttempts = 0;
            var handler = new SequenceHttpHandler(uri =>
            {
                if (uri.Host.Contains("tcmb.gov.tr", StringComparison.OrdinalIgnoreCase))
                {
                    fxAttempts++;
                    return fxAttempts == 1
                        ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(tcmbXml, Encoding.UTF8, "application/xml") };
                }
                if (uri.Host.Contains("coingecko.com", StringComparison.OrdinalIgnoreCase))
                {
                    cryptoAttempts++;
                    return cryptoAttempts == 1
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(coinGeckoJson, Encoding.UTF8, "application/json") };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var httpClient = new HttpClient(handler);
            var resilientProvider = new LiveMarketDataProvider(httpClient, maxRetries: 2, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(1));
            var service = new MarketDataService(database, 1, resilientProvider);

            var retryResult = await service.RefreshPortfolioAndRatesAsync();
            Assert.Equal(2, fxAttempts);
            Assert.Equal(2, cryptoAttempts);
            Assert.Equal(1, retryResult.UpdatedHoldingsCount);
            Assert.Equal(3, retryResult.UpdatedRatesCount);
            Assert.Equal(3_400_000m, investmentStore.Load().Single().CurrentPrice);

            // Offline outage: throws HttpRequestException, cached prices & rates remain intact
            var offlineProvider = new FakeProvider(
                ratesHandler: (_, _) => throw new HttpRequestException("Çevrimdışı"),
                priceHandler: (_, _, _) => throw new HttpRequestException("Zaman aşımı"));

            var offlineResult = await new MarketDataService(database, 1, offlineProvider).RefreshPortfolioAndRatesAsync();
            Assert.True(offlineResult.UsedOfflineFallback);
            Assert.NotEmpty(offlineResult.Warnings);
            Assert.Equal(0, offlineResult.UpdatedHoldingsCount);
            Assert.Equal(3_400_000m, investmentStore.Load().Single().CurrentPrice);
            Assert.Equal(35.50m, new ExchangeRateStore(database).LoadAll().Single(r => r.BaseCurrency == "USD").Rate);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void PortfolioV2_PartialSell_WeightedAverageCost_RealizedUnrealizedPnl_Dividends_AndPortfolioSnapshots()
    {
        var root = CreateTempRoot("PortfolioLifecycle");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var database = FinanceDatabase.ForTest(path, root);
            var investmentStore = new InvestmentStore(database, 1);
            var txStore = new InvestmentTransactionStore(database, 1);
            var snapshotStore = new PortfolioSnapshotStore(database, 1);

            // Initially buy 10 shares @ 100 TL; current price = 140 TL
            var holdingId = investmentStore.Create(new InvestmentHoldingInput(
                "ASELS", "Aselsan", InvestmentAssetType.Stock, 10m, 100m, 140m, "TRY", DateTime.Today.AddDays(-30), ""));

            // Second Buy: 10 shares @ 150 TL -> Weighted avg cost = (1000 + 1500) / 20 = 125 TL
            txStore.Record(new InvestmentTransactionInput(holdingId, InvestmentTransactionType.Buy, 10m, 150m, 0m, null, DateTime.Today.AddDays(-10), "Ek alım"));
            var afterBuy = investmentStore.Load().Single(h => h.Id == holdingId);
            Assert.Equal(20m, afterBuy.Quantity);
            Assert.Equal(125m, afterBuy.AverageCost);

            // Partial Sell: 8 shares @ 160 TL - 20 TL fee = 1260 TL proceeds; Cost basis = 8*125 = 1000 -> Realized P&L = +260 TL
            txStore.Record(new InvestmentTransactionInput(holdingId, InvestmentTransactionType.Sell, 8m, 160m, 20m, null, DateTime.Today.AddDays(-5), "Kısmi kâr realizasyonu"));
            var afterSell = investmentStore.Load().Single(h => h.Id == holdingId);
            Assert.Equal(12m, afterSell.Quantity);
            Assert.Equal(125m, afterSell.AverageCost); // Avg cost unchanged on partial sell
            // Unrealized P&L on open 12 shares @ 140 vs 125 avg cost = 1680 - 1500 = +180 TL
            Assert.Equal(1_680m, afterSell.MarketValue);
            Assert.Equal(180m, afterSell.ProfitLoss);

            // Dividend: 120 TL gross - 12 TL withholding tax = +108 TL net dividend
            txStore.Record(new InvestmentTransactionInput(holdingId, InvestmentTransactionType.Dividend, 0m, 0m, 12m, null, DateTime.Today.AddDays(-2), "Yıllık temettü", GrossDividendAmount: 120m));

            var service = new MarketDataService(database, 1);
            var valuation = service.EvaluatePortfolioInBaseCurrency(
                investmentStore.Load(),
                txStore.Load(),
                new ExchangeRateStore(database).LoadAll(),
                "TRY");

            Assert.Equal(1_680m, valuation.TotalMarketValue);
            Assert.Equal(1_500m, valuation.TotalCost);
            Assert.Equal(180m, valuation.UnrealizedProfitLoss);
            Assert.Equal(260m, valuation.RealizedProfitLoss);
            Assert.Equal(108m, valuation.TotalDividends);
            // Total Net Return = 180 + 260 + 108 = 548 TL
            Assert.Equal(548m, valuation.TotalNetReturn);

            // Persist two daily snapshots and verify ascending history
            service.RecordDailyPortfolioSnapshot(DateTime.Today.AddDays(-1), "TRY");
            investmentStore.UpdateCurrentPrice(holdingId, 155m);
            service.RecordDailyPortfolioSnapshot(DateTime.Today, "TRY");

            var history = snapshotStore.LoadHistory(10);
            Assert.Equal(2, history.Count);
            Assert.Equal(DateTime.Today.AddDays(-1), history[0].SnapshotDate);
            Assert.Equal(1_680m, history[0].TotalMarketValue);
            Assert.Equal(DateTime.Today, history[1].SnapshotDate);
            Assert.Equal(12m * 155m, history[1].TotalMarketValue);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void SmartCsvImportService_ParsesTurkishAndInternationalFormats_SeparateDebitCredit_AutoCategorizes_AndFlagsDuplicates()
    {
        var root = CreateTempRoot("SmartCsv");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: false);
            var database = FinanceDatabase.ForTest(path, root);
            var existing = new ReadOnlyFinanceStore(database, 1).Load().Transactions;
            var seedExisting = existing[0];

            var ruleStore = new CategoryRuleStore(database, 1);
            ruleStore.AddRule(new CategoryRuleInput("getir", "Hızlı Market", "Gider", 250));
            var rules = ruleStore.LoadCustomRules();

            var csvFilePath = Path.Combine(root, "turkish-bank-win1254.csv");
            var csv =
                "Tarih;Açıklama;Borç;Alacak;Para Birimi\r\n" +
                $"{seedExisting.Date:dd.MM.yyyy};{seedExisting.Description};{(seedExisting.Type == "Gider" ? seedExisting.Amount.ToString("0.00") : "")};{(seedExisting.Type == "Gelir" ? seedExisting.Amount.ToString("0.00") : "")};TRY\r\n" +
                "07.12.2026;Getir Büyük Market Siparişi;1.250,50;;TRY\r\n" +
                "08.12.2026;Danışmanlık Freelance Ödemesi;;2500.75;USD\r\n" +
                "07.12.2026;Getir Büyük Market Siparişi;1.250,50;;TRY\r\n" + // Exact duplicate of row above
                "09.12.2026;Parantezli Kesinti;(450.25);;TRY\r\n";

            // Test Windows-1254 encoding detection with Turkish characters (Ş/ş/Ğ/ğ/İ/ı)
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var win1254 = Encoding.GetEncoding(1254);
            File.WriteAllBytes(csvFilePath, win1254.GetBytes(csv));

            var decoded = SmartCsvImportService.ReadFileSmartEncoding(csvFilePath);
            Assert.Contains("Açıklama", decoded, StringComparison.Ordinal);
            Assert.Contains("Danışmanlık", decoded, StringComparison.Ordinal);

            var smartService = new SmartCsvImportService();
            var analysis = smartService.AnalyzeCsv(decoded, customMapping: null, existing, rules);

            Assert.NotNull(analysis.AppliedMapping.DebitColumn);
            Assert.NotNull(analysis.AppliedMapping.CreditColumn);
            Assert.NotNull(analysis.AppliedMapping.CurrencyColumn);
            Assert.Equal(5, analysis.Preview.Rows.Count);
            Assert.Equal(3, analysis.Preview.ReadyCount);
            Assert.Equal(2, analysis.Preview.DuplicateCount);

            var duplicateRows = analysis.Preview.Rows.Where(r => r.Status == ImportRowStatus.Duplicate).ToList();
            Assert.All(duplicateRows, r =>
            {
                Assert.False(r.SelectedByDefault);
                Assert.False(string.IsNullOrWhiteSpace(r.DuplicateHash));
                Assert.Contains("Olası mükerrer", r.Reason!, StringComparison.Ordinal);
            });

            var readyRows = analysis.Preview.Rows.Where(r => r.Status == ImportRowStatus.Ready).ToList();
            Assert.Contains(readyRows, r => r.Description.Contains("Getir", StringComparison.Ordinal) && r.Category == "Hızlı Market" && r.Type == "Gider" && r.Amount == 1_250.50m && r.CurrencyCode == "TRY");
            Assert.Contains(readyRows, r => r.Description.Contains("Freelance", StringComparison.Ordinal) && r.Type == "Gelir" && r.Amount == 2_500.75m && r.CurrencyCode == "USD");
            Assert.Contains(readyRows, r => r.Description.Contains("Parantezli", StringComparison.Ordinal) && r.Amount == 450.25m);

            var committed = smartService.CommitSelectedRows(database, 1, readyRows, accountId: null);
            Assert.Equal(3, committed);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task InvestmentsAndDashboardViewModels_ResolveV2Services_AndExposeBaseValuationAndPortfolioHistory()
    {
        var root = CreateTempRoot("V2ViewModels");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var now = DateTime.UtcNow;
            var provider = new FakeProvider(
                ratesHandler: (_, _) => Task.FromResult<IReadOnlyList<ExchangeRateQuote>>(
                [
                    new ExchangeRateQuote("USD", "TRY", 36.00m, "TestFX", now),
                    new ExchangeRateQuote("EUR", "TRY", 39.00m, "TestFX", now),
                    new ExchangeRateQuote("GBP", "TRY", 45.00m, "TestFX", now)
                ]),
                priceHandler: (holding, _, _) => Task.FromResult<MarketPriceQuote?>(new MarketPriceQuote(holding.Symbol, holding.CurrencyCode, holding.CurrentPrice + 5m, "TestQuote", now)));

            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root), marketDataProvider: provider);
            Assert.NotNull(container.GetRequiredService<MarketDataService>());
            Assert.NotNull(container.GetRequiredService<SmartCsvImportService>());
            Assert.NotNull(container.GetRequiredService<PortfolioSnapshotStore>());

            var invVm = container.GetRequiredService<InvestmentsViewModel>();
            await invVm.RefreshMarketDataAsync();

            Assert.Equal("TRY", invVm.BaseCurrency);
            Assert.True(invVm.BaseValuation.TotalMarketValue > 0m);
            Assert.NotEmpty(invVm.PortfolioHistory);

            var dashVm = container.GetRequiredService<DashboardViewModel>();
            dashVm.Refresh();
            Assert.NotNull(dashVm.InvestmentSummary);
            Assert.NotNull(dashVm.InvestmentSummary!.BaseValuation);
            Assert.NotEmpty(dashVm.InvestmentSummary.PortfolioHistory!);
        }
        finally
        {
            Cleanup(root);
        }
    }

    private sealed class FakeProvider(
        Func<IReadOnlyCollection<string>, string, Task<IReadOnlyList<ExchangeRateQuote>>> ratesHandler,
        Func<InvestmentHolding, IReadOnlyList<ExchangeRateQuote>, CancellationToken, Task<MarketPriceQuote?>> priceHandler) : IMarketDataProvider
    {
        public Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
            IReadOnlyCollection<string> currencies,
            string targetCurrency = "TRY",
            CancellationToken cancellationToken = default) => ratesHandler(currencies, targetCurrency);

        public Task<MarketPriceQuote?> FetchAssetPriceAsync(
            InvestmentHolding holding,
            IReadOnlyList<ExchangeRateQuote> knownRates,
            CancellationToken cancellationToken = default) => priceHandler(holding, knownRates, cancellationToken);
    }

    private sealed class SequenceHttpHandler(Func<Uri, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request.RequestUri!));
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
