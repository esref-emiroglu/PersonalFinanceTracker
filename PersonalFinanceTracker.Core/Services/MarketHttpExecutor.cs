using System.Net;
using System.Net.Http;

namespace PersonalFinanceTracker.Core;

internal sealed class MarketHttpExecutor
{
    internal const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly HttpClient _httpClient;
    private readonly int _maxRetries;
    private readonly TimeSpan _requestTimeout;
    private readonly TimeSpan _retryBaseDelay;

    internal MarketHttpExecutor(
        HttpClient? httpClient = null,
        int maxRetries = 2,
        TimeSpan? requestTimeout = null,
        TimeSpan? retryBaseDelay = null)
    {
        _httpClient = httpClient ?? SharedHttpClient;
        _maxRetries = Math.Clamp(maxRetries, 0, 5);
        _requestTimeout = requestTimeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(8);
        _retryBaseDelay = retryBaseDelay is { } d && d >= TimeSpan.Zero ? d : TimeSpan.FromMilliseconds(200);
    }

    internal Task<string?> TryGetStringAsync(
        string url,
        Action<HttpRequestMessage>? configureRequest = null,
        CancellationToken cancellationToken = default)
        => TrySendAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            configureRequest?.Invoke(req);
            return req;
        }, cancellationToken);

    internal Task<string?> TryPostFormAsync(
        string url,
        IEnumerable<KeyValuePair<string, string>> formFields,
        Action<HttpRequestMessage>? configureRequest = null,
        CancellationToken cancellationToken = default)
    {
        var fields = formFields.ToList();
        return TrySendAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(fields)
            };
            configureRequest?.Invoke(req);
            return req;
        }, cancellationToken);
    }

    internal async Task<string> GetStringOrThrowAsync(string url, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(_requestTimeout);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await _httpClient.SendAsync(request, attemptCts.Token).ConfigureAwait(false);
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

    private async Task<string?> TrySendAsync(Func<HttpRequestMessage> requestFactory, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(_requestTimeout);
            try
            {
                using var request = requestFactory();
                using var response = await _httpClient.SendAsync(request, attemptCts.Token).ConfigureAwait(false);
                var statusCode = (int)response.StatusCode;
                if ((statusCode == 429 || statusCode >= 500) && attempt < _maxRetries)
                {
                    var retryDelay = ResolveRetryDelay(response, attempt);
                    if (retryDelay > TimeSpan.Zero)
                        await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                    return null;

                return await response.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (attempt >= _maxRetries)
                    return null;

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

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
        return client;
    }
}
