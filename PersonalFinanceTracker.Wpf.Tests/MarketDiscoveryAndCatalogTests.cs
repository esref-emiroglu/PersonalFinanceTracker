using System.Net;
using System.Net.Http;
using System.Text;
using PersonalFinanceTracker.Core;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class MarketDiscoveryAndCatalogTests
{
    [Fact]
    public void MarketSymbolCatalog_Has150PlusUniqueEntries_AndAll7CategoriesComplete()
    {
        Assert.True(MarketSymbolCatalog.All.Count >= 150, $"Expected >= 150 catalog entries, got {MarketSymbolCatalog.All.Count}");

        var distinctKeys = MarketSymbolCatalog.All
            .Select(e => $"{e.AssetType}:{e.Symbol.ToUpperInvariant()}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(MarketSymbolCatalog.All.Count, distinctKeys.Count);

        Assert.True(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.BistStock).Count >= 45);
        Assert.True(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.UsStockAndEtf).Count >= 35);
        Assert.True(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.Crypto).Count >= 40);
        Assert.True(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.TefasFund).Count >= 30);
        Assert.True(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.GoldAndCommodity).Count >= 12);
        Assert.True(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.CurrencyAndPair).Count >= 15);
        Assert.True(MarketSymbolCatalog.GetByCategory(MarketCatalogCategory.GlobalIndex).Count >= 9);

        // Search checks across symbols, TR/EN names, and keywords
        Assert.Contains(MarketSymbolCatalog.Search("ASTOR"), e => e.Symbol == "ASTOR");
        Assert.Contains(MarketSymbolCatalog.Search("SUI"), e => e.Symbol == "SUI");
        Assert.Contains(MarketSymbolCatalog.Search("VOO"), e => e.Symbol == "VOO");
        Assert.Contains(MarketSymbolCatalog.Search("TCD"), e => e.Symbol == "TCD");
        Assert.Contains(MarketSymbolCatalog.Search("çeyrek"), e => e.Symbol == "CEYREK_ALTIN");
        Assert.Contains(MarketSymbolCatalog.Search("sp500"), e => e.Symbol == "^GSPC");
        Assert.True(MarketSymbolCatalog.IsIndexSymbol("XU100.IS"));
        Assert.True(MarketSymbolCatalog.IsIndexSymbol("^GSPC"));
        Assert.False(MarketSymbolCatalog.IsIndexSymbol("THYAO"));
    }

    [Fact]
    public async Task MarketDiscoveryService_MergesDeduplicatesLocalYahooBinanceTefas_AndFallsBackOffline()
    {
        var yahooSearchJson = """
            {
              "quotes": [
                { "symbol": "THYAO.IS", "shortname": "TURK HAVA YOLLARI", "quoteType": "EQUITY", "exchange": "IST" },
                { "symbol": "PLTR", "shortname": "Palantir Tech", "quoteType": "EQUITY", "exchange": "NMS" },
                { "symbol": "XYZTEST", "shortname": "Example Global Corp", "quoteType": "EQUITY", "exchange": "NMS" }
              ]
            }
            """;
        var binance24hJson = """
            [
              { "symbol": "BTCUSDT", "lastPrice": "94500.00", "prevClosePrice": "92000.00", "highPrice": "95100.00", "lowPrice": "91800.00", "priceChangePercent": "2.72", "quoteVolume": "2500000000" },
              { "symbol": "XYZUSDT", "lastPrice": "1.25", "prevClosePrice": "1.10", "highPrice": "1.30", "lowPrice": "1.08", "priceChangePercent": "13.64", "quoteVolume": "18000000" }
            ]
            """;

        using var onlineClient = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("/v1/finance/search", StringComparison.OrdinalIgnoreCase))
                return JsonOk(yahooSearchJson);
            if (url.Contains("/api/v3/ticker/24hr", StringComparison.OrdinalIgnoreCase))
                return JsonOk(binance24hJson);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var discovery = new MarketDiscoveryService(new DummyMarketProvider(), onlineClient);

        // Query "XYZ" should merge Binance XYZUSDT + Yahoo XYZTEST + 3-letter TEFAS candidate XYZ without duplicates
        var xyzResults = await discovery.SearchAsync("XYZ");
        Assert.Contains(xyzResults, r => r.Symbol == "XYZ" && r.AssetType == InvestmentAssetType.Crypto && r.SourceBadge == "Binance" && r.LivePrice == 1.25m);
        Assert.Contains(xyzResults, r => r.Symbol == "XYZTEST" && r.AssetType == InvestmentAssetType.Stock && r.SourceBadge == "Yahoo");
        Assert.Contains(xyzResults, r => r.Symbol == "XYZ" && r.AssetType == InvestmentAssetType.Fund && r.SourceBadge == "TEFAS");

        // Query "THYAO" should NOT duplicate local catalog + Yahoo THYAO.IS
        var thyaoResults = await discovery.SearchAsync("THYAO");
        Assert.Equal(1, thyaoResults.Count(r => r.Symbol == "THYAO" && r.AssetType == InvestmentAssetType.Stock));

        // Offline / failing HTTP client must NOT throw and still return 0ms local matches
        using var offlineClient = new HttpClient(new StubHandler(_ => throw new HttpRequestException("No internet")));
        var offlineDiscovery = new MarketDiscoveryService(new DummyMarketProvider(), offlineClient);
        var offlineMatches = await offlineDiscovery.SearchAsync("ASELS");
        Assert.Contains(offlineMatches, r => r.Symbol == "ASELS" && r.SourceBadge == "Katalog");
    }

    [Fact]
    public async Task MarketDiscoveryService_CryptoTopMovers_FiltersLowVolume_SortsAndCaches120Seconds()
    {
        var clock = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var httpCalls = 0;

        var binanceJson = """
            [
              { "symbol": "BTCUSDT", "lastPrice": "95000.00", "prevClosePrice": "92000.00", "highPrice": "96000.00", "lowPrice": "91500.00", "priceChangePercent": "3.26", "quoteVolume": "3200000000" },
              { "symbol": "SOLUSDT", "lastPrice": "210.00", "prevClosePrice": "185.00", "highPrice": "215.00", "lowPrice": "182.00", "priceChangePercent": "13.51", "quoteVolume": "850000000" },
              { "symbol": "SUIUSDT", "lastPrice": "4.20", "prevClosePrice": "4.80", "highPrice": "4.90", "lowPrice": "4.10", "priceChangePercent": "-12.50", "quoteVolume": "420000000" },
              { "symbol": "ETHUSDT", "lastPrice": "3450.00", "prevClosePrice": "3550.00", "highPrice": "3590.00", "lowPrice": "3420.00", "priceChangePercent": "-2.82", "quoteVolume": "1900000000" },
              { "symbol": "JUNKUSDT", "lastPrice": "0.005", "prevClosePrice": "0.002", "highPrice": "0.006", "lowPrice": "0.002", "priceChangePercent": "150.00", "quoteVolume": "250000" },
              { "symbol": "USDCUSDT", "lastPrice": "1.00", "prevClosePrice": "1.00", "highPrice": "1.00", "lowPrice": "1.00", "priceChangePercent": "0.01", "quoteVolume": "5000000000" },
              { "symbol": "BTCUPUSDT", "lastPrice": "22.00", "prevClosePrice": "15.00", "highPrice": "23.00", "lowPrice": "14.50", "priceChangePercent": "46.67", "quoteVolume": "90000000" }
            ]
            """;

        using var client = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("/api/v3/ticker/24hr", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref httpCalls);
                return JsonOk(binanceJson);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var discovery = new MarketDiscoveryService(new DummyMarketProvider(), client, () => clock);

        var first = await discovery.GetCryptoTopMoversAsync(count: 3);
        Assert.Equal(1, httpCalls);
        Assert.False(first.FromCache);

        // Low-volume junk, stablecoin USDC, and leveraged BTCUP must be excluded
        Assert.DoesNotContain(first.Gainers, x => x.Symbol is "JUNK" or "USDC" or "BTCUP");
        Assert.DoesNotContain(first.VolumeLeaders, x => x.Symbol == "USDC");

        Assert.Equal("SOL", first.Gainers[0].Symbol);
        Assert.Equal("SUI", first.Losers[0].Symbol);
        Assert.Equal("BTC", first.VolumeLeaders[0].Symbol);
        Assert.Equal("ETH", first.VolumeLeaders[1].Symbol);

        // Repeat call at +60s must use 120s cache (0 extra HTTP calls)
        clock = clock.AddSeconds(60);
        var second = await discovery.GetCryptoTopMoversAsync(count: 3);
        Assert.Equal(1, httpCalls);
        Assert.True(second.FromCache);

        // After 121s total, cache expires and re-fetches
        clock = clock.AddSeconds(61);
        var third = await discovery.GetCryptoTopMoversAsync(count: 3);
        Assert.Equal(2, httpCalls);
        Assert.False(third.FromCache);
    }

    [Fact]
    public async Task MarketDiscoveryService_AssetMetadata52WeekRange_GoldCoin_AndFrankfurterEcbFallback_WorkAccurately()
    {
        var fixedNow = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var yahooMetaJson = """
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "USD",
                    "symbol": "AAPL",
                    "regularMarketPrice": 225.00,
                    "regularMarketPreviousClose": 220.00,
                    "regularMarketDayHigh": 227.50,
                    "regularMarketDayLow": 219.00,
                    "fiftyTwoWeekHigh": 250.00,
                    "fiftyTwoWeekLow": 150.00,
                    "regularMarketVolume": 48500000,
                    "marketCap": 3400000000000
                  }
                }]
              }
            }
            """;

        var ozGoldJson = """
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "USD",
                    "symbol": "GC=F",
                    "regularMarketPrice": 2650.00,
                    "regularMarketPreviousClose": 2630.00
                  },
                  "timestamp": [1766016000, 1766102400],
                  "indicators": {
                    "quote": [{
                      "open": [2630.0, 2640.0],
                      "high": [2645.0, 2660.0],
                      "low": [2620.0, 2635.0],
                      "close": [2630.0, 2650.0],
                      "volume": [1000, 1200]
                    }]
                  }
                }]
              }
            }
            """;

        var frankfurterJson = """
            {
              "amount": 1.0,
              "base": "TRY",
              "date": "2026-12-19",
              "rates": { "USD": 0.0285714, "EUR": 0.0263158 }
            }
            """;

        using var client = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("/AAPL?", StringComparison.OrdinalIgnoreCase))
                return JsonOk(yahooMetaJson);
            if (url.Contains("GC=F", StringComparison.OrdinalIgnoreCase) || url.Contains("GC%3DF", StringComparison.OrdinalIgnoreCase))
                return JsonOk(ozGoldJson);
            if (url.Contains("frankfurter.app", StringComparison.OrdinalIgnoreCase))
                return JsonOk(frankfurterJson);
            // Force TCMB & Yahoo FX to fail so Frankfurter ECB fallback runs
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        // 1. 52W Range & MarketCap from Yahoo meta
        var discovery = new MarketDiscoveryService(new DummyMarketProvider(), client, () => fixedNow);
        var aaplMeta = await discovery.GetAssetSnapshotMetadataAsync("AAPL", InvestmentAssetType.Stock, "USD");
        Assert.Equal(250m, aaplMeta.FiftyTwoWeekHigh);
        Assert.Equal(150m, aaplMeta.FiftyTwoWeekLow);
        Assert.Equal(75d, aaplMeta.FiftyTwoWeekPositionPercent);
        Assert.Equal(48_500_000m, aaplMeta.Volume);
        Assert.Equal(3_400_000_000_000m, aaplMeta.MarketCap);

        // 2. Fallback 52W calculation strictly from OHLCV history when offline
        using var offlineClient = new HttpClient(new StubHandler(_ => throw new HttpRequestException("Offline")));
        var offlineDiscovery = new MarketDiscoveryService(new DummyMarketProvider(), offlineClient, () => fixedNow);
        var fallbackHist = new List<MarketPricePoint>
        {
            new(fixedNow.AddDays(-10), 100m, 99m, 102m, 80m, 1000m),
            new(fixedNow.AddDays(-1), 130m, 125m, 180m, 120m, 2500m)
        };
        var histMeta = await offlineDiscovery.GetAssetSnapshotMetadataAsync("LOCAL", InvestmentAssetType.Stock, "TRY", fallbackHist);
        Assert.Equal(180m, histMeta.FiftyTwoWeekHigh);
        Assert.Equal(80m, histMeta.FiftyTwoWeekLow);
        Assert.Equal(50d, histMeta.FiftyTwoWeekPositionPercent); // (130-80)/(180-80) = 50%

        // 3. Frankfurter ECB fallback + Turkish Çeyrek Altın derivation (1.6065x Gram Altın)
        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);
        var fxRates = await provider.FetchExchangeRatesAsync(["USD", "EUR"], "TRY");
        Assert.Equal(2, fxRates.Count);
        Assert.All(fxRates, r => Assert.Equal("Frankfurter", r.Source));
        var usdTry = fxRates.First(r => r.BaseCurrency == "USD").Rate;
        Assert.InRange(usdTry, 34.9m, 35.1m);

        var ceyrekSnap = await provider.LookupSymbolAsync("CEYREK_ALTIN", InvestmentAssetType.GoldCommodity, "TRY", fxRates);
        Assert.NotNull(ceyrekSnap);
        Assert.Equal("Çeyrek Altın", ceyrekSnap!.Quote.ResolvedName);
        var expectedCeyrek = ((2650m * usdTry) / TcmbAndMetalsProvider.GramsPerTroyOunce) * 1.6065m;
        Assert.InRange(ceyrekSnap.Quote.Price, expectedCeyrek - 1m, expectedCeyrek + 1m);
    }

    [Fact]
    public async Task MarketDiscoveryService_CategoryQuickQuotes_ReusesBinanceCache_AndDerivesGoldAndFx()
    {
        var fixedNow = new DateTime(2026, 12, 19, 14, 0, 0, DateTimeKind.Utc);
        var binanceCalls = 0;

        var binanceJson = """
            [
              { "symbol": "BTCUSDT", "lastPrice": "96200.00", "prevClosePrice": "94000.00", "highPrice": "96800.00", "lowPrice": "93500.00", "priceChangePercent": "2.34", "quoteVolume": "3500000000" },
              { "symbol": "ETHUSDT", "lastPrice": "3520.00", "prevClosePrice": "3600.00", "highPrice": "3650.00", "lowPrice": "3480.00", "priceChangePercent": "-2.22", "quoteVolume": "1800000000" },
              { "symbol": "SOLUSDT", "lastPrice": "215.50", "prevClosePrice": "200.00", "highPrice": "218.00", "lowPrice": "198.00", "priceChangePercent": "7.75", "quoteVolume": "900000000" }
            ]
            """;

        var frankfurterJson = """
            {
              "amount": 1.0,
              "base": "TRY",
              "date": "2026-12-19",
              "rates": { "USD": 0.0285714, "EUR": 0.0263158, "GBP": 0.0222222 }
            }
            """;

        var ozGoldJson = """
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "USD",
                    "symbol": "GC=F",
                    "regularMarketPrice": 2650.00,
                    "regularMarketPreviousClose": 2625.00
                  },
                  "timestamp": [1766016000, 1766102400],
                  "indicators": {
                    "quote": [{
                      "open": [2625.0, 2630.0],
                      "high": [2640.0, 2660.0],
                      "low": [2610.0, 2628.0],
                      "close": [2625.0, 2650.0],
                      "volume": [1000, 1200]
                    }]
                  }
                }]
              }
            }
            """;

        using var client = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("/api/v3/ticker/24hr", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref binanceCalls);
                return JsonOk(binanceJson);
            }
            if (url.Contains("frankfurter.app", StringComparison.OrdinalIgnoreCase))
                return JsonOk(frankfurterJson);
            if (url.Contains("GC=F", StringComparison.OrdinalIgnoreCase) || url.Contains("GC%3DF", StringComparison.OrdinalIgnoreCase))
                return JsonOk(ozGoldJson);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);
        var discovery = new MarketDiscoveryService(provider, client, () => fixedNow);

        // 1. Warm Binance cache via Top Movers, then Crypto quick quotes must make 0 extra HTTP calls
        await discovery.GetCryptoTopMoversAsync(count: 3);
        Assert.Equal(1, binanceCalls);

        var cryptoQuotes = await discovery.GetCategoryQuickQuotesAsync(MarketCatalogCategory.Crypto);
        Assert.Equal(1, binanceCalls);
        Assert.Equal(96200m, cryptoQuotes[MarketPriceHistoryStore.BuildAssetKey("BTC", InvestmentAssetType.Crypto, "USD")].Price);
        Assert.Equal(2.34m, cryptoQuotes[MarketPriceHistoryStore.BuildAssetKey("BTC", InvestmentAssetType.Crypto, "USD")].DailyChangePercent);
        Assert.Equal(215.50m, cryptoQuotes[MarketPriceHistoryStore.BuildAssetKey("SOL", InvestmentAssetType.Crypto, "USD")].Price);

        // 2. CurrencyAndPair quick quotes resolve FX rates via Frankfurter fallback
        var fxQuotes = await discovery.GetCategoryQuickQuotesAsync(MarketCatalogCategory.CurrencyAndPair);
        Assert.InRange(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("USD", InvestmentAssetType.Currency, "TRY")].Price, 34.9m, 35.1m);
        Assert.InRange(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("EUR", InvestmentAssetType.Currency, "TRY")].Price, 37.9m, 38.1m);
        Assert.InRange(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("GBP", InvestmentAssetType.Currency, "TRY")].Price, 44.9m, 45.1m);

        // 3. GoldAndCommodity derives GAU & Turkish gold coins from GC=F + USD/TRY with 0 extra HTTP calls per coin
        var goldQuotes = await discovery.GetCategoryQuickQuotesAsync(MarketCatalogCategory.GoldAndCommodity);
        var gauKey = MarketPriceHistoryStore.BuildAssetKey("GAU", InvestmentAssetType.GoldCommodity, "TRY");
        Assert.True(goldQuotes.ContainsKey(gauKey));
        var gramPrice = goldQuotes[gauKey].Price;
        Assert.True(gramPrice > 2500m);
        Assert.InRange(goldQuotes[MarketPriceHistoryStore.BuildAssetKey("CEYREK_ALTIN", InvestmentAssetType.GoldCommodity, "TRY")].Price, gramPrice * 1.60m, gramPrice * 1.62m);
        Assert.InRange(goldQuotes[MarketPriceHistoryStore.BuildAssetKey("YARIM_ALTIN", InvestmentAssetType.GoldCommodity, "TRY")].Price, gramPrice * 3.20m, gramPrice * 3.23m);
        Assert.InRange(goldQuotes[MarketPriceHistoryStore.BuildAssetKey("TAM_ALTIN", InvestmentAssetType.GoldCommodity, "TRY")].Price, gramPrice * 6.40m, gramPrice * 6.45m);
        Assert.InRange(goldQuotes[MarketPriceHistoryStore.BuildAssetKey("CUMHURIYET_ALTINI", InvestmentAssetType.GoldCommodity, "TRY")].Price, gramPrice * 6.59m, gramPrice * 6.64m);
    }

    [Fact]
    public async Task MarketDiscoveryService_FrankfurterRange_ComputesDailyChangePercent_ForAllEcbCurrencies_AndGoldCoins()
    {
        var fixedNow = new DateTime(2026, 12, 19, 14, 0, 0, DateTimeKind.Utc);
        var rangeCalls = 0;

        // EUR-based 2-business-day Frankfurter range:
        // Day 1: EUR/TRY = 38.00, EUR/USD = 1.08, EUR/GBP = 0.85, EUR/CHF = 0.95, EUR/JPY = 165.00, EUR/CAD = 1.50, EUR/AUD = 1.65
        // Day 2: EUR/TRY = 38.38 (+1.00%), EUR/USD = 1.10 (USD/TRY falls), EUR/GBP = 0.84 (GBP/TRY rises), EUR/CHF = 0.95 (CHF/TRY +1.00%), EUR/JPY = 166.65 (JPY/TRY 0.00%), EUR/CAD = 1.48, EUR/AUD = 1.68
        var rangeJson = """
            {
              "amount": 1.0,
              "base": "EUR",
              "start_date": "2026-12-09",
              "end_date": "2026-12-19",
              "rates": {
                "2026-12-18": { "TRY": 38.00, "USD": 1.08, "GBP": 0.85, "CHF": 0.95, "JPY": 165.00, "CAD": 1.50, "AUD": 1.65 },
                "2026-12-19": { "TRY": 38.38, "USD": 1.10, "GBP": 0.84, "CHF": 0.95, "JPY": 166.65, "CAD": 1.48, "AUD": 1.68 }
              }
            }
            """;

        var sarYahooJson = """
            {
              "chart": {
                "result": [{
                  "meta": {
                    "currency": "TRY",
                    "symbol": "SARTRY=X",
                    "regularMarketPrice": 9.35,
                    "regularMarketPreviousClose": 9.25
                  },
                  "timestamp": [1766016000, 1766102400],
                  "indicators": { "quote": [{ "open": [9.25, 9.30], "high": [9.32, 9.38], "low": [9.20, 9.28], "close": [9.25, 9.35], "volume": [0, 0] }] }
                }]
              }
            }
            """;

        var ozGoldJson = """
            {
              "chart": {
                "result": [{
                  "meta": { "currency": "USD", "symbol": "GC=F", "regularMarketPrice": 2652.00, "regularMarketPreviousClose": 2600.00 },
                  "timestamp": [1766016000, 1766102400],
                  "indicators": { "quote": [{ "open": [2600.0, 2610.0], "high": [2620.0, 2660.0], "low": [2590.0, 2605.0], "close": [2600.0, 2652.0], "volume": [1000, 1200] }] }
                }]
              }
            }
            """;

        var ozSilverJson = """
            {
              "chart": {
                "result": [{
                  "meta": { "currency": "USD", "symbol": "SI=F", "regularMarketPrice": 30.90, "regularMarketPreviousClose": 30.00 },
                  "timestamp": [1766016000, 1766102400],
                  "indicators": { "quote": [{ "open": [30.0, 30.2], "high": [30.5, 31.1], "low": [29.8, 30.1], "close": [30.0, 30.9], "volume": [500, 600] }] }
                }]
              }
            }
            """;

        using var client = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("frankfurter.app/", StringComparison.OrdinalIgnoreCase) && url.Contains("..", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref rangeCalls);
                return JsonOk(rangeJson);
            }
            if (url.Contains("SARTRY=X", StringComparison.OrdinalIgnoreCase) || url.Contains("SARTRY%3DX", StringComparison.OrdinalIgnoreCase))
                return JsonOk(sarYahooJson);
            if (url.Contains("GC=F", StringComparison.OrdinalIgnoreCase) || url.Contains("GC%3DF", StringComparison.OrdinalIgnoreCase))
                return JsonOk(ozGoldJson);
            if (url.Contains("SI=F", StringComparison.OrdinalIgnoreCase) || url.Contains("SI%3DF", StringComparison.OrdinalIgnoreCase))
                return JsonOk(ozSilverJson);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);
        var discovery = new MarketDiscoveryService(provider, client, () => fixedNow);

        var fxQuotes = await discovery.GetCategoryQuickQuotesAsync(MarketCatalogCategory.CurrencyAndPair);
        Assert.Equal(1, rangeCalls);

        Assert.Equal(1.00m, fxQuotes[MarketPriceHistoryStore.BuildAssetKey("EUR", InvestmentAssetType.Currency, "TRY")].DailyChangePercent);
        Assert.True(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("USD", InvestmentAssetType.Currency, "TRY")].DailyChangePercent < 0m);
        Assert.True(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("GBP", InvestmentAssetType.Currency, "TRY")].DailyChangePercent > 0m);
        Assert.Equal(1.00m, fxQuotes[MarketPriceHistoryStore.BuildAssetKey("CHF", InvestmentAssetType.Currency, "TRY")].DailyChangePercent);
        Assert.Equal(0.00m, fxQuotes[MarketPriceHistoryStore.BuildAssetKey("JPY", InvestmentAssetType.Currency, "TRY")].DailyChangePercent);
        Assert.True(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("CAD", InvestmentAssetType.Currency, "TRY")].DailyChangePercent > 0m);
        Assert.True(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("AUD", InvestmentAssetType.Currency, "TRY")].DailyChangePercent < 0m);
        // Non-ECB SAR falls back to Yahoo FX and gets its DailyChangePercent
        Assert.True(fxQuotes[MarketPriceHistoryStore.BuildAssetKey("SAR", InvestmentAssetType.Currency, "TRY")].DailyChangePercent > 0m);

        // Gold & Silver inherit compound (metal% * USD/TRY%) — 15-min cache means 0 extra Frankfurter range calls
        var goldQuotes = await discovery.GetCategoryQuickQuotesAsync(MarketCatalogCategory.GoldAndCommodity);
        Assert.Equal(1, rangeCalls);

        var usdPct = fxQuotes[MarketPriceHistoryStore.BuildAssetKey("USD", InvestmentAssetType.Currency, "TRY")].DailyChangePercent!.Value;
        var expectedGauPct = decimal.Round((((1m + 2.00m / 100m) * (1m + usdPct / 100m)) - 1m) * 100m, 2);
        var expectedXagPct = decimal.Round((((1m + 3.00m / 100m) * (1m + usdPct / 100m)) - 1m) * 100m, 2);

        Assert.Equal(expectedGauPct, goldQuotes[MarketPriceHistoryStore.BuildAssetKey("GAU", InvestmentAssetType.GoldCommodity, "TRY")].DailyChangePercent);
        Assert.Equal(expectedGauPct, goldQuotes[MarketPriceHistoryStore.BuildAssetKey("CEYREK_ALTIN", InvestmentAssetType.GoldCommodity, "TRY")].DailyChangePercent);
        Assert.Equal(expectedGauPct, goldQuotes[MarketPriceHistoryStore.BuildAssetKey("YARIM_ALTIN", InvestmentAssetType.GoldCommodity, "TRY")].DailyChangePercent);
        Assert.Equal(expectedGauPct, goldQuotes[MarketPriceHistoryStore.BuildAssetKey("TAM_ALTIN", InvestmentAssetType.GoldCommodity, "TRY")].DailyChangePercent);
        Assert.Equal(expectedGauPct, goldQuotes[MarketPriceHistoryStore.BuildAssetKey("CUMHURIYET_ALTINI", InvestmentAssetType.GoldCommodity, "TRY")].DailyChangePercent);
        Assert.Equal(expectedXagPct, goldQuotes[MarketPriceHistoryStore.BuildAssetKey("XAG_TRY", InvestmentAssetType.GoldCommodity, "TRY")].DailyChangePercent);
    }

    [Fact]
    public async Task TefasBulkQuotes_PopulatesMultipleFundsInSingleCachedRequest_WithoutParallelBurst()
    {
        var fixedNow = new DateTime(2026, 12, 19, 14, 0, 0, DateTimeKind.Utc);
        var bulkPostCalls = 0;
        var inFlight = 0;
        var maxInFlight = 0;
        var day1 = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var day2 = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        var bulkJson = $$"""
            {
              "data": [
                { "TARIH": "{{day1}}", "FONKOD": "AFA", "FONUNVAN": "AK PORTFÖY AMERİKA YABANCI HİSSE", "FIYAT": 1.00 },
                { "TARIH": "{{day2}}", "FONKOD": "AFA", "FONUNVAN": "AK PORTFÖY AMERİKA YABANCI HİSSE", "FIYAT": 1.05 },
                { "TARIH": "{{day1}}", "FONKOD": "AFT", "FONUNVAN": "AK PORTFÖY YENİ TEKNOLOJİLER", "FIYAT": 2.00 },
                { "TARIH": "{{day2}}", "FONKOD": "AFT", "FONUNVAN": "AK PORTFÖY YENİ TEKNOLOJİLER", "FIYAT": 1.96 },
                { "TARIH": "{{day1}}", "FONKOD": "MAC", "FONUNVAN": "MARMARA CAPITAL HİSSE", "FIYAT": 0.50 },
                { "TARIH": "{{day2}}", "FONKOD": "MAC", "FONUNVAN": "MARMARA CAPITAL HİSSE", "FIYAT": 0.515 },
                { "TARIH": "{{day1}}", "FONKOD": "TTE", "FONUNVAN": "İŞ PORTFÖY BIST TEKNOLOJİ", "FIYAT": 4.00 },
                { "TARIH": "{{day2}}", "FONKOD": "TTE", "FONUNVAN": "İŞ PORTFÖY BIST TEKNOLOJİ", "FIYAT": 4.20 },
                { "TARIH": "{{day1}}", "FONKOD": "YAY", "FONUNVAN": "YAPI KREDİ YABANCI TEKNOLOJİ", "FIYAT": 10.00 },
                { "TARIH": "{{day2}}", "FONKOD": "YAY", "FONUNVAN": "YAPI KREDİ YABANCI TEKNOLOJİ", "FIYAT": 9.80 }
              ]
            }
            """;

        using var client = new HttpClient(new StubHandler(req =>
        {
            var cur = Interlocked.Increment(ref inFlight);
            lock (fixedNow.ToString()) { if (cur > maxInFlight) maxInFlight = cur; }
            try
            {
                if (req.RequestUri!.AbsoluteUri.Contains("TarihselVeriler.aspx", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") };

                if (req.Method == HttpMethod.Post && req.RequestUri.AbsoluteUri.Contains("BindHistoryInfo", StringComparison.OrdinalIgnoreCase))
                {
                    var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
                    if (body.Contains("fonkod=&", StringComparison.Ordinal) || body.EndsWith("fonkod=", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref bulkPostCalls);
                        return JsonOk(bulkJson);
                    }
                    // Individual fallback calls return empty so we confirm bulk does the work
                    return JsonOk("""{ "data": [] }""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }));

        var provider = new CompositeMarketDataProvider(client, maxRetries: 0, TimeSpan.FromSeconds(5), TimeSpan.Zero, utcNow: () => fixedNow);
        var discovery = new MarketDiscoveryService(provider, client, () => fixedNow);

        var funds = await discovery.GetCategoryQuickQuotesAsync(MarketCatalogCategory.TefasFund);
        Assert.Equal(1, bulkPostCalls);
        Assert.True(maxInFlight <= 1, $"Expected serialized TEFAS requests (<=1), observed {maxInFlight}");

        Assert.Equal(1.05m, funds[MarketPriceHistoryStore.BuildAssetKey("AFA", InvestmentAssetType.Fund, "TRY")].Price);
        Assert.Equal(5.00m, funds[MarketPriceHistoryStore.BuildAssetKey("AFA", InvestmentAssetType.Fund, "TRY")].DailyChangePercent);
        Assert.Equal(1.96m, funds[MarketPriceHistoryStore.BuildAssetKey("AFT", InvestmentAssetType.Fund, "TRY")].Price);
        Assert.Equal(-2.00m, funds[MarketPriceHistoryStore.BuildAssetKey("AFT", InvestmentAssetType.Fund, "TRY")].DailyChangePercent);
        Assert.Equal(0.515m, funds[MarketPriceHistoryStore.BuildAssetKey("MAC", InvestmentAssetType.Fund, "TRY")].Price);
        Assert.Equal(3.00m, funds[MarketPriceHistoryStore.BuildAssetKey("MAC", InvestmentAssetType.Fund, "TRY")].DailyChangePercent);
        Assert.Equal(4.20m, funds[MarketPriceHistoryStore.BuildAssetKey("TTE", InvestmentAssetType.Fund, "TRY")].Price);
        Assert.Equal(5.00m, funds[MarketPriceHistoryStore.BuildAssetKey("TTE", InvestmentAssetType.Fund, "TRY")].DailyChangePercent);
        Assert.Equal(9.80m, funds[MarketPriceHistoryStore.BuildAssetKey("YAY", InvestmentAssetType.Fund, "TRY")].Price);
        Assert.Equal(-2.00m, funds[MarketPriceHistoryStore.BuildAssetKey("YAY", InvestmentAssetType.Fund, "TRY")].DailyChangePercent);

        // Second call within 20-min cache must perform 0 extra bulk POSTs
        fixedNow = fixedNow.AddMinutes(10);
        var cachedBulk = await provider.FetchTefasBulkQuotesAsync();
        Assert.Equal(1, bulkPostCalls);
        Assert.Equal(5, cachedBulk.Count);
    }

    private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class DummyMarketProvider : IMarketDataProvider
    {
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
    }
}
