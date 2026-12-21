using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PersonalFinanceTracker.Core.Services;

public enum UpdateCheckStatus
{
    UpToDate = 0,
    UpdateAvailable = 1,
    OfflineOrUnavailable = 2
}

public sealed record AppUpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? ReleaseNotes,
    string Message);

public sealed class AppUpdateService
{
    public const string DefaultReleasesApiUrl = "https://api.github.com/repos/MUH4FIZ/PersonalFinanceTracker/releases/latest";

    private readonly HttpClient _httpClient;
    private readonly string _currentVersion;
    private readonly string _releasesApiUrl;

    public AppUpdateService(
        HttpMessageHandler? httpMessageHandler = null,
        string? currentVersion = null,
        string? releasesApiUrl = null)
    {
        _httpClient = httpMessageHandler is null
            ? new HttpClient()
            : new HttpClient(httpMessageHandler, disposeHandler: false);
        _httpClient.Timeout = TimeSpan.FromSeconds(5);
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PersonalFinanceTracker", "2.8.0"));
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        _currentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? ResolveCurrentVersion()
            : NormalizeVersionText(currentVersion);
        _releasesApiUrl = string.IsNullOrWhiteSpace(releasesApiUrl)
            ? DefaultReleasesApiUrl
            : releasesApiUrl.Trim();
    }

    public string CurrentVersion => _currentVersion;

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(_releasesApiUrl, UriKind.Absolute, out var uri))
        {
            return new AppUpdateCheckResult(
                UpdateCheckStatus.OfflineOrUnavailable,
                _currentVersion,
                null,
                null,
                null,
                "Güncelleme uç noktası geçersiz.");
        }

        try
        {
            using var response = await _httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new AppUpdateCheckResult(
                    UpdateCheckStatus.OfflineOrUnavailable,
                    _currentVersion,
                    null,
                    null,
                    null,
                    $"Güncelleme sunucusu yanıt vermedi (HTTP {(int)response.StatusCode}). Çevrimdışı veya henüz yayınlanmamış olabilir.");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
            var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;

            if (!TryParseSemVer(tagName, out var latestSemVer))
            {
                return new AppUpdateCheckResult(
                    UpdateCheckStatus.OfflineOrUnavailable,
                    _currentVersion,
                    null,
                    htmlUrl,
                    null,
                    "Sürüm bilgisi okunamadı.");
            }

            var latestDisplay = latestSemVer.ToString(3);
            if (!TryParseSemVer(_currentVersion, out var currentSemVer))
            {
                currentSemVer = new Version(2, 8, 0);
            }

            if (latestSemVer > currentSemVer)
            {
                return new AppUpdateCheckResult(
                    UpdateCheckStatus.UpdateAvailable,
                    _currentVersion,
                    latestDisplay,
                    htmlUrl,
                    body,
                    $"Yeni sürüm mevcut: v{latestDisplay} (Mevcut: v{_currentVersion})");
            }

            return new AppUpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                _currentVersion,
                latestDisplay,
                htmlUrl,
                body,
                $"Uygulamanız güncel (v{_currentVersion}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AppUpdateCheckResult(
                UpdateCheckStatus.OfflineOrUnavailable,
                _currentVersion,
                null,
                null,
                null,
                "Güncelleme kontrolü zaman aşımına uğradı (çevrimdışı mod).");
        }
        catch (Exception)
        {
            return new AppUpdateCheckResult(
                UpdateCheckStatus.OfflineOrUnavailable,
                _currentVersion,
                null,
                null,
                null,
                "Güncelleme kontrolü yapılamadı (çevrimdışı veya ağ erişimi yok).");
        }
    }

    public static bool TryParseSemVer(string? versionText, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(versionText))
        {
            return false;
        }

        var clean = NormalizeVersionText(versionText);
        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Length > 4)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out var minor))
        {
            return false;
        }

        var patch = 0;
        if (parts.Length >= 3 && !int.TryParse(parts[2], out patch))
        {
            return false;
        }

        version = new Version(major, minor, patch);
        return true;
    }

    public static int CompareSemVer(string? left, string? right)
    {
        var hasLeft = TryParseSemVer(left, out var vLeft);
        var hasRight = TryParseSemVer(right, out var vRight);
        if (!hasLeft && !hasRight) return 0;
        if (!hasLeft) return -1;
        if (!hasRight) return 1;
        return vLeft.CompareTo(vRight);
    }

    private static string ResolveCurrentVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AppUpdateService).Assembly;
        var infoAttr = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoAttr))
        {
            return NormalizeVersionText(infoAttr);
        }

        var ver = assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "2.8.0";
    }

    private static string NormalizeVersionText(string raw)
    {
        var trimmed = raw.Trim().TrimStart('v', 'V');
        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0) trimmed = trimmed[..plusIdx];
        var dashIdx = trimmed.IndexOf('-');
        if (dashIdx >= 0) trimmed = trimmed[..dashIdx];
        return trimmed;
    }
}
