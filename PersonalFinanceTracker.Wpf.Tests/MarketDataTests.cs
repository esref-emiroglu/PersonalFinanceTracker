using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class MarketDataTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void ExchangeRateStore_OnSchemaFourDatabaseWithoutTable_ReturnsEmptyWithoutModifyingFile()
    {
        var root = CreateTempRoot("FxReadOnly");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var hashBefore = HashFile(path);

            var database = FinanceDatabase.ForTest(path, root);
            var rates = new ExchangeRateStore(database).LoadAll();

            Assert.Empty(rates);
            Assert.Equal(hashBefore, HashFile(path));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void CurrencyConversionService_ConsolidatesDirectInverseAndPivotRates_AndReportsMissingCurrencies()
    {
        var t1 = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        var rates = new[]
        {
            new ExchangeRateQuote("USD", "TRY", 35m, "TCMB", t2),
            new ExchangeRateQuote("EUR", "USD", 1.10m, "FX", t1)
        };

        var summary = CurrencyConversionService.Consolidate(
            new Dictionary<string, decimal>
            {
                ["TRY"] = 10_000m,
                ["USD"] = 100m,
                ["EUR"] = 50m,
                ["GBP"] = 25m
            },
            rates,
            "TRY");

        // 10000 + (100 * 35 = 3500) + (50 * 1.10 * 35 = 1925) = 15425
        Assert.Equal("TRY", summary.BaseCurrency);
        Assert.Equal(15_425m, summary.ConsolidatedAmount);
        Assert.Equal(3, summary.ConvertedCurrencyCount);
        Assert.Equal(["GBP"], summary.MissingRateCurrencies);
        Assert.Equal(t1, summary.OldestRateTimestampUtc);

        Assert.True(CurrencyConversionService.TryConvert(70m, "TRY", "USD", rates, out var usd, out _));
        Assert.Equal(2m, usd);
    }

    [Fact]
    public async Task LiveMarketDataProvider_ParsesTcmbXml_FrankfurterFallback_CoinGecko_AndYahooFinance()
    {
        var tcmbXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <Tarih_Date>
              <Currency CurrencyCode="USD">
                <Unit>1</Unit>
                <ForexBuying>35.2000</ForexBuying>
                <ForexSelling>35.4000</ForexSelling>
              </Currency>
              <Currency CurrencyCode="JPY">
                <Unit>100</Unit>
                <ForexSelling>23.5000</ForexSelling>
              </Currency>
            </Tarih_Date>
            """;

        var frankfurterJson = """{"amount":1.0,"base":"TRY","rates":{"EUR":0.025}}""";
        var coinGeckoJson = """{"bitcoin":{"try":3250000}}""";
        var yahooThyaoJson = """{"chart":{"result":[{"meta":{"regularMarketPrice":324.50}}]}}""";
        var yahooAaplJson = """{"chart":{"result":[{"meta":{"regularMarketPrice":231.25}}]}}""";
        var yahooGoldJson = """{"chart":{"result":[{"meta":{"regularMarketPrice":2680.00}}]}}""";

        var tcmbRequests = 0;
        var handler = new StubHttpMessageHandler(uri =>
        {
            if (uri.Host.Contains("tcmb.gov.tr", StringComparison.OrdinalIgnoreCase))
            {
                tcmbRequests++;
                if (tcmbRequests == 1)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(tcmbXml, Encoding.UTF8, "application/xml") };
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            if (uri.Host.Contains("frankfurter.app", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(frankfurterJson, Encoding.UTF8, "application/json") };
            if (uri.Host.Contains("coingecko.com", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(coinGeckoJson, Encoding.UTF8, "application/json") };
            if (uri.AbsoluteUri.Contains("THYAO.IS", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(yahooThyaoJson, Encoding.UTF8, "application/json") };
            if (uri.AbsoluteUri.Contains("AAPL", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(yahooAaplJson, Encoding.UTF8, "application/json") };
            if (uri.AbsoluteUri.Contains("GC%3DF", StringComparison.OrdinalIgnoreCase) || uri.AbsoluteUri.Contains("GC=F", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(yahooGoldJson, Encoding.UTF8, "application/json") };

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        var provider = new LiveMarketDataProvider(httpClient);

        var tcmbRates = await provider.FetchExchangeRatesAsync(["USD", "JPY"], "TRY");
        Assert.Equal(2, tcmbRates.Count);
        Assert.Equal(35.40m, tcmbRates.Single(r => r.BaseCurrency == "USD").Rate);
        Assert.Equal(0.235m, tcmbRates.Single(r => r.BaseCurrency == "JPY").Rate);
        Assert.All(tcmbRates, r => Assert.Equal("TCMB", r.Source));

        // Second call forces TCMB 503 -> Frankfurter fallback
        var fallbackRates = await provider.FetchExchangeRatesAsync(["EUR"], "TRY");
        var eur = Assert.Single(fallbackRates);
        Assert.Equal(40m, eur.Rate);
        Assert.Equal("Frankfurter", eur.Source);

        var now = DateTime.UtcNow;
        var thyao = new InvestmentHolding(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 10m, 250m, 300m, "TRY", DateTime.Today, "", now);
        var aapl = new InvestmentHolding(2, 1, "AAPL", "Apple", InvestmentAssetType.Stock, 5m, 190m, 220m, "USD", DateTime.Today, "", now);
        var btc = new InvestmentHolding(3, 1, "BTC", "Bitcoin", InvestmentAssetType.Crypto, 0.1m, 3000000m, 3100000m, "TRY", DateTime.Today, "", now);
        var gau = new InvestmentHolding(4, 1, "GAU", "Gram Altın", InvestmentAssetType.GoldCommodity, 10m, 2700m, 3000m, "TRY", DateTime.Today, "", now);
        var usd = new InvestmentHolding(5, 1, "USD", "Dolar", InvestmentAssetType.Currency, 100m, 33m, 34m, "TRY", DateTime.Today, "", now);

        Assert.Equal(324.50m, (await provider.FetchAssetPriceAsync(thyao, tcmbRates))!.Price);
        Assert.Equal(231.25m, (await provider.FetchAssetPriceAsync(aapl, tcmbRates))!.Price);
        Assert.Equal(3250000m, (await provider.FetchAssetPriceAsync(btc, tcmbRates))!.Price);
        var expectedGramTry = decimal.Round((2680.00m / 31.1034768m) * 35.40m, 2);
        Assert.Equal(expectedGramTry, (await provider.FetchAssetPriceAsync(gau, tcmbRates))!.Price);
        Assert.Equal(35.40m, (await provider.FetchAssetPriceAsync(usd, tcmbRates))!.Price);
    }

    [Fact]
    public async Task MarketDataSyncService_UpdatesRatesAndPricesAtomically_AndFallsBackGracefullyWhenOffline()
    {
        var root = CreateTempRoot("MarketSync");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);
            var now = DateTime.UtcNow;

            var onlineProvider = new FakeMarketDataProvider(
                ratesHandler: (_, _) => Task.FromResult<IReadOnlyList<ExchangeRateQuote>>(
                [
                    new ExchangeRateQuote("USD", "TRY", 36.25m, "TestFX", now),
                    new ExchangeRateQuote("EUR", "TRY", 39.10m, "TestFX", now)
                ]),
                priceHandler: (h, _, _) => Task.FromResult<MarketPriceQuote?>(h.Symbol switch
                {
                    "THYAO" => new MarketPriceQuote("THYAO", "TRY", 340m, "TestStock", now),
                    "AAPL" => new MarketPriceQuote("AAPL", "USD", 240m, "TestStock", now),
                    _ => null
                }));

            var sync = new MarketDataSyncService(database, 1, onlineProvider);
            var onlineResult = await sync.RefreshPortfolioAndRatesAsync();

            Assert.Equal(2, onlineResult.UpdatedHoldingsCount);
            Assert.Equal(2, onlineResult.SkippedHoldingsCount); // GAU & AFT skipped
            Assert.Equal(2, onlineResult.UpdatedRatesCount);
            Assert.False(onlineResult.UsedOfflineFallback);

            var reloaded = new InvestmentStore(database, 1).Load();
            Assert.Equal(340m, reloaded.Single(h => h.Symbol == "THYAO").CurrentPrice);
            Assert.Equal(240m, reloaded.Single(h => h.Symbol == "AAPL").CurrentPrice);
            Assert.Equal(36.25m, new ExchangeRateStore(database).LoadAll().Single(r => r.BaseCurrency == "USD").Rate);

            // Now simulate offline failure: cached rates and updated prices must remain intact
            var offlineProvider = new FakeMarketDataProvider(
                ratesHandler: (_, _) => throw new HttpRequestException("Ağ bağlantısı yok"),
                priceHandler: (_, _, _) => throw new HttpRequestException("Ağ bağlantısı yok"));

            var offlineResult = await new MarketDataSyncService(database, 1, offlineProvider).RefreshPortfolioAndRatesAsync();
            Assert.Equal(0, offlineResult.UpdatedHoldingsCount);
            Assert.Equal(0, offlineResult.UpdatedRatesCount);
            Assert.True(offlineResult.UsedOfflineFallback);
            Assert.NotEmpty(offlineResult.Warnings);
            Assert.Equal(340m, new InvestmentStore(database, 1).Load().Single(h => h.Symbol == "THYAO").CurrentPrice);
            Assert.Equal(36.25m, new ExchangeRateStore(database).LoadAll().Single(r => r.BaseCurrency == "USD").Rate);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void AdvancedFinancialAnalysis_ComputesConsolidatedTryNetWorth_AcrossMultiCurrencyAccountsAndInvestments()
    {
        var start = new DateTime(2026, 12, 1);
        var end = new DateTime(2026, 12, 31);
        var accounts = new List<FinancialAccount>
        {
            new(1, 1, "TRY Banka", FinancialAccountType.Bank, "Bank", "TRY", 10_000m, 0m, 0m, start, start, false),
            new(2, 1, "USD Banka", FinancialAccountType.Bank, "Bank", "USD", 200m, 0m, 0m, start, start, false)
        };
        var investments = new List<InvestmentHolding>
        {
            new(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 10m, 200m, 300m, "TRY", start, "", start),
            new(2, 1, "AAPL", "Apple", InvestmentAssetType.Stock, 5m, 150m, 200m, "USD", start, "", start)
        };
        var rates = new List<ExchangeRateQuote>
        {
            new("USD", "TRY", 35m, "TCMB", DateTime.UtcNow)
        };

        var analysis = new AdvancedFinancialAnalysisService().Create(start, end, [], accounts, [], [], investments, rates);
        Assert.NotNull(analysis.ConsolidatedNetWorth);
        // TRY net = 10000 + 3000 = 13000; USD net = 200 + 1000 = 1200 USD * 35 = 42000 TRY => Total = 55000 TRY
        Assert.Equal(55_000m, analysis.ConsolidatedNetWorth!.ConsolidatedAmount);
        Assert.Equal(2, analysis.ConsolidatedNetWorth.ConvertedCurrencyCount);
        Assert.Empty(analysis.ConsolidatedNetWorth.MissingRateCurrencies);
    }

    [Fact]
    public async Task InvestmentsView_RefreshMarketDataAsync_UpdatesPricesAndConsolidatedSummary_AndReportsViewShowsConsolidatedNetWorth()
    {
        var root = CreateTempRoot("MarketUi");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);
            var now = DateTime.UtcNow;

            var mockProvider = new FakeMarketDataProvider(
                ratesHandler: (_, _) => Task.FromResult<IReadOnlyList<ExchangeRateQuote>>(
                [
                    new ExchangeRateQuote("USD", "TRY", 36m, "MockFX", now)
                ]),
                priceHandler: (h, _, _) => Task.FromResult<MarketPriceQuote?>(h.Symbol switch
                {
                    "THYAO" => new MarketPriceQuote("THYAO", "TRY", 350m, "MockStock", now),
                    "AAPL" => new MarketPriceQuote("AAPL", "USD", 250m, "MockStock", now),
                    _ => null
                }));

            var view = wpf.Invoke(() => new InvestmentsView(new WorkspaceContext(), database, mockProvider));
            var refreshTask = wpf.Invoke(() => view.RefreshMarketDataAsync());
            await refreshTask;

            wpf.Invoke(() =>
            {
                view.UpdateLayout();
                var subtitle = Assert.IsType<TextBlock>(view.FindName("CurrencySubtitleText")).Text;
                Assert.Contains("USD", subtitle, StringComparison.Ordinal);
                Assert.Contains("Konsolide", subtitle, StringComparison.Ordinal);
                Assert.Contains("2 varlık fiyatı", Assert.IsType<TextBlock>(view.FindName("StatusText")).Text, StringComparison.Ordinal);

                var main = new MainWindow(database) { Width = 1440, Height = 900 };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var overviewNote = Assert.IsType<TextBlock>(main.FindName("OverviewInvestmentCurrencyNote")).Text;
                    Assert.Contains("USD", overviewNote, StringComparison.Ordinal);
                    Assert.Contains("Konsolide", overviewNote, StringComparison.Ordinal);

                    var reportsButton = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                    reportsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, reportsButton));
                    main.UpdateLayout();

                    var reportsView = Assert.IsType<ReportsView>(Assert.IsType<ContentControl>(main.FindName("ReportsPage")).Content);
                    reportsView.UpdateLayout();
                    var positionText = Assert.IsType<TextBlock>(reportsView.FindName("AccountPositionText")).Text;
                    Assert.Contains("Konsolide Net Varlık (TRY):", positionText, StringComparison.Ordinal);
                }
                finally { main.Close(); }
            });
        }
        finally
        {
            Cleanup(root);
        }
    }

    private sealed class FakeMarketDataProvider(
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

    private sealed class StubHttpMessageHandler(Func<Uri, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(responder(request.RequestUri!));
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
