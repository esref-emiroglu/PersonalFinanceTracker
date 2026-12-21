using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace PersonalFinanceTracker.Core;

internal interface IMarketDataProvider
{
    Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
        IReadOnlyCollection<string> currencies,
        string targetCurrency = "TRY",
        CancellationToken cancellationToken = default);

    Task<MarketPriceQuote?> FetchAssetPriceAsync(
        InvestmentHolding holding,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default);

    async Task<MarketAssetSnapshot?> FetchAssetSnapshotAsync(
        InvestmentHolding holding,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        int historyDays = 365,
        CancellationToken cancellationToken = default)
    {
        var quote = await FetchAssetPriceAsync(holding, knownRates, cancellationToken).ConfigureAwait(false);
        return quote is { Price: > 0m } ? new MarketAssetSnapshot(quote, []) : null;
    }

    async Task<MarketAssetSnapshot?> LookupSymbolAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
    {
        var cleanSymbol = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        var cleanCurrency = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();
        if (cleanSymbol.Length == 0)
            return null;

        var probe = new InvestmentHolding(0, 1, cleanSymbol, cleanSymbol, assetType, 1m, 0m, 0m, cleanCurrency, DateTime.Today, string.Empty, DateTime.UtcNow);
        return await FetchAssetSnapshotAsync(probe, knownRates, historyDays: 30, cancellationToken).ConfigureAwait(false);
    }

    async Task<MarketAssetSnapshot?> FetchIntradaySnapshotAsync(
        string symbol,
        InvestmentAssetType assetType,
        string currencyCode,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
        => await LookupSymbolAsync(symbol, assetType, currencyCode, knownRates, cancellationToken).ConfigureAwait(false);

    Task<IReadOnlyDictionary<string, MarketPriceQuote>> FetchTefasBulkQuotesAsync(
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<string, MarketPriceQuote>>(new Dictionary<string, MarketPriceQuote>(StringComparer.OrdinalIgnoreCase));
}

internal sealed class LiveMarketDataProvider : IMarketDataProvider
{
    private const decimal GramsPerTroyOunce = 31.1034768m;
    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private static readonly IReadOnlyDictionary<string, string> CryptoCoinIds =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BTC"] = "bitcoin",
            ["ETH"] = "ethereum",
            ["SOL"] = "solana",
            ["AVAX"] = "avalanche-2",
            ["XRP"] = "ripple",
            ["BNB"] = "binancecoin",
            ["USDT"] = "tether",
            ["USDC"] = "usd-coin",
            ["ADA"] = "cardano",
            ["DOGE"] = "dogecoin",
            ["DOT"] = "polkadot",
            ["LINK"] = "chainlink"
        };

    private readonly HttpClient _httpClient;
    private readonly int _maxRetries;
    private readonly TimeSpan _requestTimeout;
    private readonly TimeSpan _retryBaseDelay;

    public LiveMarketDataProvider() : this(null, 2, TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(200)) { }

    internal LiveMarketDataProvider(HttpClient? httpClient)
        : this(httpClient, 2, TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(200)) { }

    internal LiveMarketDataProvider(
        HttpClient? httpClient,
        int maxRetries,
        TimeSpan requestTimeout,
        TimeSpan retryBaseDelay)
    {
        _httpClient = httpClient ?? SharedHttpClient;
        _maxRetries = Math.Clamp(maxRetries, 0, 5);
        _requestTimeout = requestTimeout > TimeSpan.Zero ? requestTimeout : TimeSpan.FromSeconds(6);
        _retryBaseDelay = retryBaseDelay >= TimeSpan.Zero ? retryBaseDelay : TimeSpan.Zero;
    }

    public async Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
        IReadOnlyCollection<string> currencies,
        string targetCurrency = "TRY",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currencies);
        var target = (targetCurrency ?? "TRY").Trim().ToUpperInvariant();
        if (target.Length != 3 || !target.All(char.IsAsciiLetter))
            throw new ArgumentException("Hedef para birimi 3 harfli kod olmalıdır.", nameof(targetCurrency));

        var requested = currencies
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToUpperInvariant())
            .Where(c => c.Length == 3 && c.All(char.IsAsciiLetter) && !string.Equals(c, target, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (requested.Count == 0)
            return [];

        if (string.Equals(target, "TRY", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var xml = await GetStringAsync("https://www.tcmb.gov.tr/kurlar/today.xml", cancellationToken).ConfigureAwait(false);
                var tcmbQuotes = ParseTcmbXml(xml, requested, DateTime.UtcNow);
                if (tcmbQuotes.Count > 0)
                    return tcmbQuotes;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or XmlException or InvalidDataException)
            {
                // Fall back to Frankfurter below.
            }
        }

        var frankfurterJson = await GetStringAsync(
            $"https://api.frankfurter.app/latest?from={Uri.EscapeDataString(target)}",
            cancellationToken).ConfigureAwait(false);
        return ParseFrankfurterJson(frankfurterJson, requested, target, DateTime.UtcNow);
    }

    public async Task<MarketPriceQuote?> FetchAssetPriceAsync(
        InvestmentHolding holding,
        IReadOnlyList<ExchangeRateQuote> knownRates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holding);
        ArgumentNullException.ThrowIfNull(knownRates);

        var symbol = holding.Symbol.Trim().ToUpperInvariant();
        var currency = holding.CurrencyCode.Trim().ToUpperInvariant();
        var now = DateTime.UtcNow;

        switch (holding.AssetType)
        {
            case InvestmentAssetType.Currency:
            {
                if (symbol.Length == 3 && symbol.All(char.IsAsciiLetter)
                    && CurrencyConversionService.TryConvert(1m, symbol, currency, knownRates, out var fxRate, out var fxTimestamp)
                    && fxRate > 0m)
                {
                    return new MarketPriceQuote(symbol, currency, decimal.Round(fxRate, 4), "FX", fxTimestamp ?? now);
                }
                return null;
            }
            case InvestmentAssetType.Crypto:
            {
                if (!CryptoCoinIds.TryGetValue(symbol, out var coinId))
                    return null;

                var vs = currency.ToLowerInvariant();
                try
                {
                    var json = await GetStringAsync(
                        $"https://api.coingecko.com/api/v3/simple/price?ids={Uri.EscapeDataString(coinId)}&vs_currencies={Uri.EscapeDataString(vs)}",
                        cancellationToken).ConfigureAwait(false);
                    var price = ParseCoinGeckoJson(json, coinId, vs);
                    return price is > 0m
                        ? new MarketPriceQuote(symbol, currency, price.Value, "CoinGecko", now)
                        : null;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }
            case InvestmentAssetType.GoldCommodity:
            {
                if (symbol is not ("GAU" or "XAU" or "GRAM"))
                    return null;

                try
                {
                    var json = await GetStringAsync(
                        "https://query1.finance.yahoo.com/v8/finance/chart/GC=F?interval=1d&range=1d",
                        cancellationToken).ConfigureAwait(false);
                    var ozUsd = ParseYahooChartJson(json);
                    if (ozUsd is not > 0m)
                        return null;

                    var perGramUsd = ozUsd.Value / GramsPerTroyOunce;
                    if (!CurrencyConversionService.TryConvert(perGramUsd, "USD", currency, knownRates, out var convertedGram, out _))
                        return null;

                    return convertedGram > 0m
                        ? new MarketPriceQuote(symbol, currency, decimal.Round(convertedGram, 2), "Yahoo+FX", now)
                        : null;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }
            case InvestmentAssetType.Stock:
            {
                var yahooSymbol = string.Equals(currency, "TRY", StringComparison.OrdinalIgnoreCase) && !symbol.Contains('.', StringComparison.Ordinal)
                    ? $"{symbol}.IS"
                    : symbol;
                try
                {
                    var json = await GetStringAsync(
                        $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(yahooSymbol)}?interval=1d&range=1d",
                        cancellationToken).ConfigureAwait(false);
                    var price = ParseYahooChartJson(json);
                    return price is > 0m
                        ? new MarketPriceQuote(symbol, currency, decimal.Round(price.Value, 4), "Yahoo Finance", now)
                        : null;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }
            default:
                return null;
        }
    }

    internal static IReadOnlyList<ExchangeRateQuote> ParseTcmbXml(
        string xml,
        IReadOnlyCollection<string> requestedCurrencies,
        DateTime timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return [];

        var wanted = new HashSet<string>(requestedCurrencies, StringComparer.OrdinalIgnoreCase);
        var doc = XDocument.Parse(xml);
        var result = new List<ExchangeRateQuote>();

        foreach (var element in doc.Descendants("Currency"))
        {
            var code = (string?)element.Attribute("CurrencyCode") ?? (string?)element.Attribute("Kod");
            if (string.IsNullOrWhiteSpace(code) || !wanted.Contains(code.Trim()))
                continue;

            var unitText = element.Element("Unit")?.Value;
            var unit = decimal.TryParse(unitText, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedUnit) && parsedUnit > 0m
                ? parsedUnit
                : 1m;

            var rateText = FirstNonEmpty(
                element.Element("ForexSelling")?.Value,
                element.Element("BanknoteSelling")?.Value,
                element.Element("ForexBuying")?.Value);

            if (!decimal.TryParse(rateText, NumberStyles.Number, CultureInfo.InvariantCulture, out var rawRate) || rawRate <= 0m)
                continue;

            result.Add(new ExchangeRateQuote(
                code.Trim().ToUpperInvariant(),
                "TRY",
                rawRate / unit,
                "TCMB",
                timestampUtc));
        }

        return result;
    }

    internal static IReadOnlyList<ExchangeRateQuote> ParseFrankfurterJson(
        string json,
        IReadOnlyCollection<string> requestedCurrencies,
        string targetCurrency,
        DateTime timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("rates", out var ratesElement) || ratesElement.ValueKind != JsonValueKind.Object)
            return [];

        var wanted = new HashSet<string>(requestedCurrencies, StringComparer.OrdinalIgnoreCase);
        var result = new List<ExchangeRateQuote>();

        foreach (var prop in ratesElement.EnumerateObject())
        {
            if (!wanted.Contains(prop.Name) || prop.Value.ValueKind != JsonValueKind.Number)
                continue;

            var targetPerBase = prop.Value.GetDecimal();
            if (targetPerBase <= 0m)
                continue;

            result.Add(new ExchangeRateQuote(
                prop.Name.Trim().ToUpperInvariant(),
                targetCurrency.Trim().ToUpperInvariant(),
                1m / targetPerBase,
                "Frankfurter",
                timestampUtc));
        }

        return result;
    }

    internal static decimal? ParseCoinGeckoJson(string json, string coinId, string vsCurrency)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty(coinId, out var coinElement)
            || coinElement.ValueKind != JsonValueKind.Object
            || !coinElement.TryGetProperty(vsCurrency, out var priceElement)
            || priceElement.ValueKind != JsonValueKind.Number)
            return null;

        return priceElement.GetDecimal();
    }

    internal static decimal? ParseYahooChartJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("chart", out var chart)
            || !chart.TryGetProperty("result", out var results)
            || results.ValueKind != JsonValueKind.Array
            || results.GetArrayLength() == 0)
            return null;

        var first = results[0];
        if (!first.TryGetProperty("meta", out var meta)
            || !meta.TryGetProperty("regularMarketPrice", out var priceElement)
            || priceElement.ValueKind != JsonValueKind.Number)
            return null;

        return priceElement.GetDecimal();
    }

    private async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(_requestTimeout);
            try
            {
                using var response = await _httpClient.GetAsync(url, attemptCts.Token).ConfigureAwait(false);
                var statusCode = (int)response.StatusCode;
                if ((statusCode == 429 || statusCode >= 500) && attempt < _maxRetries)
                {
                    var retryDelay = ResolveRetryDelay(response, attempt);
                    if (retryDelay > TimeSpan.Zero)
                        await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && attempt < _maxRetries)
            {
                var delay = _retryBaseDelay * (attempt + 1);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private TimeSpan ResolveRetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter?.Delta is { } retryAfter && retryAfter > TimeSpan.Zero)
            return retryAfter <= TimeSpan.FromSeconds(1) ? retryAfter : TimeSpan.FromSeconds(1);

        return _retryBaseDelay * (attempt + 1);
    }

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim();

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PersonalFinanceTracker/1.0");
        return client;
    }
}
