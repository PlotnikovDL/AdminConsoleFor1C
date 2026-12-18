namespace AdminConsoleFor1C.Core.Settings;

public enum GitHubReleaseCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NotFound,
    Error
}

public sealed record GitHubReleaseAsset(
    string Name,
    string DownloadUrl,
    long SizeBytes,
    string? DigestSha256 = null);

public sealed record GitHubReleaseInfo(
    string TagName,
    Version Version,
    string ReleaseUrl,
    string? DisplayName,
    DateTimeOffset? PublishedAtUtc,
    IReadOnlyList<GitHubReleaseAsset>? Assets = null)
{
    public IReadOnlyList<GitHubReleaseAsset> ReleaseAssets => Assets ?? [];
}

public sealed record GitHubReleaseCheckResult(
    GitHubReleaseCheckStatus Status,
    string Message,
    GitHubReleaseInfo? LatestRelease = null)
{
    public bool IsUpdateAvailable => Status == GitHubReleaseCheckStatus.UpdateAvailable && LatestRelease is not null;
}

public static class ReleaseVersionParser
{
    public static bool TryParse(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            trimmed = trimmed[1..];

        var suffixIndex = trimmed.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
            trimmed = trimmed[..suffixIndex];

        if (!Version.TryParse(trimmed, out var parsed) || parsed is null)
            return false;

        version = Normalize(parsed);
        return true;
    }

    public static Version Normalize(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new Version(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));
    }

    public static string FormatShort(Version version)
    {
        var normalized = Normalize(version);
        return normalized.Revision > 0 ? normalized.ToString(4) : normalized.ToString(3);
    }

    public static int Compare(Version left, Version right)
        => Normalize(left).CompareTo(Normalize(right));
}
