using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using PersonalFinanceTracker.Core;
using PersonalFinanceTracker.Wpf.Controls;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class ProChartAndWatchlistTests
{
    [Fact]
    public async Task CompositeProvider_OhlcvVolumeAndIntraday1G_AndTefasHasOhlcFalse_ParseCorrectly()
    {
        var fixedNow = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
        var ts1 = new DateTimeOffset(2026, 12, 16, 9, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ts2 = new DateTimeOffset(2026, 12, 16, 9, 45, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        var yahooIntradayJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "TRY",
                    "symbol": "THYAO.IS",
                    "shortName": "TURK HAVA YOLLARI",
                    "regularMarketPrice": 342.50,
                    "chartPreviousClose": 336.00
                  },
                  "timestamp": [{{ts1}}, {{ts2}}],
                  "indicators": {
                    "quote": [{
                      "open": [338.0, 340.0],
                      "high": [341.0, 343.0],
                      "low": [337.5, 339.5],
                      "close": [340.0, 342.5],
                      "volume": [125000, 210500]
                    }]
                  }
                }]
              }
            }
            """;

        var openMs1 = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var openMs2 = new DateTimeOffset(2026, 12, 16, 12, 15, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var binanceTickerJson = """
            {
              "symbol": "BTCUSDT",
              "lastPrice": "96500.00",
              "prevClosePrice": "95000.00",
              "priceChangePercent": "1.58"
            }
            """;
        var binanceKlinesJson = $$"""
            [
              [{{openMs1}}, "95100.0", "95900.0", "95000.0", "95800.0", "412.75"],
              [{{openMs2}}, "95800.0", "96600.0", "95750.0", "96500.0", "588.25"]
            ]
            """;

        var tefasJson = """
            {
              "data": [
                { "TARIH": "1765756800000", "FONKODU": "AFT", "FONUNVAN": "AK PORTFOY YENI TEKNOLOJILER", "FIYAT": 1.120 },
                { "TARIH": "1765843200000", "FONKODU": "AFT", "FONUNVAN": "AK PORTFOY YENI TEKNOLOJILER", "FIYAT": 1.154 }
              ]
            }
            """;

        var yahooIntradayCalled = false;
        var binanceIntradayCalled = false;
        var handler = new RouteHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("THYAO.IS", StringComparison.OrdinalIgnoreCase) && url.Contains("interval=15m", StringComparison.OrdinalIgnoreCase))
            {
                yahooIntradayCalled = true;
                return JsonOk(yahooIntradayJson);
            }
            if (url.Contains("ticker/24hr", StringComparison.OrdinalIgnoreCase))
                return JsonOk(binanceTickerJson);
            if (url.Contains("/api/v3/klines", StringComparison.OrdinalIgnoreCase) && url.Contains("interval=15m", StringComparison.OrdinalIgnoreCase))
            {
                binanceIntradayCalled = true;
                return JsonOk(binanceKlinesJson);
            }
            if (url.Contains("tefas.gov.tr", StringComparison.OrdinalIgnoreCase))
                return JsonOk(tefasJson);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);

        var yahooIntraday = await provider.FetchIntradaySnapshotAsync("THYAO", InvestmentAssetType.Stock, "TRY", []);
        Assert.True(yahooIntradayCalled);
        Assert.NotNull(yahooIntraday);
        Assert.True(yahooIntraday!.HasOhlc);
        Assert.True(yahooIntraday.IsIntraday);
        Assert.Equal(2, yahooIntraday.History.Count);
        Assert.Equal(125000m, yahooIntraday.History[0].Volume);
        Assert.Equal(210500m, yahooIntraday.History[1].Volume);
        Assert.True(yahooIntraday.History[1].Date > yahooIntraday.History[0].Date);

        var btcIntraday = await provider.FetchIntradaySnapshotAsync("BTC", InvestmentAssetType.Crypto, "USD", []);
        Assert.True(binanceIntradayCalled);
        Assert.NotNull(btcIntraday);
        Assert.True(btcIntraday!.HasOhlc);
        Assert.True(btcIntraday.IsIntraday);
        Assert.Equal(2, btcIntraday.History.Count);
        Assert.Equal(412.75m, btcIntraday.History[0].Volume);
        Assert.Equal(588.25m, btcIntraday.History[1].Volume);

        // TEFAS funds remain daily close-only (HasOhlc = false, IsIntraday = false) even when 1G is requested
        var tefasIntradayFallback = await provider.FetchIntradaySnapshotAsync("AFT", InvestmentAssetType.Fund, "TRY", []);
        Assert.NotNull(tefasIntradayFallback);
        Assert.False(tefasIntradayFallback!.HasOhlc);
        Assert.False(tefasIntradayFallback.IsIntraday);
        Assert.Equal(1.154m, tefasIntradayFallback.Quote.Price);
    }

    [Fact]
    public void MarketAnalyticsHelper_CalculateSimpleMovingAverage_ComputesMa20AndMa50Accurately()
    {
        var start = new DateTime(2026, 1, 1);
        var points = Enumerable.Range(1, 60)
            .Select(i => new MarketPricePoint(start.AddDays(i), i * 10m))
            .ToList();

        var ma20 = MarketAnalyticsHelper.CalculateSimpleMovingAverage(points, 20);
        var ma50 = MarketAnalyticsHelper.CalculateSimpleMovingAverage(points, 50);

        Assert.Equal(60, ma20.Count);
        Assert.Null(ma20[0]);
        Assert.Null(ma20[18]);
        // First 20 values: 10..200 -> average = 105
        Assert.Equal(105m, ma20[19]);
        // Last 20 values: 410..600 -> average = 505
        Assert.Equal(505m, ma20[^1]);

        Assert.Null(ma50[48]);
        // First 50 values: 10..500 -> average = 255
        Assert.Equal(255m, ma50[49]);
        // Last 50 values: 110..600 -> average = 355
        Assert.Equal(355m, ma50[^1]);
    }

    [Fact]
    public void WatchlistStore_CrudDefaults_AndVolumeHistoryRoundTrip_PreserveUserVersion4()
    {
        using var env = new TempDbScope();
        var watchStore = new WatchlistStore(env.Database, workspaceId: 1);

        Assert.Equal(4, ReadUserVersion(env.Database));

        watchStore.EnsureDefaultsIfEmpty();
        var defaults = watchStore.Load();
        Assert.True(defaults.Count >= 6);
        Assert.Contains(defaults, w => w.Symbol == "THYAO" && w.AssetType == InvestmentAssetType.Stock);
        Assert.Contains(defaults, w => w.Symbol == "BTC" && w.AssetType == InvestmentAssetType.Crypto);
        Assert.Contains(defaults, w => w.Symbol == "AFT" && w.AssetType == InvestmentAssetType.Fund);

        var addedId = watchStore.Add(new WatchlistItemInput("ASELS", "Aselsan", InvestmentAssetType.Stock, "TRY"));
        Assert.True(addedId > 0);
        Assert.Contains(watchStore.Load(), w => w.Symbol == "ASELS" && w.Id == addedId);

        Assert.True(watchStore.Remove(addedId));
        Assert.DoesNotContain(watchStore.Load(), w => w.Symbol == "ASELS");

        // Lazy Volume column on MarketPriceHistory + round-trip
        var histStore = new MarketPriceHistoryStore(env.Database);
        histStore.UpsertSnapshotBatch(
        [
            (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                new MarketPriceQuote("ASELS", "TRY", 75.5m, "Yahoo", DateTime.UtcNow),
                [
                    new MarketPricePoint(new DateTime(2026, 12, 15), 74.0m, 73.0m, 74.8m, 72.5m, 1_450_000m),
                    new MarketPricePoint(new DateTime(2026, 12, 16), 75.5m, 74.1m, 76.0m, 73.9m, 2_120_000m)
                ]))
        ]);

        var loaded = histStore.LoadHistory("ASELS", InvestmentAssetType.Stock, "TRY", 30);
        Assert.Equal(2, loaded.Count);
        Assert.Equal(1_450_000m, loaded[0].Volume);
        Assert.Equal(2_120_000m, loaded[1].Volume);

        // PRAGMA user_version must stay locked at 4
        Assert.Equal(4, ReadUserVersion(env.Database));
    }

    [Fact]
    public void MarketAnalyticsHelper_EmptyPortfolioBenchmark_AndSmartTypeSuggestion_WorkCorrectly()
    {
        var nonEmptyBench = new BenchmarkComparisonSummary("TRY", 12.5m, 10.0m, 2.5m, []);
        Assert.Equal("Açık yatırım pozisyonu bulunmuyor.", MarketAnalyticsHelper.FormatBenchmarkSummary(nonEmptyBench, openHoldingCount: 0));
        Assert.Contains("Reel Net Getiri", MarketAnalyticsHelper.FormatBenchmarkSummary(nonEmptyBench, openHoldingCount: 2));

        var btcHint = MarketAnalyticsHelper.DetectSuggestedAssetType("btc", InvestmentAssetType.Stock);
        Assert.NotNull(btcHint);
        Assert.Equal(InvestmentAssetType.Crypto, btcHint!.SuggestedType);
        Assert.Equal("Binance", btcHint.ProviderLabel);

        var gauHint = MarketAnalyticsHelper.DetectSuggestedAssetType("GAU", InvestmentAssetType.Stock);
        Assert.NotNull(gauHint);
        Assert.Equal(InvestmentAssetType.GoldCommodity, gauHint!.SuggestedType);

        var usdHint = MarketAnalyticsHelper.DetectSuggestedAssetType("USD", InvestmentAssetType.Stock);
        Assert.NotNull(usdHint);
        Assert.Equal(InvestmentAssetType.Currency, usdHint!.SuggestedType);

        // Already matching or normal equity ticker produces no suggestion
        Assert.Null(MarketAnalyticsHelper.DetectSuggestedAssetType("BTC", InvestmentAssetType.Crypto));
        Assert.Null(MarketAnalyticsHelper.DetectSuggestedAssetType("THYAO", InvestmentAssetType.Stock));
    }

    [Fact]
    public async Task InvestmentsViewModel_WatchlistAndLoadChartSeries_WorkHeadless()
    {
        var ts1 = new DateTimeOffset(2026, 12, 16, 9, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ts2 = new DateTimeOffset(2026, 12, 16, 9, 45, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var thyao15mJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "TRY",
                    "symbol": "THYAO.IS",
                    "shortName": "TURK HAVA YOLLARI",
                    "regularMarketPrice": 335.0,
                    "chartPreviousClose": 330.0
                  },
                  "timestamp": [{{ts1}}, {{ts2}}],
                  "indicators": {
                    "quote": [{
                      "open": [331.0, 333.0],
                      "high": [334.0, 336.0],
                      "low": [330.5, 332.5],
                      "close": [333.0, 335.0],
                      "volume": [90000, 110000]
                    }]
                  }
                }]
              }
            }
            """;

        var handler = new RouteHttpMessageHandler(req =>
            req.RequestUri!.AbsoluteUri.Contains("THYAO.IS", StringComparison.OrdinalIgnoreCase)
                ? JsonOk(thyao15mJson)
                : new HttpResponseMessage(HttpStatusCode.NotFound));

        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero);

        using var env = new TempDbScope(provider);
        var vm = new InvestmentsViewModel(env.Services);
        vm.Refresh();

        Assert.NotEmpty(vm.WatchlistItems);
        var watchId = vm.AddWatchlistItem(new WatchlistItemInput("ISCTR", "İş Bankası", InvestmentAssetType.Stock, "TRY"));
        Assert.Contains(vm.WatchlistItems, w => w.Id == watchId && w.Symbol == "ISCTR");

        var intraday = await vm.LoadChartSeriesAsync("THYAO", InvestmentAssetType.Stock, "TRY", "1G");
        Assert.NotNull(intraday);
        Assert.True(intraday!.IsIntraday);
        Assert.True(intraday.HasOhlc);
        Assert.Equal(2, intraday.History.Count);
        Assert.Equal(110000m, intraday.History[1].Volume);

        // Pre-seed daily history and query cached 3A series without network
        env.Services.CreateMarketPriceHistoryStore().UpsertSnapshotBatch(
        [
            (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                new MarketPriceQuote("THYAO", "TRY", 335m, "Yahoo", DateTime.UtcNow),
                [
                    new MarketPricePoint(DateTime.Today.AddDays(-10), 310m, 308m, 312m, 307m, 500000m),
                    new MarketPricePoint(DateTime.Today.AddDays(-5), 322m, 319m, 325m, 318m, 620000m),
                    new MarketPricePoint(DateTime.Today, 335m, 331m, 336m, 330m, 710000m)
                ]))
        ]);

        var daily3A = await vm.LoadChartSeriesAsync("THYAO", InvestmentAssetType.Stock, "TRY", "3A");
        Assert.NotNull(daily3A);
        Assert.False(daily3A!.IsIntraday);
        Assert.True(daily3A.HasOhlc);
        Assert.Equal(3, daily3A.History.Count);

        Assert.True(vm.RemoveWatchlistItem(watchId));
        Assert.DoesNotContain(vm.WatchlistItems, w => w.Id == watchId);
    }

    [Fact]
    public void MarketSymbolCatalog_IntegrityAndDefaults_AreCompleteAndUnique()
    {
        foreach (var type in InvestmentAssetTypes.All)
        {
            var items = MarketSymbolCatalog.GetByAssetType(type);
            Assert.NotEmpty(items);
        }

        Assert.True(MarketSymbolCatalog.GetByAssetType(InvestmentAssetType.Stock).Count >= 40);
        Assert.True(MarketSymbolCatalog.GetByAssetType(InvestmentAssetType.Fund).Count >= 20);
        Assert.True(MarketSymbolCatalog.GetByAssetType(InvestmentAssetType.Crypto).Count >= 20);

        var distinctKeys = MarketSymbolCatalog.All
            .Select(e => $"{e.AssetType}:{e.Symbol.ToUpperInvariant()}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(MarketSymbolCatalog.All.Count, distinctKeys.Count);

        var thyao = MarketSymbolCatalog.Find("THYAO", InvestmentAssetType.Stock);
        Assert.NotNull(thyao);
        Assert.Equal("Türk Hava Yolları", thyao!.DisplayName);
        Assert.Equal("TRY", thyao.DefaultCurrency);

        var aft = MarketSymbolCatalog.Find("AFT", InvestmentAssetType.Fund);
        Assert.NotNull(aft);
        Assert.Equal("TRY", aft!.DefaultCurrency);

        var btc = MarketSymbolCatalog.Find("BTC", InvestmentAssetType.Crypto);
        Assert.NotNull(btc);
        Assert.Equal("USD", btc!.DefaultCurrency);

        var gau = MarketSymbolCatalog.Find("GAU", InvestmentAssetType.GoldCommodity);
        Assert.NotNull(gau);
        Assert.Equal("TRY", gau!.DefaultCurrency);

        var ozGold = MarketSymbolCatalog.Find("GC=F", InvestmentAssetType.GoldCommodity);
        Assert.NotNull(ozGold);
        Assert.Equal("USD", ozGold!.DefaultCurrency);

        var usd = MarketSymbolCatalog.Find("USD", InvestmentAssetType.Currency);
        Assert.NotNull(usd);
        Assert.Equal("TRY", usd!.DefaultCurrency);

        Assert.Contains("TRY", MarketSymbolCatalog.SupportedCurrencies);
        Assert.Contains("USD", MarketSymbolCatalog.SupportedCurrencies);
        Assert.Contains("EUR", MarketSymbolCatalog.SupportedCurrencies);
        Assert.Contains("GBP", MarketSymbolCatalog.SupportedCurrencies);
        Assert.Contains("CHF", MarketSymbolCatalog.SupportedCurrencies);
    }

    [Fact]
    public async Task MarketAnalyticsHelper_Ema20_RangeMetrics_AndOunceMetals_ComputeAccurately()
    {
        var start = new DateTime(2026, 1, 1);
        var points = Enumerable.Range(1, 30)
            .Select(i => new MarketPricePoint(start.AddDays(i), i * 10m, i * 10m - 2m, i * 10m + 5m, i * 10m - 5m, 1000m * i))
            .ToList();

        var ema20 = MarketAnalyticsHelper.CalculateExponentialMovingAverage(points, 20);
        Assert.Equal(30, ema20.Count);
        Assert.Null(ema20[0]);
        Assert.Null(ema20[18]);
        // Index 19 seed = SMA of 10..200 = 105
        Assert.Equal(105m, ema20[19]);
        // Index 20: (210 - 105) * (2/21) + 105 = 115
        Assert.Equal(115m, ema20[20]);

        Assert.Null(MarketAnalyticsHelper.CalculateRangeMetrics([]));
        var metrics = MarketAnalyticsHelper.CalculateRangeMetrics(points);
        Assert.NotNull(metrics);
        Assert.Equal(305m, metrics!.PeriodHigh);
        Assert.Equal(5m, metrics.PeriodLow);
        Assert.Equal(10m, metrics.FirstClose);
        Assert.Equal(300m, metrics.LastClose);
        Assert.Equal(2900m, metrics.PeriodChangePercent);

        // Ounce Gold (GC=F) stays in USD without gram conversion
        var ts1 = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ts2 = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ozJson = $$"""
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "USD",
                    "symbol": "GC=F",
                    "regularMarketPrice": 2660.0,
                    "chartPreviousClose": 2640.0
                  },
                  "timestamp": [{{ts1}}, {{ts2}}],
                  "indicators": {
                    "quote": [{
                      "open": [2642.0, 2650.0],
                      "high": [2655.0, 2668.0],
                      "low": [2638.0, 2648.0],
                      "close": [2640.0, 2660.0],
                      "volume": [12000, 14500]
                    }]
                  }
                }]
              }
            }
            """;

        var handler = new RouteHttpMessageHandler(req =>
            req.RequestUri!.AbsoluteUri.Contains("GC=F", StringComparison.OrdinalIgnoreCase)
            || req.RequestUri!.AbsoluteUri.Contains("GC%3DF", StringComparison.OrdinalIgnoreCase)
                ? JsonOk(ozJson)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero);

        var ozSnap = await provider.LookupSymbolAsync("GC=F", InvestmentAssetType.GoldCommodity, "USD", []);
        Assert.NotNull(ozSnap);
        Assert.Equal("USD", ozSnap!.Quote.CurrencyCode);
        Assert.Equal(2660.0m, ozSnap.Quote.Price);
        Assert.Equal("Ons Altın (USD)", ozSnap.Quote.ResolvedName);
        Assert.True(ozSnap.HasOhlc);
    }

    [Fact]
    public async Task MarketDataService_RefreshWatchlistAsync_WithTtlSkipsFreshAndFetchesMissing()
    {
        var requestedUrls = new List<string>();
        var ts1 = new DateTimeOffset(DateTime.UtcNow.AddDays(-2).Date, TimeSpan.Zero).ToUnixTimeSeconds();
        var ts2 = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();

        string BuildYahooJson(string sym, decimal price, decimal prev)
        {
            var p = price.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var pr = prev.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $$"""
            {
              "chart": {
                "result": [{
                  "meta": { "currency": "TRY", "symbol": "{{sym}}", "regularMarketPrice": {{p}}, "chartPreviousClose": {{pr}} },
                  "timestamp": [{{ts1}}, {{ts2}}],
                  "indicators": { "quote": [{ "open": [{{pr}}, {{p}}], "high": [{{p}}, {{p}}], "low": [{{pr}}, {{pr}}], "close": [{{pr}}, {{p}}], "volume": [10000, 12000] }] }
                }]
              }
            }
            """;
        }

        var handler = new RouteHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            requestedUrls.Add(url);
            if (url.Contains("ASELS", StringComparison.OrdinalIgnoreCase))
                return JsonOk(BuildYahooJson("ASELS.IS", 82.40m, 80.00m));
            if (url.Contains("THYAO", StringComparison.OrdinalIgnoreCase))
                return JsonOk(BuildYahooJson("THYAO.IS", 325.00m, 320.00m));
            if (url.Contains("tcmb.gov.tr", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero);
        using var env = new TempDbScope(provider);

        var watchStore = new WatchlistStore(env.Database, 1);
        watchStore.Add(new WatchlistItemInput("THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, "TRY"));
        watchStore.Add(new WatchlistItemInput("ASELS", "Aselsan", InvestmentAssetType.Stock, "TRY"));

        // Pre-seed THYAO within TTL + 2 history points; leave ASELS completely empty
        var histStore = env.Services.CreateMarketPriceHistoryStore();
        histStore.UpsertSnapshotBatch(
        [
            (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                new MarketPriceQuote("THYAO", "TRY", 318.0m, "Yahoo", DateTime.UtcNow, 315.0m, 0.95m, "15 dk gecikmeli", "Türk Hava Yolları"),
                [
                    new MarketPricePoint(DateTime.Today.AddDays(-2), 315.0m, 314m, 316m, 313m, 50000m),
                    new MarketPricePoint(DateTime.Today, 318.0m, 315m, 319m, 314m, 60000m)
                ]))
        ]);

        var vm = new InvestmentsViewModel(env.Services);
        vm.Refresh();
        requestedUrls.Clear();

        // forceRefresh: false should skip fresh THYAO and fetch missing ASELS
        await vm.RefreshWatchlistAsync(CancellationToken.None, forceRefresh: false);

        Assert.DoesNotContain(requestedUrls, u => u.Contains("THYAO", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(requestedUrls, u => u.Contains("ASELS", StringComparison.OrdinalIgnoreCase));

        var aselsMeta = vm.TryGetQuoteMetadata("ASELS", InvestmentAssetType.Stock, "TRY");
        Assert.NotNull(aselsMeta);
        Assert.Equal(82.40m, aselsMeta!.Price);

        // Cache-miss LoadChartSeriesAsync on a brand-new ticker should also immediately update in-memory cache
        var tuprsJson = BuildYahooJson("TUPRS.IS", 168.50m, 165.00m);
        using var tuprsClient = new HttpClient(new RouteHttpMessageHandler(req =>
            req.RequestUri!.AbsoluteUri.Contains("TUPRS", StringComparison.OrdinalIgnoreCase)
                ? JsonOk(tuprsJson)
                : new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var env2 = new TempDbScope(new CompositeMarketDataProvider(tuprsClient, 0, TimeSpan.FromSeconds(5), TimeSpan.Zero));
        var vm2 = new InvestmentsViewModel(env2.Services);
        vm2.Refresh();

        var snap = await vm2.LoadChartSeriesAsync("TUPRS", InvestmentAssetType.Stock, "TRY", "3A");
        Assert.NotNull(snap);
        Assert.NotNull(vm2.TryGetQuoteMetadata("TUPRS", InvestmentAssetType.Stock, "TRY"));
        Assert.Equal(168.50m, vm2.TryGetQuoteMetadata("TUPRS", InvestmentAssetType.Stock, "TRY")!.Price);
        Assert.True(vm2.TryGetSparkline("TUPRS", InvestmentAssetType.Stock, "TRY").Count >= 2);
    }

    private static int ReadUserVersion(FinanceDatabase database)
    {
        using var connection = database.OpenReadOnly();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class TempDbScope : IDisposable
    {
        public string TempDir { get; }
        public FinanceDatabase Database { get; }
        public IFinanceServices Services { get; }

        public TempDbScope(IMarketDataProvider? marketProvider = null)
        {
            TempDir = Path.Combine(Path.GetTempPath(), "pft-prochart-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TempDir);
            var dbPath = Path.Combine(TempDir, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, TempDir, includeInvestments: false);
            Database = FinanceDatabase.ForTest(dbPath, TempDir);
            var wsContext = new WorkspaceContext();
            wsContext.Select(new WorkspaceRecord(1, "Test", WorkspaceType.Personal, DateTime.UtcNow));
            Services = FinanceServiceContainer.CreateForDatabase(Database, wsContext, marketProvider);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(TempDir))
                    Directory.Delete(TempDir, recursive: true);
            }
            catch
            {
                // Ignore transient file lock cleanup
            }
        }
    }

    private sealed class RouteHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}

[Collection(WpfUiTestCollection.Name)]
public sealed class InvestmentEntryModalTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void InvestmentEntryWindow_CatalogSelection_AverageCostSync_And1280x720Fit_WorkCorrectly()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-modal-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var wsCtx = new WorkspaceContext();
            wsCtx.Select(new WorkspaceRecord(1, "Test", WorkspaceType.Personal, DateTime.UtcNow));
            var services = FinanceServiceContainer.CreateForDatabase(db, wsCtx);

            // Pre-seed deterministic THYAO (TRY) & BTC (USD) market histories + quotes
            var histStore = services.CreateMarketPriceHistoryStore();
            var start = new DateTime(2026, 11, 1);
            var thyaoPts = Enumerable.Range(0, 30)
                .Select(i => new MarketPricePoint(start.AddDays(i), 300m + i * 0.6m, 299m + i * 0.6m, 302m + i * 0.6m, 298m + i * 0.6m, 1_500_000m))
                .ToList();
            thyaoPts[^1] = new MarketPricePoint(start.AddDays(29), 318.50m, 316m, 320m, 315m, 1_850_000m);

            var btcPts = Enumerable.Range(0, 30)
                .Select(i => new MarketPricePoint(start.AddDays(i), 82_000m + i * 220m, 81_500m + i * 220m, 83_000m + i * 220m, 81_000m + i * 220m, 45_000m))
                .ToList();
            btcPts[^1] = new MarketPricePoint(start.AddDays(29), 88_500m, 87_900m, 89_100m, 87_400m, 52_000m);

            histStore.UpsertSnapshotBatch(
            [
                (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                    new MarketPriceQuote("THYAO", "TRY", 318.50m, "Yahoo", DateTime.UtcNow, 315m, 1.11m, "15 dk gecikmeli", "Türk Hava Yolları"),
                    thyaoPts,
                    HasOhlc: true)),
                (InvestmentAssetType.Crypto, new MarketAssetSnapshot(
                    new MarketPriceQuote("BTC", "USD", 88_500m, "Binance", DateTime.UtcNow, 86_000m, 2.91m, "Canlı", "Bitcoin"),
                    btcPts,
                    HasOhlc: true))
            ]);

            wpf.Invoke(() =>
            {
                var window = new InvestmentEntryWindow(services: services)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 40,
                    Top = 30
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    var nameBox = Assert.IsType<TextBox>(window.FindName("NameBox"));
                    var currencyBox = Assert.IsType<ComboBox>(window.FindName("CurrencyBox"));
                    var currentPriceBox = Assert.IsType<TextBox>(window.FindName("CurrentPriceBox"));
                    var avgCostBox = Assert.IsType<TextBox>(window.FindName("AverageCostBox"));
                    var qtyBox = Assert.IsType<TextBox>(window.FindName("QuantityBox"));
                    var previewEmptyHint = Assert.IsType<TextBlock>(window.FindName("PreviewEmptyHintText"));
                    var saveBtn = Assert.IsType<Button>(window.FindName("SaveButton"));
                    var cancelBtn = Assert.IsType<Button>(window.FindName("CancelButton"));

                    // 1. Default / explicit THYAO selection + PreviewEmptyHint visible while Quantity is empty
                    window.SelectCatalogSymbol(InvestmentAssetType.Stock, "THYAO");
                    window.UpdateLayout();
                    Assert.Equal("Türk Hava Yolları", nameBox.Text);
                    Assert.Equal("TRY", currencyBox.SelectedItem as string);
                    Assert.Equal("318,5", currentPriceBox.Text);
                    Assert.Equal("318,5", avgCostBox.Text);
                    Assert.Equal(Visibility.Visible, previewEmptyHint.Visibility);

                    // Entering quantity hides PreviewEmptyHint
                    qtyBox.Text = "10";
                    window.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, previewEmptyHint.Visibility);

                    // 2. Switching to BTC (USD) syncs AverageCostBox cleanly with USD price (no stale TRY value leaked)
                    window.SelectCatalogSymbol(InvestmentAssetType.Crypto, "BTC");
                    window.UpdateLayout();
                    Assert.Equal("Bitcoin", nameBox.Text);
                    Assert.Equal("USD", currencyBox.SelectedItem as string);
                    Assert.Equal("88500", currentPriceBox.Text);
                    Assert.Equal("88500", avgCostBox.Text);

                    // 3. Verify 1280x720 responsiveness & footer visibility
                    Assert.True(window.ActualWidth <= 1280d, $"Modal width {window.ActualWidth} exceeds 1280");
                    Assert.True(window.ActualHeight <= 720d, $"Modal height {window.ActualHeight} exceeds 720");
                    Assert.True(saveBtn.IsVisible && saveBtn.ActualWidth > 40d);
                    Assert.True(cancelBtn.IsVisible && cancelBtn.ActualWidth > 40d);

                    var saveRight = saveBtn.TransformToAncestor(window).Transform(new Point(saveBtn.ActualWidth, saveBtn.ActualHeight));
                    Assert.True(saveRight.X <= window.ActualWidth + 1d);
                    Assert.True(saveRight.Y <= window.ActualHeight + 1d);

                    // 4. Verify 3 sub-tabs in InvestmentsView switch cleanly
                    var invView = new InvestmentsView(services);
                    try
                    {
                        var portfolioPanel = Assert.IsType<StackPanel>(invView.FindName("PortfolioTabPanel"));
                        var terminalPanel = Assert.IsType<Grid>(invView.FindName("TerminalTabPanel"));
                        var strategyPanel = Assert.IsType<StackPanel>(invView.FindName("StrategyTabPanel"));

                        Assert.Equal(Visibility.Visible, portfolioPanel.Visibility);
                        invView.SwitchToStrategyTab();
                        Assert.Equal(Visibility.Collapsed, portfolioPanel.Visibility);
                        Assert.Equal(Visibility.Visible, strategyPanel.Visibility);
                        invView.SwitchToTerminalTab("THYAO");
                        Assert.Equal(Visibility.Visible, terminalPanel.Visibility);
                        Assert.Equal(Visibility.Collapsed, strategyPanel.Visibility);
                        invView.SwitchToPortfolioTab();
                        Assert.Equal(Visibility.Visible, portfolioPanel.Visibility);
                    }
                    finally
                    {
                        invView.DetachEvents();
                    }
                }
                finally
                {
                    window.Close();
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
    public void ChartRangeSwitch_RapidSequence_CancelsStaleResponse_AndServesCachedRangeInstantly()
    {
        // 1. Verify MarketChartSeriesCache 90s TTL expiration directly
        var clock = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var cache = new MarketChartSeriesCache(TimeSpan.FromSeconds(90), () => clock);
        var sampleSnap = new MarketAssetSnapshot(
            new MarketPriceQuote("BTC", "USD", 90_000m, "Binance", clock, 88_000m, 2.27m, "Canlı", "Bitcoin"),
            [new MarketPricePoint(clock.AddMinutes(-15), 89_500m, 89_000m, 90_200m, 89_200m, 120m)],
            HasOhlc: true,
            IsIntraday: true);
        cache.Set("BTC", InvestmentAssetType.Crypto, "USD", "1G", sampleSnap);
        Assert.True(cache.TryGet("btc", InvestmentAssetType.Crypto, "usd", "1g", out var hit));
        Assert.Equal(90_000m, hit!.Quote.Price);
        clock = clock.AddSeconds(89);
        Assert.True(cache.TryGet("BTC", InvestmentAssetType.Crypto, "USD", "1G", out _));
        clock = clock.AddSeconds(2); // 91s total -> expired
        Assert.False(cache.TryGet("BTC", InvestmentAssetType.Crypto, "USD", "1G", out _));

        // 2. Verify rapid 1H -> 1A -> 1G race cancellation & 0-call cache hit on WPF STA
        var root = Path.Combine(Path.GetTempPath(), "pft-chart-race", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var wsCtx = new WorkspaceContext();
            wsCtx.Select(new WorkspaceRecord(1, "Test", WorkspaceType.Personal, DateTime.UtcNow));

            var provider = new ControllableMarketDataProvider();
            var services = FinanceServiceContainer.CreateForDatabase(db, wsCtx, provider);

            // Seed cached 1A history for THYAO so 1A resolves immediately from cache without calling provider
            var histStore = services.CreateMarketPriceHistoryStore();
            var start = DateTime.Today.AddDays(-35);
            var pts30 = Enumerable.Range(0, 36)
                .Select(i => new MarketPricePoint(start.AddDays(i), 300m + i, 299m + i, 302m + i, 298m + i, 1_000_000m))
                .ToList();
            pts30[^1] = new MarketPricePoint(DateTime.Today, 335m, 332m, 337m, 331m, 1_500_000m);
            histStore.UpsertSnapshotBatch(
            [
                (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                    new MarketPriceQuote("THYAO", "TRY", 335m, "Yahoo", DateTime.UtcNow, 330m, 1.52m, "15 dk gecikmeli", "Türk Hava Yolları"),
                    pts30,
                    HasOhlc: true))
            ]);

            var firstIntradayStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstIntradayCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstIntradayRelease = new TaskCompletionSource<MarketAssetSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondIntradayRelease = new TaskCompletionSource<MarketAssetSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var intradayCallCount = 0;

            provider.OnIntraday = (symbol, type, currency, ct) =>
            {
                var callNum = Interlocked.Increment(ref intradayCallCount);
                if (callNum == 1)
                {
                    ct.Register(() => firstIntradayCancelled.TrySetResult());
                    firstIntradayStarted.TrySetResult();
                    return firstIntradayRelease.Task;
                }
                return secondIntradayRelease.Task;
            };

            wpf.Invoke(() =>
            {
                var invView = new InvestmentsView(services);
                var chart = Assert.IsType<ProMarketChartControl>(invView.FindName("TerminalProChart"));
                try
                {
                    // Open terminal on THYAO (3A loads from SQLite cache and warms 90s memory cache)
                    invView.SwitchToTerminalTab("THYAO");
                    PumpDispatcher();
                    Assert.Equal("TRY", chart.CurrencyCode);
                    Assert.Equal(335m, chart.LastClosePrice);

                    // Fire slow 1G request #1
                    var slowTask1 = invView.RequestTerminalTimeframeAsync("1G");
                    PumpDispatcher();
                    Assert.True(chart.IsLoading);
                    Assert.True(WaitWithDispatcher(firstIntradayStarted.Task, 3000));

                    // Quickly switch 1H -> 1A (both hit SQLite/memory cache and cancel slow 1G #1)
                    var t1H = invView.RequestTerminalTimeframeAsync("1H");
                    Assert.True(t1H.IsCompleted);
                    Assert.Equal("1H", chart.ActiveRangeKey);
                    Assert.True(WaitWithDispatcher(firstIntradayCancelled.Task, 3000));

                    var t1A = invView.RequestTerminalTimeframeAsync("1A");
                    Assert.True(t1A.IsCompleted);
                    Assert.Equal("1A", chart.ActiveRangeKey);

                    // Now switch back to 1G -> launches fresh request #2
                    var task2 = invView.RequestTerminalTimeframeAsync("1G");
                    PumpDispatcher();

                    // Resolve stale request #1 with bogus price 111m (MUST NOT overwrite current 1G state)
                    var staleSnap = new MarketAssetSnapshot(
                        new MarketPriceQuote("THYAO", "TRY", 111m, "Yahoo", DateTime.UtcNow, 110m, 0.9m, "Canlı", "Türk Hava Yolları"),
                        [
                            new MarketPricePoint(DateTime.Today.AddHours(10), 110m, 109m, 112m, 109m, 500m),
                            new MarketPricePoint(DateTime.Today.AddHours(11), 111m, 110m, 113m, 110m, 600m)
                        ],
                        HasOhlc: true,
                        IsIntraday: true);
                    firstIntradayRelease.TrySetResult(staleSnap);
                    WaitWithDispatcher(slowTask1, 3000);
                    Assert.NotEqual(111m, chart.LastClosePrice);

                    // Resolve fresh request #2 with expected price 349.75m
                    var freshSnap = new MarketAssetSnapshot(
                        new MarketPriceQuote("THYAO", "TRY", 349.75m, "Yahoo", DateTime.UtcNow, 335m, 4.4m, "Canlı", "Türk Hava Yolları"),
                        [
                            new MarketPricePoint(DateTime.Today.AddHours(10), 340m, 339m, 345m, 338m, 120_000m),
                            new MarketPricePoint(DateTime.Today.AddHours(11), 349.75m, 344m, 350m, 343m, 180_000m)
                        ],
                        HasOhlc: true,
                        IsIntraday: true);
                    secondIntradayRelease.TrySetResult(freshSnap);
                    Assert.True(WaitWithDispatcher(task2, 3000));
                    PumpDispatcher();

                    Assert.Equal("1G", chart.ActiveRangeKey);
                    Assert.Equal(349.75m, chart.LastClosePrice);
                    Assert.False(chart.IsLoading);

                    // Returning 1A -> 1G must serve straight from 90s memory cache with 0 extra provider calls
                    var callsBeforeReturn = intradayCallCount;
                    var back1A = invView.RequestTerminalTimeframeAsync("1A");
                    Assert.True(back1A.IsCompleted);
                    Assert.Equal("1A", chart.ActiveRangeKey);
                    Assert.Equal(335m, chart.LastClosePrice);

                    var back1G = invView.RequestTerminalTimeframeAsync("1G");
                    Assert.True(back1G.IsCompleted);
                    Assert.Equal("1G", chart.ActiveRangeKey);
                    Assert.Equal(349.75m, chart.LastClosePrice);
                    Assert.Equal(callsBeforeReturn, intradayCallCount);
                }
                finally
                {
                    invView.DetachEvents();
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
    public void MarketTerminal_LeftPanelPreview_IndicatorSync_WatchlistFilter_And1280Layout_WorkCorrectly()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-terminal-sync", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var wsCtx = new WorkspaceContext();
            wsCtx.Select(new WorkspaceRecord(1, "Test", WorkspaceType.Personal, DateTime.UtcNow));

            var provider = new ControllableMarketDataProvider();
            var ltcPts = Enumerable.Range(0, 60)
                .Select(i => new MarketPricePoint(DateTime.Today.AddDays(-59 + i), 90m + i * 0.35m, 89m + i * 0.35m, 92m + i * 0.35m, 88m + i * 0.35m, 85_000m + i * 500m))
                .ToList();
            ltcPts[^1] = new MarketPricePoint(DateTime.Today, 111m, 110m, 114m, 109.5m, 145_000m);
            ltcPts[^1] = ltcPts[^1] with { ClosePrice = 112.50m };
            provider.OnLookup = (symbol, type, currency, ct) =>
            {
                if (symbol.Equals("LTC", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<MarketAssetSnapshot?>(new MarketAssetSnapshot(
                        new MarketPriceQuote("LTC", "USD", 112.50m, "Binance", DateTime.UtcNow, 108m, 4.17m, "Canlı", "Litecoin"),
                        ltcPts,
                        HasOhlc: true,
                        IsIntraday: false));
                }
                return Task.FromResult<MarketAssetSnapshot?>(null);
            };

            var services = FinanceServiceContainer.CreateForDatabase(db, wsCtx, provider);

            // Seed 60-bar daily OHLCV history for THYAO and GAU so MA20/MA50/EMA20 are populated
            var thyaoPts = Enumerable.Range(0, 60)
                .Select(i => new MarketPricePoint(DateTime.Today.AddDays(-59 + i), 280m + i * 0.6m, 278m + i * 0.6m, 282m + i * 0.6m, 277m + i * 0.6m, 1_500_000m))
                .ToList();
            var gauPts = Enumerable.Range(0, 60)
                .Select(i => new MarketPricePoint(DateTime.Today.AddDays(-59 + i), 2950m + i * 3m, 2940m + i * 3m, 2965m + i * 3m, 2935m + i * 3m, 0m))
                .ToList();

            services.CreateMarketPriceHistoryStore().UpsertSnapshotBatch(
            [
                (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                    new MarketPriceQuote("THYAO", "TRY", thyaoPts[^1].ClosePrice, "Yahoo", DateTime.UtcNow, 312m, 1.1m, "15 dk gecikmeli", "Türk Hava Yolları"),
                    thyaoPts,
                    HasOhlc: true)),
                (InvestmentAssetType.GoldCommodity, new MarketAssetSnapshot(
                    new MarketPriceQuote("GAU", "TRY", gauPts[^1].ClosePrice, "TCMB+Yahoo", DateTime.UtcNow, 3110m, 0.55m, "15 dk gecikmeli", "Gram Altın"),
                    gauPts,
                    HasOhlc: true))
            ]);

            wpf.Invoke(() =>
            {
                var invView = new InvestmentsView(services);
                var host = new Window
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 0,
                    Top = 0,
                    Width = 1280,
                    Height = 720,
                    Content = invView
                };
                try
                {
                    host.Show();
                    host.UpdateLayout();

                    // 1. Verify "+ Yeni Varlık" does not clip at 1280px width
                    var newHoldingBtn = Assert.IsType<Button>(invView.FindName("NewHoldingButton"));
                    var btnRight = newHoldingBtn.TransformToAncestor(host).Transform(new Point(newHoldingBtn.ActualWidth, 0)).X;
                    Assert.True(btnRight <= 1280d, $"NewHoldingButton clipped at 1280px: right={btnRight}");

                    var chart = Assert.IsType<ProMarketChartControl>(invView.FindName("TerminalProChart"));
                    var symbolText = Assert.IsType<TextBlock>(invView.FindName("TerminalSymbolText"));
                    var nameText = Assert.IsType<TextBlock>(invView.FindName("TerminalNameText"));
                    var priceText = Assert.IsType<TextBlock>(invView.FindName("TerminalPriceText"));
                    var watchlistBox = Assert.IsType<ListBox>(invView.FindName("WatchlistBox"));
                    var vm = Assert.IsType<InvestmentsViewModel>(invView.DataContext);

                    // 2. Open terminal on THYAO
                    invView.SwitchToTerminalTab("THYAO");
                    PumpDispatcher();
                    Assert.Equal("THYAO", symbolText.Text);
                    Assert.Equal("TRY", chart.CurrencyCode);
                    Assert.Equal(60, chart.Ma20PointsCount);
                    Assert.Equal(60, chart.Ma50PointsCount);
                    Assert.Equal(60, chart.Ema20PointsCount);
                    Assert.DoesNotContain(vm.WatchlistItems, w => w.Symbol.Equals("LTC", StringComparison.OrdinalIgnoreCase));

                    // 3. Switch left panel AssetType -> Crypto and Symbol -> LTC WITHOUT clicking "+ Ekle"
                    invView.SelectWatchCatalogForTest(InvestmentAssetType.Crypto, "LTC");
                    var previewTask = invView.PreviewWatchCatalogSelectionAsync();
                    Assert.True(WaitWithDispatcher(previewTask, 3000));
                    PumpDispatcher();

                    Assert.Equal("LTC", symbolText.Text);
                    Assert.Contains("Litecoin", nameText.Text, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("112,50", priceText.Text);
                    Assert.Contains("USD", priceText.Text);
                    Assert.Equal("USD", chart.CurrencyCode);
                    Assert.Equal(112.50m, chart.LastClosePrice);
                    Assert.Equal(60, chart.Ma20PointsCount);
                    Assert.Equal(60, chart.Ma50PointsCount);
                    Assert.Equal(60, chart.Ema20PointsCount);
                    // Must NOT prematurely persist LTC to WatchlistItems
                    Assert.DoesNotContain(vm.WatchlistItems, w => w.Symbol.Equals("LTC", StringComparison.OrdinalIgnoreCase));

                    // 4. Verify Crypto filter on İZLENENLER & restore All ("Tümü")
                    Assert.True(watchlistBox.Items.Count > 0);
                    foreach (var item in watchlistBox.Items)
                    {
                        var typeProp = item!.GetType().GetProperty("AssetType");
                        Assert.Equal(InvestmentAssetType.Crypto, typeProp!.GetValue(item));
                    }

                    invView.SetWatchlistTypeFilter(null);
                    PumpDispatcher();
                    Assert.Equal(vm.WatchlistItems.Count, watchlistBox.Items.Count);

                    // 5. Switch from LTC preview to GAU in watchlist -> no stale LTC values remain
                    object? gauRow = null;
                    foreach (var item in watchlistBox.Items)
                    {
                        if (string.Equals(item!.GetType().GetProperty("Symbol")?.GetValue(item) as string, "GAU", StringComparison.OrdinalIgnoreCase))
                        {
                            gauRow = item;
                            break;
                        }
                    }
                    Assert.NotNull(gauRow);
                    watchlistBox.SelectedItem = gauRow;
                    PumpDispatcher();

                    Assert.Equal("GAU", symbolText.Text);
                    Assert.Equal("TRY", chart.CurrencyCode);
                    Assert.Equal(gauPts[^1].ClosePrice, chart.LastClosePrice);
                }
                finally
                {
                    invView.DetachEvents();
                    host.Close();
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
    public void MarketTerminal_MarketBrowser_FullCatalogByCategory_ChartSync_AndFavoriteStarToggle()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-market-browser", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var wsCtx = new WorkspaceContext();
            wsCtx.Select(new WorkspaceRecord(1, "Test", WorkspaceType.Personal, DateTime.UtcNow));

            var provider = new ControllableMarketDataProvider();
            var solPts = Enumerable.Range(0, 30)
                .Select(i => new MarketPricePoint(DateTime.Today.AddDays(-29 + i), 185m + i, 184m + i, 188m + i, 183m + i, 500_000m))
                .ToList();
            solPts[^1] = solPts[^1] with { ClosePrice = 214.25m };
            provider.OnLookup = (symbol, type, currency, ct) =>
            {
                if (symbol.Equals("SOL", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<MarketAssetSnapshot?>(new MarketAssetSnapshot(
                        new MarketPriceQuote("SOL", "USD", 214.25m, "Binance", DateTime.UtcNow, 200m, 7.13m, "Canlı", "Solana"),
                        solPts,
                        HasOhlc: true,
                        IsIntraday: false));
                }
                return Task.FromResult<MarketAssetSnapshot?>(null);
            };

            var services = FinanceServiceContainer.CreateForDatabase(db, wsCtx, provider);

            wpf.Invoke(() =>
            {
                var invView = new InvestmentsView(services);
                var host = new Window
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 0,
                    Top = 0,
                    Width = 1280,
                    Height = 720,
                    Content = invView
                };
                try
                {
                    host.Show();
                    host.UpdateLayout();

                    var newHoldingBtn = Assert.IsType<Button>(invView.FindName("NewHoldingButton"));
                    var btnRight = newHoldingBtn.TransformToAncestor(host).Transform(new Point(newHoldingBtn.ActualWidth, 0)).X;
                    Assert.True(btnRight <= 1280d, $"NewHoldingButton clipped at 1280px: right={btnRight}");

                    var browserPanel = Assert.IsType<Grid>(invView.FindName("MarketBrowserPanel"));
                    var watchlistPanel = Assert.IsType<ScrollViewer>(invView.FindName("MyWatchlistPanel"));
                    var browserList = Assert.IsType<ListBox>(invView.FindName("MarketBrowserList"));
                    var watchlistBox = Assert.IsType<ListBox>(invView.FindName("WatchlistBox"));
                    var searchBox = Assert.IsType<TextBox>(invView.FindName("TerminalSearchBox"));
                    var clearBtn = Assert.IsType<Button>(invView.FindName("ClearTerminalSearchButton"));
                    var symbolText = Assert.IsType<TextBlock>(invView.FindName("TerminalSymbolText"));
                    var chart = Assert.IsType<ProMarketChartControl>(invView.FindName("TerminalProChart"));
                    var vm = Assert.IsType<InvestmentsViewModel>(invView.DataContext);

                    invView.SwitchToTerminalTab("THYAO");
                    PumpDispatcher();

                    // 1. Default mode is "Piyasa" with virtualized full catalog
                    Assert.Equal(Visibility.Visible, browserPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, watchlistPanel.Visibility);
                    Assert.True(VirtualizingPanel.GetIsVirtualizing(browserList));
                    Assert.Equal(MarketSymbolCatalog.All.Count, browserList.Items.Count);
                    Assert.True(browserList.Items.Count >= 190);

                    // 2. Verify full catalog counts across all 7 categories
                    invView.SetMarketCategoryFilter(MarketCatalogCategory.CurrencyAndPair);
                    Assert.True(browserList.Items.Count >= 15, $"Expected Currency >= 15, got {browserList.Items.Count}");

                    invView.SetMarketCategoryFilter(MarketCatalogCategory.GoldAndCommodity);
                    Assert.True(browserList.Items.Count >= 12, $"Expected Gold >= 12, got {browserList.Items.Count}");

                    invView.SetMarketCategoryFilter(MarketCatalogCategory.BistStock);
                    Assert.True(browserList.Items.Count >= 45, $"Expected BIST >= 45, got {browserList.Items.Count}");

                    invView.SetMarketCategoryFilter(MarketCatalogCategory.UsStockAndEtf);
                    Assert.True(browserList.Items.Count >= 35, $"Expected US >= 35, got {browserList.Items.Count}");

                    invView.SetMarketCategoryFilter(MarketCatalogCategory.TefasFund);
                    Assert.True(browserList.Items.Count >= 30, $"Expected Fund >= 30, got {browserList.Items.Count}");

                    invView.SetMarketCategoryFilter(MarketCatalogCategory.GlobalIndex);
                    Assert.True(browserList.Items.Count >= 9, $"Expected Index >= 9, got {browserList.Items.Count}");

                    invView.SetMarketCategoryFilter(MarketCatalogCategory.Crypto);
                    Assert.True(browserList.Items.Count >= 40, $"Expected Crypto >= 40, got {browserList.Items.Count}");

                    // 3. Clicking SOL row updates right chart without persisting to Watchlist
                    Assert.DoesNotContain(vm.WatchlistItems, w => w.Symbol.Equals("SOL", StringComparison.OrdinalIgnoreCase));
                    object? solRow = null;
                    foreach (var item in browserList.Items)
                    {
                        if (string.Equals(item!.GetType().GetProperty("Symbol")?.GetValue(item) as string, "SOL", StringComparison.OrdinalIgnoreCase))
                        {
                            solRow = item;
                            break;
                        }
                    }
                    Assert.NotNull(solRow);
                    browserList.SelectedItem = solRow;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (chart.LastClosePrice != 214.25m && sw.ElapsedMilliseconds < 3000)
                    {
                        PumpDispatcher();
                        Thread.Sleep(10);
                    }
                    Assert.Equal("SOL", symbolText.Text);
                    Assert.Equal("USD", chart.CurrencyCode);
                    Assert.Equal(214.25m, chart.LastClosePrice);
                    Assert.DoesNotContain(vm.WatchlistItems, w => w.Symbol.Equals("SOL", StringComparison.OrdinalIgnoreCase));

                    // 4. Star add/remove toggles "Takip Listem" cleanly
                    var added = invView.ToggleWatchlistStarForSymbol("SOL", "Solana", InvestmentAssetType.Crypto, "USD");
                    Assert.True(added);
                    Assert.Contains(vm.WatchlistItems, w => w.Symbol.Equals("SOL", StringComparison.OrdinalIgnoreCase));

                    invView.SwitchTerminalSidebarMode(showWatchlist: true);
                    PumpDispatcher();
                    Assert.Equal(Visibility.Collapsed, browserPanel.Visibility);
                    Assert.Equal(Visibility.Visible, watchlistPanel.Visibility);
                    Assert.Contains(watchlistBox.Items.Cast<object>(), item =>
                        string.Equals(item.GetType().GetProperty("Symbol")?.GetValue(item) as string, "SOL", StringComparison.OrdinalIgnoreCase));

                    var removed = invView.ToggleWatchlistStarForSymbol("SOL", "Solana", InvestmentAssetType.Crypto, "USD");
                    Assert.False(removed);
                    Assert.DoesNotContain(vm.WatchlistItems, w => w.Symbol.Equals("SOL", StringComparison.OrdinalIgnoreCase));

                    // 5. Search filters unified list & clear "×" button restores selected category
                    searchBox.Text = "EUR";
                    PumpDispatcher();
                    Assert.Equal(Visibility.Visible, clearBtn.Visibility);
                    Assert.Equal(Visibility.Visible, browserPanel.Visibility);
                    Assert.Contains(browserList.Items.Cast<object>(), item =>
                        string.Equals(item.GetType().GetProperty("Symbol")?.GetValue(item) as string, "EUR", StringComparison.OrdinalIgnoreCase));

                    clearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, clearBtn));
                    PumpDispatcher();
                    Assert.Equal(string.Empty, searchBox.Text);
                    Assert.Equal(Visibility.Collapsed, clearBtn.Visibility);
                    Assert.Equal(Visibility.Visible, watchlistPanel.Visibility);
                }
                finally
                {
                    invView.DetachEvents();
                    host.Close();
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
    public void MarketTerminal_SymbolSwitch_ResetsStatsStrip_AndWatchlistUnstarPersistsEvenWhenEmpty()
    {
        var root = Path.Combine(Path.GetTempPath(), "pft-stats-unstar", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var wsCtx = new WorkspaceContext();
            wsCtx.Select(new WorkspaceRecord(1, "Test", WorkspaceType.Personal, DateTime.UtcNow));

            var provider = new ControllableMarketDataProvider();
            provider.OnLookup = (_, _, _, _) => Task.FromResult<MarketAssetSnapshot?>(null);
            var services = FinanceServiceContainer.CreateForDatabase(db, wsCtx, provider);

            // Seed THYAO rich OHLCV history so 52W / Volume / PrevClose are populated
            var thyaoPts = Enumerable.Range(0, 60)
                .Select(i => new MarketPricePoint(DateTime.Today.AddDays(-59 + i), 280m + i, 275m + i, 290m + i, 270m + i, 23_930_000m))
                .ToList();
            services.CreateMarketPriceHistoryStore().UpsertSnapshotBatch(
            [
                (InvestmentAssetType.Stock, new MarketAssetSnapshot(
                    new MarketPriceQuote("THYAO", "TRY", thyaoPts[^1].ClosePrice, "Yahoo", DateTime.UtcNow, 332.75m, 1.9m, "15 dk gecikmeli", "Türk Hava Yolları"),
                    thyaoPts,
                    HasOhlc: true))
            ]);

            wpf.Invoke(() =>
            {
                var invView = new InvestmentsView(services);
                var host = new Window
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 0,
                    Top = 0,
                    Width = 1280,
                    Height = 720,
                    Content = invView
                };
                try
                {
                    host.Show();
                    host.UpdateLayout();

                    var low52 = Assert.IsType<TextBlock>(invView.FindName("Terminal52WLowText"));
                    var high52 = Assert.IsType<TextBlock>(invView.FindName("Terminal52WHighText"));
                    var prog52 = Assert.IsType<ProgressBar>(invView.FindName("Terminal52WProgress"));
                    var volText = Assert.IsType<TextBlock>(invView.FindName("TerminalStatVolumeText"));
                    var prevCloseText = Assert.IsType<TextBlock>(invView.FindName("TerminalStatPrevCloseText"));
                    var mcapText = Assert.IsType<TextBlock>(invView.FindName("TerminalStatMarketCapText"));
                    var browserList = Assert.IsType<ListBox>(invView.FindName("MarketBrowserList"));
                    var watchlistBox = Assert.IsType<ListBox>(invView.FindName("WatchlistBox"));
                    var vm = Assert.IsType<InvestmentsViewModel>(invView.DataContext);

                    // 1. Open THYAO -> stats strip must be populated
                    invView.SwitchToTerminalTab("THYAO");
                    PumpDispatcher();
                    Assert.NotEqual("—", low52.Text);
                    Assert.NotEqual("—", high52.Text);
                    Assert.NotEqual("—", volText.Text);
                    Assert.NotEqual("—", prevCloseText.Text);

                    // 2. Switch to AFA (no cached/live data) -> stats strip MUST immediately clear to "—" and 0
                    invView.SetMarketCategoryFilter(MarketCatalogCategory.TefasFund);
                    PumpDispatcher();
                    var afaRow = browserList.Items.Cast<object>()
                        .First(i => string.Equals(i.GetType().GetProperty("Symbol")?.GetValue(i) as string, "AFA", StringComparison.OrdinalIgnoreCase));
                    browserList.SelectedItem = afaRow;
                    PumpDispatcher();
                    Thread.Sleep(50);
                    PumpDispatcher();

                    Assert.Equal("—", low52.Text);
                    Assert.Equal("—", high52.Text);
                    Assert.Equal(0d, prog52.Value);
                    Assert.Equal("—", volText.Text);
                    Assert.Equal("—", prevCloseText.Text);
                    Assert.Equal("—", mcapText.Text);

                    // 3. Unstar items in "Takip Listem" via real Button.ClickEvent until empty -> MUST NOT resurrect on Refresh()
                    invView.SetMarketCategoryFilter(null);
                    invView.SwitchTerminalSidebarMode(showWatchlist: true);
                    PumpDispatcher();
                    host.UpdateLayout();

                    var initialCount = vm.WatchlistItems.Count;
                    Assert.True(initialCount > 0);

                    while (vm.WatchlistItems.Count > 0)
                    {
                        PumpDispatcher();
                        host.UpdateLayout();
                        var container = watchlistBox.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
                        Assert.NotNull(container);
                        var starBtn = FindVisualChild<Button>(container!);
                        Assert.NotNull(starBtn);
                        starBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, starBtn));
                    }

                    Assert.Empty(vm.WatchlistItems);
                    vm.Refresh();
                    Assert.Empty(vm.WatchlistItems);
                }
                finally
                {
                    invView.DetachEvents();
                    host.Close();
                }
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private static void PumpDispatcher()
    {
        Application.Current.Dispatcher.Invoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => { }));
    }

    private static bool WaitWithDispatcher(Task task, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && sw.ElapsedMilliseconds < timeoutMs)
        {
            PumpDispatcher();
            Thread.Sleep(10);
        }
        PumpDispatcher();
        return task.IsCompleted;
    }

    private sealed class ControllableMarketDataProvider : IMarketDataProvider
    {
        public Func<string, InvestmentAssetType, string, CancellationToken, Task<MarketAssetSnapshot?>>? OnIntraday { get; set; }
        public Func<string, InvestmentAssetType, string, CancellationToken, Task<MarketAssetSnapshot?>>? OnLookup { get; set; }

        public Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
            IReadOnlyCollection<string> currencies,
            string targetCurrency = "TRY",
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ExchangeRateQuote>>([]);

        public Task<MarketPriceQuote?> FetchAssetPriceAsync(
            InvestmentHolding holding,
            IReadOnlyList<ExchangeRateQuote> knownRates,
            CancellationToken cancellationToken = default)
            => Task.FromResult<MarketPriceQuote?>(null);

        public Task<MarketAssetSnapshot?> LookupSymbolAsync(
            string symbol,
            InvestmentAssetType assetType,
            string currencyCode,
            IReadOnlyList<ExchangeRateQuote> knownRates,
            CancellationToken cancellationToken = default)
            => OnLookup is not null
                ? OnLookup(symbol, assetType, currencyCode, cancellationToken)
                : Task.FromResult<MarketAssetSnapshot?>(null);

        public Task<MarketAssetSnapshot?> FetchIntradaySnapshotAsync(
            string symbol,
            InvestmentAssetType assetType,
            string currencyCode,
            IReadOnlyList<ExchangeRateQuote> knownRates,
            CancellationToken cancellationToken = default)
            => OnIntraday is not null
                ? OnIntraday(symbol, assetType, currencyCode, cancellationToken)
                : Task.FromResult<MarketAssetSnapshot?>(null);
    }
}
