namespace AdminConsoleFor1C.Core.Settings;

public enum AppInstallKind
{
    Unknown = 0,
    Installer = 1,
    Portable = 2,
    Packaged = 3
}

public enum AppUpdateStage
{
    Idle = 0,
    Checking = 1,
    UpdateAvailable = 2,
    UpToDate = 3,
    Downloading = 4,
    Verifying = 5,
    Preparing = 6,
    ReadyToInstall = 7,
    Launching = 8,
    Error = 9
}

public enum AppUpdateLaunchStatus
{
    Launched = 0,
    CancelledByUser = 1,
    Failed = 2
}

public sealed record AppUpdateAssetSelection(
    AppInstallKind InstallKind,
    GitHubReleaseAsset PackageAsset,
    GitHubReleaseAsset? ChecksumAsset,
    string? ExpectedDigestSha256)
{
    public bool CanVerifyChecksum => ChecksumAsset is not null || !string.IsNullOrWhiteSpace(ExpectedDigestSha256);
}

public readonly record struct AppUpdateDownloadProgress(
    AppUpdateStage Stage,
    long BytesReceived,
    long? TotalBytes)
{
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0, 100)
        : null;
}

public sealed record PreparedAppUpdate(
    GitHubReleaseInfo Release,
    AppInstallKind InstallKind,
    string PackagePath,
    string Sha256,
    string? StagingDirectory = null,
    string? TargetDirectory = null,
    IReadOnlyDictionary<string, string>? StagingFileHashes = null);

public sealed record AppUpdateLaunchResult(
    AppUpdateLaunchStatus Status,
    string? ErrorMessage = null);

public static class AppUpdateAssetSelector
{
    private const string ProductPrefix = "AdminConsoleFor1C-";
    private const string InstallationTestMarker = "InstallationTest";

    public static AppUpdateAssetSelection? Select(
        GitHubReleaseInfo release,
        AppInstallKind installKind,
        string architecture = "win-x64")
    {
        ArgumentNullException.ThrowIfNull(release);
        if (installKind is not (AppInstallKind.Installer or AppInstallKind.Portable))
            return null;

        var assets = release.ReleaseAssets;
        if (assets.Count == 0)
            return null;

        var arch = string.IsNullOrWhiteSpace(architecture) ? "win-x64" : architecture.Trim();
        var suffix = installKind == AppInstallKind.Installer ? $"-{arch}-setup.exe" : $"-{arch}-portable.zip";
        var shortVersion = ReleaseVersionParser.FormatShort(release.Version);
        var exactName = $"{ProductPrefix}{shortVersion}{suffix}";

        var package = assets.FirstOrDefault(a => string.Equals(a.Name, exactName, StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a =>
                a.Name.StartsWith(ProductPrefix, StringComparison.OrdinalIgnoreCase)
                && a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && !a.Name.Contains(InstallationTestMarker, StringComparison.OrdinalIgnoreCase));

        if (package is null)
            return null;

        var checksumBaseName = Path.ChangeExtension(package.Name, ".sha256");
        var checksumFullName = package.Name + ".sha256";
        var checksum = assets.FirstOrDefault(a => string.Equals(a.Name, checksumBaseName, StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => string.Equals(a.Name, checksumFullName, StringComparison.OrdinalIgnoreCase));

        string? normalizedDigest = Sha256ChecksumParser.TryParseDigest(package.DigestSha256, out var parsedDigest)
            ? parsedDigest
            : null;

        return new AppUpdateAssetSelection(installKind, package, checksum, normalizedDigest);
    }
}

public static class Sha256ChecksumParser
{
    private const int Sha256HexLength = 64;

    public static bool TryParseDigest(string? raw, out string hexLower)
    {
        hexLower = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim().TrimStart('\uFEFF').Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["sha256:".Length..].Trim();

        if (!IsHexSha256(trimmed))
            return false;

        hexLower = trimmed.ToLowerInvariant();
        return true;
    }

    public static bool TryParseChecksumFile(string? content, string expectedFileName, out string hexLower)
    {
        hexLower = string.Empty;
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(expectedFileName))
            return false;

        var expectedName = Path.GetFileName(expectedFileName.Trim());
        string? matched = null;
        string? bareFallback = null;
        var hasNamedEntries = false;
        var nonEmptyLines = 0;

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim().TrimStart('\uFEFF').Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;

            nonEmptyLines++;
            var separatorIndex = trimmed.IndexOfAny([' ', '\t']);
            var hashToken = separatorIndex < 0 ? trimmed : trimmed[..separatorIndex];
            if (!IsHexSha256(hashToken))
                return false;

            var normalizedHash = hashToken.ToLowerInvariant();
            if (separatorIndex < 0)
            {
                if (bareFallback is not null && !string.Equals(bareFallback, normalizedHash, StringComparison.Ordinal))
                    return false;
                bareFallback = normalizedHash;
                continue;
            }

            hasNamedEntries = true;
            var fileToken = trimmed[(separatorIndex + 1)..].TrimStart();
            if (fileToken.StartsWith('*'))
                fileToken = fileToken[1..];
            fileToken = fileToken.Trim();
            var entryName = Path.GetFileName(fileToken.Replace('/', Path.DirectorySeparatorChar));
            if (string.Equals(entryName, expectedName, StringComparison.OrdinalIgnoreCase))
            {
                if (matched is not null && !string.Equals(matched, normalizedHash, StringComparison.Ordinal))
                    return false;
                matched = normalizedHash;
            }
        }

        if (matched is not null)
        {
            hexLower = matched;
            return true;
        }

        if (!hasNamedEntries && nonEmptyLines == 1 && bareFallback is not null)
        {
            hexLower = bareFallback;
            return true;
        }

        return false;
    }

    public static bool IsHexSha256(string? value)
    {
        if (value is null || value.Length != Sha256HexLength)
            return false;

        foreach (var ch in value)
        {
            if (!char.IsAsciiHexDigit(ch))
                return false;
        }

        return true;
    }
}
