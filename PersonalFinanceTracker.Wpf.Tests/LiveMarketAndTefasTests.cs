using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Data.Sqlite;
using PersonalFinanceTracker.Core;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class LiveMarketAndTefasTests
{
    [Fact]
    public async Task CompositeProvider_YahooBistAutoIsResolution_AndPreviousCloseOn1YChart_ParseCorrectly()
    {
        var fixedNow = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
        var ts1 = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ts2 = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ts3 = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        // Notice chartPreviousClose (250) reflects 1y start, while history[-2] is 320 and regularMarketPrice is 336 (+5.00% daily)
        var thyaoJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "TRY",
                    "symbol": "THYAO.IS",
                    "shortName": "TURK HAVA YOLLARI",
                    "regularMarketPrice": 336.00,
                    "chartPreviousClose": 250.00
                  },
                  "timestamp": [{{ts1}}, {{ts2}}, {{ts3}}],
                  "indicators": {
                    "quote": [{
                      "open": [310.0, 315.0, 322.0],
                      "high": [316.0, 323.0, 338.0],
                      "low": [308.0, 314.0, 321.0],
                      "close": [314.0, 320.0, 336.0]
                    }]
                  }
                }]
              }
            }
            """;

        // Raw fallback symbol test when .IS returns 404 (e.g. an ETF or raw TRY ticker)
        var rawJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "USD",
                    "symbol": "QQQ",
                    "shortName": "Invesco QQQ Trust",
                    "regularMarketPrice": 520.00,
                    "regularMarketPreviousClose": 500.00
                  },
                  "timestamp": [{{ts2}}, {{ts3}}],
                  "indicators": {
                    "quote": [{
                      "close": [500.0, 520.0]
                    }]
                  }
                }]
              }
            }
            """;

        var requestedUrls = new List<string>();
        var handler = new RouteHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            requestedUrls.Add(url);
            if (url.Contains("THYAO.IS", StringComparison.OrdinalIgnoreCase))
                return JsonOk(thyaoJson);
            if (url.Contains("QQQ.IS", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (url.Contains("/QQQ?", StringComparison.OrdinalIgnoreCase))
                return JsonOk(rawJson);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);

        var thyaoHolding = new InvestmentHolding(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 10m, 280m, 300m, "TRY", DateTime.Today, "", fixedNow);
        var thyaoSnap = await provider.FetchAssetSnapshotAsync(thyaoHolding, [], historyDays: 365);
        Assert.NotNull(thyaoSnap);
        Assert.Equal(336.00m, thyaoSnap!.Quote.Price);
        Assert.Equal("Yahoo", thyaoSnap.Quote.Source);
        Assert.Equal("15 dk gecikmeli", thyaoSnap.Quote.DelayBadge);
        Assert.Equal("TURK HAVA YOLLARI", thyaoSnap.Quote.ResolvedName);
        Assert.Equal(320.00m, thyaoSnap.Quote.PreviousClose);
        Assert.Equal(5.00m, thyaoSnap.Quote.DailyChangePercent); // Must NOT use chartPreviousClose (250.00)!
        Assert.Equal(3, thyaoSnap.History.Count);
        Assert.Contains(requestedUrls, u => u.Contains("THYAO.IS", StringComparison.OrdinalIgnoreCase) && u.Contains("range=1y", StringComparison.OrdinalIgnoreCase));

        // Verify .IS failed -> raw QQQ fallback works cleanly
        var qqqHolding = new InvestmentHolding(2, 1, "QQQ", "QQQ", InvestmentAssetType.Stock, 2m, 450m, 500m, "TRY", DateTime.Today, "", fixedNow);
        var qqqSnap = await provider.FetchAssetSnapshotAsync(qqqHolding, [], historyDays: 30);
        Assert.NotNull(qqqSnap);
        Assert.Equal(520.00m, qqqSnap!.Quote.Price);
        Assert.Equal(4.00m, qqqSnap.Quote.DailyChangePercent);
    }

    [Fact]
    public async Task CompositeProvider_BinanceCrypto_AndYahooFallbackOnHttp451_WorkWithFxConversion()
    {
        var fixedNow = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
        var ms1 = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var ms2 = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var sec1 = ms1 / 1000;
        var sec2 = ms2 / 1000;

        var binanceTicker = """{"symbol":"BTCUSDT","lastPrice":"90000.00","prevClosePrice":"88000.00","priceChangePercent":"2.27"}""";
        var binanceKlines = $$"""[[{{ms1}},"87000","89000","86500","88000"],[{{ms2}},"88000","91000","87800","90000"]]""";
        var yahooBtcUsd = $$"""
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "USD",
                    "symbol": "BTC-USD",
                    "regularMarketPrice": 91000.00,
                    "regularMarketPreviousClose": 89000.00
                  },
                  "timestamp": [{{sec1}}, {{sec2}}],
                  "indicators": { "quote": [{ "close": [89000.0, 91000.0] }] }
                }]
              }
            }
            """;

        var blockBinance = false;
        var handler = new RouteHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("api.binance.com", StringComparison.OrdinalIgnoreCase))
            {
                if (blockBinance)
                    return new HttpResponseMessage(HttpStatusCode.UnavailableForLegalReasons); // 451
                if (url.Contains("BTCTRY", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.BadRequest); // force BTCUSDT + FX path
                if (url.Contains("/ticker/24hr", StringComparison.OrdinalIgnoreCase))
                    return JsonOk(binanceTicker);
                if (url.Contains("/klines", StringComparison.OrdinalIgnoreCase))
                    return JsonOk(binanceKlines);
            }
            if (url.Contains("BTC-USD", StringComparison.OrdinalIgnoreCase))
                return JsonOk(yahooBtcUsd);

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);
        var rates = new List<ExchangeRateQuote> { new("USD", "TRY", 35.00m, "TCMB", fixedNow) };
        var btcTry = new InvestmentHolding(1, 1, "BTC", "Bitcoin", InvestmentAssetType.Crypto, 0.1m, 2_500_000m, 2_800_000m, "TRY", DateTime.Today, "", fixedNow);

        // 1. Primary Binance BTCUSDT * USD/TRY = 90.000 * 35 = 3.150.000 TRY
        var primarySnap = await provider.FetchAssetSnapshotAsync(btcTry, rates, historyDays: 30);
        Assert.NotNull(primarySnap);
        Assert.Equal("Binance", primarySnap!.Quote.Source);
        Assert.Equal("Canlı", primarySnap.Quote.DelayBadge);
        Assert.Equal(3_150_000.00m, primarySnap.Quote.Price);
        Assert.Equal(2.27m, primarySnap.Quote.DailyChangePercent);
        Assert.Equal(2, primarySnap.History.Count);
        Assert.Equal(3_080_000.00m, primarySnap.History[0].ClosePrice);

        // 2. Binance returns HTTP 451 -> Automatic Yahoo BTC-USD fallback * 35 = 3.185.000 TRY
        blockBinance = true;
        var fallbackSnap = await provider.FetchAssetSnapshotAsync(btcTry, rates, historyDays: 30);
        Assert.NotNull(fallbackSnap);
        Assert.Equal("Yahoo", fallbackSnap!.Quote.Source);
        Assert.Equal(3_185_000.00m, fallbackSnap.Quote.Price);
        Assert.Equal(2, fallbackSnap.History.Count);
    }

    [Fact]
    public async Task CompositeProvider_TefasBindHistoryInfo_ParsesHeadersAndWeekendLookback()
    {
        var fixedNow = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc); // Sunday!
        var thuMs = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var friMs = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        var tefasJson = $$"""
            {
              "data": [
                { "TARIH": "{{thuMs}}", "FONKOD": "AFT", "FONUNVAN": "AK PORTFÖY YENİ TEKNOLOJİLER YABANCI HİSSE SENEDİ FONU", "FIYAT": 0.700000 },
                { "TARIH": "{{friMs}}", "FONKOD": "AFT", "FONUNVAN": "AK PORTFÖY YENİ TEKNOLOJİLER YABANCI HİSSE SENEDİ FONU", "FIYAT": 0.714000 }
              ]
            }
            """;

        string? capturedBody = null;
        var seenReferer = false;
        var seenOrigin = false;
        var seenXrw = false;

        var handler = new RouteHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("tefas.gov.tr/api/DB/BindHistoryInfo", StringComparison.OrdinalIgnoreCase))
            {
                seenReferer = req.Headers.TryGetValues("Referer", out var refs) && refs.Any(v => v.Contains("tefas.gov.tr", StringComparison.OrdinalIgnoreCase));
                seenOrigin = req.Headers.TryGetValues("Origin", out var orgs) && orgs.Any(v => v.Contains("tefas.gov.tr", StringComparison.OrdinalIgnoreCase));
                seenXrw = req.Headers.TryGetValues("X-Requested-With", out var xrws) && xrws.Any(v => v == "XMLHttpRequest");
                capturedBody = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();

                if (capturedBody?.Contains("fontip=YAT", StringComparison.OrdinalIgnoreCase) == true
                    && capturedBody.Contains("fonkod=MAC", StringComparison.OrdinalIgnoreCase))
                {
                    return JsonOk("""{"data":[]}"""); // force fallback to EMK for MAC if configured
                }

                return JsonOk(tefasJson);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);

        var aftHolding = new InvestmentHolding(1, 1, "AFT", "AFT", InvestmentAssetType.Fund, 1000m, 0.55m, 0.65m, "TRY", DateTime.Today, "", fixedNow);
        var aftSnap = await provider.FetchAssetSnapshotAsync(aftHolding, [], historyDays: 30);

        Assert.NotNull(aftSnap);
        Assert.True(seenReferer);
        Assert.True(seenOrigin);
        Assert.True(seenXrw);
        Assert.Equal(0.714m, aftSnap!.Quote.Price);
        Assert.Equal(0.700m, aftSnap.Quote.PreviousClose);
        Assert.Equal(2.00m, aftSnap.Quote.DailyChangePercent);
        Assert.Equal("TEFAS", aftSnap.Quote.Source);
        Assert.Equal("TEFAS Günlük", aftSnap.Quote.DelayBadge);
        Assert.Equal("AK PORTFÖY YENİ TEKNOLOJİLER YABANCI HİSSE SENEDİ FONU", aftSnap.Quote.ResolvedName);
        Assert.Equal(2, aftSnap.History.Count);
        Assert.Contains("fontip=YAT", capturedBody, StringComparison.OrdinalIgnoreCase);

        // Verify EMK fallback when YAT returns empty data
        var macHolding = new InvestmentHolding(2, 1, "MAC", "MAC", InvestmentAssetType.Fund, 100m, 10m, 11m, "TRY", DateTime.Today, "", fixedNow);
        var macSnap = await provider.FetchAssetSnapshotAsync(macHolding, [], historyDays: 7);
        Assert.NotNull(macSnap);
        Assert.Contains("fontip=EMK", capturedBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CompositeProvider_MetalsGoldAndSilver_ComputeGramPriceAndAlignedHistory()
    {
        var fixedNow = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
        var sec1 = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var sec2 = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        var goldOzJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": { "currency": "USD", "regularMarketPrice": 2650.00, "regularMarketPreviousClose": 2600.00 },
                  "timestamp": [{{sec1}}, {{sec2}}],
                  "indicators": { "quote": [{ "close": [2600.00, 2650.00] }] }
                }]
              }
            }
            """;
        var silverOzJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": { "currency": "USD", "regularMarketPrice": 31.1034768, "regularMarketPreviousClose": 30.00 },
                  "timestamp": [{{sec1}}, {{sec2}}],
                  "indicators": { "quote": [{ "close": [30.00, 31.1034768] }] }
                }]
              }
            }
            """;
        var usdTryChartJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": { "currency": "TRY", "regularMarketPrice": 35.00 },
                  "timestamp": [{{sec1}}, {{sec2}}],
                  "indicators": { "quote": [{ "close": [34.50, 35.00] }] }
                }]
              }
            }
            """;

        var handler = new RouteHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("GC%3DF", StringComparison.OrdinalIgnoreCase) || url.Contains("GC=F", StringComparison.OrdinalIgnoreCase))
                return JsonOk(goldOzJson);
            if (url.Contains("SI%3DF", StringComparison.OrdinalIgnoreCase) || url.Contains("SI=F", StringComparison.OrdinalIgnoreCase))
                return JsonOk(silverOzJson);
            if (url.Contains("USDTRY%3DX", StringComparison.OrdinalIgnoreCase) || url.Contains("USDTRY=X", StringComparison.OrdinalIgnoreCase))
                return JsonOk(usdTryChartJson);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);
        var tcmbRates = new List<ExchangeRateQuote> { new("USD", "TRY", 35.00m, "TCMB", fixedNow) };

        var gold = new InvestmentHolding(1, 1, "XAU_TRY", "Gram Altın", InvestmentAssetType.GoldCommodity, 10m, 2600m, 2900m, "TRY", DateTime.Today, "", fixedNow);
        var goldSnap = await provider.FetchAssetSnapshotAsync(gold, tcmbRates, historyDays: 30);
        Assert.NotNull(goldSnap);
        var expectedGoldSpot = decimal.Round((2650.00m * 35.00m) / 31.1034768m, 2);
        Assert.Equal(expectedGoldSpot, goldSnap!.Quote.Price);
        Assert.Equal("TCMB+Yahoo", goldSnap.Quote.Source);
        Assert.Equal(2, goldSnap.History.Count);
        var expectedDay1Gold = decimal.Round((2600.00m * 34.50m) / 31.1034768m, 2);
        Assert.Equal(expectedDay1Gold, goldSnap.History[0].ClosePrice);

        var silver = new InvestmentHolding(2, 1, "GUMUS", "Gram Gümüş", InvestmentAssetType.GoldCommodity, 50m, 30m, 33m, "TRY", DateTime.Today, "", fixedNow);
        var silverSnap = await provider.FetchAssetSnapshotAsync(silver, tcmbRates, historyDays: 30);
        Assert.NotNull(silverSnap);
        Assert.Equal(35.00m, silverSnap!.Quote.Price); // (31.1034768 * 35.00) / 31.1034768 = 35.00
    }

    [Fact]
    public async Task MarketDataService_ZeroDataLoss_TtlCache_AndHistoryStore_PreserveSchemaV4()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.LiveMarket", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var invStore = new InvestmentStore(db, 1);
            var historyStore = new MarketPriceHistoryStore(db);

            var thyaoId = invStore.Create(new InvestmentHoldingInput("THYAO", "THY", InvestmentAssetType.Stock, 100m, 280m, 325m, "TRY", DateTime.Today, ""));
            var btcId = invStore.Create(new InvestmentHoldingInput("BTC", "Bitcoin", InvestmentAssetType.Crypto, 0.2m, 2_500_000m, 3_100_000m, "TRY", DateTime.Today, ""));

            var now = DateTime.UtcNow;
            historyStore.UpsertSnapshotBatch(
            [
                (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                    new MarketPriceQuote("THYAO", "TRY", 325m, "Yahoo", now, 320m, 1.56m, "15 dk gecikmeli"),
                    [new MarketPricePoint(DateTime.Today.AddDays(-1), 320m), new MarketPricePoint(DateTime.Today, 325m)])),
                (InvestmentAssetType.Crypto, new MarketAssetSnapshot(
                    new MarketPriceQuote("BTC", "TRY", 3_100_000m, "Binance", now, 3_050_000m, 1.64m, "Canlı"),
                    [new MarketPricePoint(DateTime.Today.AddDays(-1), 3_050_000m), new MarketPricePoint(DateTime.Today, 3_100_000m)]))
            ]);

            // 1. Outage / 0 / invalid provider -> ZERO DATA LOSS: prices, quote metadata & history stay intact!
            var fetchCalls = 0;
            var failingProvider = new StubProvider(
                ratesHandler: (_, _) => throw new HttpRequestException("Network down"),
                snapshotHandler: (holding, _, _, _) =>
                {
                    fetchCalls++;
                    if (holding.Symbol == "THYAO")
                        return Task.FromResult<MarketAssetSnapshot?>(new MarketAssetSnapshot(
                            new MarketPriceQuote("THYAO", "TRY", 0m, "Yahoo", DateTime.UtcNow), []));
                    throw new TaskCanceledException("Timeout");
                });

            var result = await new MarketDataService(db, 1, failingProvider).RefreshPortfolioAndRatesAsync(CancellationToken.None, forceRefresh: true);
            Assert.True(result.UsedOfflineFallback);
            Assert.Equal(0, result.UpdatedHoldingsCount);
            Assert.NotNull(result.FailedSymbols);
            Assert.Contains("THYAO", result.FailedSymbols!);
            Assert.Contains("BTC", result.FailedSymbols!);
            Assert.Equal(325m, invStore.Load().Single(h => h.Id == thyaoId).CurrentPrice);
            Assert.Equal(3_100_000m, invStore.Load().Single(h => h.Id == btcId).CurrentPrice);
            Assert.Equal(2, historyStore.LoadHistory("THYAO", InvestmentAssetType.Stock, "TRY", 30).Count);
            Assert.Equal(2, historyStore.LoadRecentSparklines(invStore.Load(), 30).Count);

            // 2. TTL cache check: forceRefresh=false skips recently updated holdings without hitting provider
            fetchCalls = 0;
            var ttlResult = await new MarketDataService(db, 1, failingProvider).RefreshPortfolioAndRatesAsync(CancellationToken.None, forceRefresh: false);
            Assert.Equal(0, fetchCalls);
            Assert.Equal(2, ttlResult.SkippedHoldingsCount);

            // 3. Verify PRAGMA user_version stayed strictly 4 after MarketPriceHistory / MarketQuoteCache creation
            using var conn = db.OpenReadOnly();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            Assert.Equal(WorkspaceSchemaMigrator.CurrentVersion, version);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task DemoWorkspaceSeeder_AndHeadlessViewModel_Support90DaySparklinesDrawerAndSymbolLookup()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.DemoMarket", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            var seeder = new DemoWorkspaceSeeder(db);
            var demoId = seeder.SeedOrResetDemoWorkspace(DateTime.Today);
            var demoHoldings = new InvestmentStore(db, demoId).Load();
            Assert.Contains(demoHoldings, h => h.AssetType == InvestmentAssetType.Fund && h.Symbol == "AFT");

            var historyStore = new MarketPriceHistoryStore(db);
            var sparklines = historyStore.LoadRecentSparklines(demoHoldings, days: 30);
            Assert.Equal(demoHoldings.Count, sparklines.Count);
            var fullAftHistory = historyStore.LoadHistory("AFT", InvestmentAssetType.Fund, "TRY", 365);
            Assert.Equal(90, fullAftHistory.Count);

            // Wire mock live lookup provider via FinanceServiceContainer
            var lookupProvider = new StubProvider(
                ratesHandler: (_, _) => Task.FromResult<IReadOnlyList<ExchangeRateQuote>>([new("USD", "TRY", 35.50m, "TCMB", DateTime.UtcNow)]),
                snapshotHandler: (holding, _, _, _) => Task.FromResult<MarketAssetSnapshot?>(new MarketAssetSnapshot(
                    new MarketPriceQuote(holding.Symbol, "TRY", 342.10m, "Yahoo", DateTime.UtcNow, 335.00m, 2.12m, "15 dk gecikmeli", "Türk Hava Yolları"),
                    [new MarketPricePoint(DateTime.Today.AddDays(-1), 335m), new MarketPricePoint(DateTime.Today, 342.10m)])));

            var wsContext = new WorkspaceContext();
            wsContext.Select(new WorkspaceRecord(demoId, "Demo Portföyü", WorkspaceType.Personal, DateTime.UtcNow));
            var container = FinanceServiceContainer.CreateForDatabase(db, wsContext, lookupProvider);
            var vm = container.GetRequiredService<InvestmentsViewModel>();
            vm.Refresh();

            var aft = Assert.Single(vm.AllHoldings, h => h.Symbol == "AFT");
            vm.SelectHolding(aft);
            Assert.Equal(90, vm.SelectedChartDays);
            Assert.Equal(90, vm.SelectedHoldingHistory.Count);
            vm.SetChartRangeDays(30);
            Assert.Equal(31, vm.SelectedHoldingHistory.Count); // cutoff >= Today.AddDays(-30) includes 31 calendar days

            vm.SetAutoRefreshMinutes(5);
            Assert.Equal(5, vm.MarketAutoRefreshMinutes);

            var lookup = await vm.LookupSymbolAsync("THYAO", InvestmentAssetType.Stock, "TRY");
            Assert.NotNull(lookup);
            Assert.Equal(342.10m, lookup!.Quote.Price);
            Assert.Equal("Türk Hava Yolları", lookup.Quote.ResolvedName);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static HttpResponseMessage JsonOk(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class RouteHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    private sealed class StubProvider(
        Func<IReadOnlyCollection<string>, string, Task<IReadOnlyList<ExchangeRateQuote>>> ratesHandler,
        Func<InvestmentHolding, IReadOnlyList<ExchangeRateQuote>, int, CancellationToken, Task<MarketAssetSnapshot?>> snapshotHandler) : IMarketDataProvider
    {
        public Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
            IReadOnlyCollection<string> currencies,
            string targetCurrency = "TRY",
            CancellationToken cancellationToken = default)
            => ratesHandler(currencies, targetCurrency);

        public async Task<MarketPriceQuote?> FetchAssetPriceAsync(
            InvestmentHolding holding,
            IReadOnlyList<ExchangeRateQuote> knownRates,
            CancellationToken cancellationToken = default)
            => (await snapshotHandler(holding, knownRates, 30, cancellationToken).ConfigureAwait(false))?.Quote;

        public Task<MarketAssetSnapshot?> FetchAssetSnapshotAsync(
            InvestmentHolding holding,
            IReadOnlyList<ExchangeRateQuote> knownRates,
            int historyDays = 365,
            CancellationToken cancellationToken = default)
            => snapshotHandler(holding, knownRates, historyDays, cancellationToken);
    }
}
