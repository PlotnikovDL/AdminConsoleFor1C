using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class GitHubReleaseChecker : IGitHubReleaseChecker
{
    public const string DefaultLatestReleaseApiUrl = "https://api.github.com/repos/PlotnikovDL/AdminConsoleFor1C/releases/latest";
    public const string DefaultAllowedReleaseUrlPrefix = "https://github.com/PlotnikovDL/AdminConsoleFor1C/";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly HttpClient httpClient;
    private readonly string apiUrl;
    private readonly string allowedReleaseUrlPrefix;
    private readonly string userAgentVersion;

    public GitHubReleaseChecker(
        HttpClient? httpClient = null,
        string apiUrl = DefaultLatestReleaseApiUrl,
        string allowedReleaseUrlPrefix = DefaultAllowedReleaseUrlPrefix,
        string userAgentVersion = "1.0")
    {
        this.httpClient = httpClient ?? SharedHttpClient;
        this.apiUrl = string.IsNullOrWhiteSpace(apiUrl) ? DefaultLatestReleaseApiUrl : apiUrl;
        this.allowedReleaseUrlPrefix = string.IsNullOrWhiteSpace(allowedReleaseUrlPrefix)
            ? DefaultAllowedReleaseUrlPrefix
            : allowedReleaseUrlPrefix;
        this.userAgentVersion = string.IsNullOrWhiteSpace(userAgentVersion) ? "1.0" : userAgentVersion.Trim();
    }

    public async Task<GitHubReleaseCheckResult> CheckLatestAsync(Version? currentVersion, CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AdminConsoleFor1C", SanitizeUserAgentVersion(userAgentVersion)));
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.NotFound,
                    "Опубликованные релизы на GitHub не найдены.");
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.Error,
                    "GitHub временно ограничил число запросов к API. Повторите проверку позже.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.Error,
                    $"Не удалось проверить обновления: GitHub вернул код {(int)response.StatusCode}.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.Error,
                    "Некорректный ответ GitHub API при проверке обновлений.");
            }

            var tagName = root.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String
                ? tagEl.GetString()?.Trim()
                : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                ? urlEl.GetString()?.Trim()
                : null;
            var name = root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString()?.Trim()
                : null;
            DateTimeOffset? publishedAt = root.TryGetProperty("published_at", out var pubEl)
                && pubEl.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(pubEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate)
                    ? parsedDate.ToUniversalTime()
                    : null;

            if (string.IsNullOrWhiteSpace(tagName) || !ReleaseVersionParser.TryParse(tagName, out var latestVersion))
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.Error,
                    "Не удалось определить версию последнего релиза в ответе GitHub.");
            }

            if (string.IsNullOrWhiteSpace(htmlUrl)
                || !Uri.TryCreate(htmlUrl, UriKind.Absolute, out var releaseUri)
                || !string.Equals(releaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !releaseUri.AbsoluteUri.StartsWith(allowedReleaseUrlPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.Error,
                    "Ответ GitHub содержит некорректную ссылку на релиз.");
            }

            var assets = ParseAssets(root, allowedReleaseUrlPrefix);
            var release = new GitHubReleaseInfo(tagName, latestVersion, releaseUri.AbsoluteUri, name, publishedAt, assets);
            var latestLabel = ReleaseVersionParser.FormatShort(latestVersion);
            var dateSuffix = publishedAt is { } dt ? $" от {dt.ToLocalTime():dd.MM.yyyy}" : string.Empty;

            if (currentVersion is null)
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.UpToDate,
                    $"Последний релиз на GitHub - {latestLabel}{dateSuffix}.",
                    release);
            }

            if (ReleaseVersionParser.Compare(latestVersion, currentVersion) > 0)
            {
                return new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.UpdateAvailable,
                    $"Доступна новая версия {latestLabel}{dateSuffix} (установлена {ReleaseVersionParser.FormatShort(currentVersion)}).",
                    release);
            }

            return new GitHubReleaseCheckResult(
                GitHubReleaseCheckStatus.UpToDate,
                $"Установлена актуальная версия (последний релиз на GitHub - {latestLabel}{dateSuffix}).",
                release);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new GitHubReleaseCheckResult(
                GitHubReleaseCheckStatus.Error,
                "Превышено время ожидания ответа от GitHub. Проверьте подключение к интернету.");
        }
        catch (HttpRequestException ex)
        {
            return new GitHubReleaseCheckResult(
                GitHubReleaseCheckStatus.Error,
                $"Не удалось подключиться к GitHub: {ex.Message}");
        }
        catch (JsonException)
        {
            return new GitHubReleaseCheckResult(
                GitHubReleaseCheckStatus.Error,
                "Не удалось разобрать ответ GitHub API.");
        }
    }

    private static IReadOnlyList<GitHubReleaseAsset> ParseAssets(JsonElement root, string allowedPrefix)
    {
        if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            return [];

        var downloadPrefix = allowedPrefix.TrimEnd('/') + "/releases/download/";
        var result = new List<GitHubReleaseAsset>();
        foreach (var item in assetsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            if (item.TryGetProperty("state", out var stateEl)
                && stateEl.ValueKind == JsonValueKind.String
                && !string.Equals(stateEl.GetString(), "uploaded", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = item.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString()?.Trim()
                : null;
            var downloadUrl = item.TryGetProperty("browser_download_url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                ? urlEl.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(name)
                || name.Contains('/')
                || name.Contains('\\')
                || string.IsNullOrWhiteSpace(downloadUrl)
                || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !uri.AbsoluteUri.StartsWith(downloadPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            long size = 0;
            if (item.TryGetProperty("size", out var sizeEl)
                && sizeEl.ValueKind == JsonValueKind.Number
                && sizeEl.TryGetInt64(out var parsedSize)
                && parsedSize > 0)
            {
                size = parsedSize;
            }

            string? digest = null;
            if (item.TryGetProperty("digest", out var digestEl)
                && digestEl.ValueKind == JsonValueKind.String
                && Sha256ChecksumParser.TryParseDigest(digestEl.GetString(), out var parsedDigest))
            {
                digest = parsedDigest;
            }

            result.Add(new GitHubReleaseAsset(name, uri.AbsoluteUri, size, digest));
        }

        return result;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static string SanitizeUserAgentVersion(string value)
    {
        var cleaned = new string(value.Where(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_').ToArray());
        return cleaned.Length == 0 ? "1.0" : cleaned;
    }
}
