using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class OneCClientExecutableResolver(
    IOneCAdministrationToolInventory toolInventory,
    Func<string, bool>? fileExists = null,
    Func<string, string?>? versionResolver = null,
    Func<IEnumerable<string>>? extraDirectoriesProvider = null) : IOneCClientExecutableResolver
{
    private readonly IOneCAdministrationToolInventory toolInventory = toolInventory ?? throw new ArgumentNullException(nameof(toolInventory));
    private readonly Func<string, bool> fileExists = fileExists ?? File.Exists;
    private readonly Func<string, string?> versionResolver = versionResolver ?? OneCPlatformVersionResolver.ResolveExecutableVersion;

    public async Task<OneCClientResolution> ResolveAsync(
        string? platformDirectory,
        string? targetVersion,
        OneCClientLaunchMode mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fileName = OneCInfobaseConnectionString.GetExecutableFileName(mode);
        var normalizedTarget = targetVersion?.Trim();
        var hasTargetVersion = Version.TryParse(normalizedTarget, out var parsedTarget) && parsedTarget.Build >= 0;

        if (!string.IsNullOrWhiteSpace(normalizedTarget) && !hasTargetVersion)
        {
            return new(
                OneCClientMatchKind.NotFound,
                null,
                null,
                $"Не удалось распознать версию платформы «{normalizedTarget}» для подбора клиента {fileName}.");
        }

        IReadOnlyCollection<string> knownPaths = string.IsNullOrWhiteSpace(platformDirectory)
            ? []
            : [Path.Combine(platformDirectory.Trim(), "rac.exe")];
        var tools = await toolInventory.GetToolsAsync(knownPaths, cancellationToken).ConfigureAwait(false);

        // Probe the filesystem and FileVersionInfo on a worker thread so slow/UNC paths never block the UI thread.
        var candidates = await Task.Run(
            () => CollectCandidates(platformDirectory, fileName, normalizedTarget, tools, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        if (hasTargetVersion && parsedTarget is not null)
        {
            var exact = candidates
                .Where(c => c.ParsedVersion is { } v && VersionsEqualExact(v, parsedTarget))
                .OrderByDescending(static c => c.FromProfileDirectory)
                .ThenByDescending(static c => c.VersionText, OneCPlatformVersionComparer.Instance)
                .ThenBy(static c => IsX86Path(c.FilePath))
                .ThenBy(static c => c.FilePath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (exact is not null)
                return new(OneCClientMatchKind.Exact, exact.FilePath, exact.VersionText ?? normalizedTarget, null);

            var family = candidates
                .Where(c => c.ParsedVersion is { } v
                    && v.Major == parsedTarget.Major
                    && v.Minor == parsedTarget.Minor
                    && v.Build == parsedTarget.Build)
                .OrderByDescending(static c => c.VersionText, OneCPlatformVersionComparer.Instance)
                .ThenByDescending(static c => c.FromProfileDirectory)
                .ThenBy(static c => IsX86Path(c.FilePath))
                .ThenBy(static c => c.FilePath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (family is not null)
            {
                var foundVer = family.VersionText ?? "неизвестная версия";
                return new(
                    OneCClientMatchKind.ReleaseFamily,
                    family.FilePath,
                    foundVer,
                    $"Точная сборка {normalizedTarget} не найдена. Используется {fileName} версии {foundVer}.");
            }

            return new(
                OneCClientMatchKind.NotFound,
                null,
                null,
                $"Не найден клиент {fileName} для платформы {normalizedTarget}. Установите сборку, совпадающую по major.minor.release, или добавьте каталог платформы в разделе «Настройки».");
        }

        var fallback = candidates
            .OrderByDescending(static c => c.FromProfileDirectory)
            .ThenByDescending(static c => c.VersionText, OneCPlatformVersionComparer.Instance)
            .ThenBy(static c => IsX86Path(c.FilePath))
            .ThenBy(static c => c.FilePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (fallback is not null)
            return new(OneCClientMatchKind.Exact, fallback.FilePath, fallback.VersionText, null);

        return new(
            OneCClientMatchKind.NotFound,
            null,
            null,
            $"Не найден клиент {fileName}. Укажите каталог платформы в разделе «Настройки» или установите клиент 1С:Предприятия.");
    }

    private Candidate[] CollectCandidates(
        string? platformDirectory,
        string fileName,
        string? normalizedTarget,
        IReadOnlyList<OneCAdministrationToolInfo> tools,
        CancellationToken cancellationToken)
    {
        var candidatesByPath = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(platformDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trimmedDir = platformDirectory.Trim();
            TryAddCandidate(candidatesByPath, trimmedDir, fileName, normalizedTarget, fromProfileDirectory: true);
            TryAddCandidate(candidatesByPath, Path.Combine(trimmedDir, "bin"), fileName, normalizedTarget, fromProfileDirectory: true);
        }

        foreach (var tool in tools)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = Path.GetDirectoryName(tool.FilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                TryAddCandidate(candidatesByPath, dir, fileName, tool.Version, fromProfileDirectory: false);
        }

        if (extraDirectoriesProvider is not null)
        {
            foreach (var dir in extraDirectoriesProvider())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(dir))
                    TryAddCandidate(candidatesByPath, dir, fileName, fallbackVersion: null, fromProfileDirectory: false);
            }
        }

        return candidatesByPath.Values.ToArray();
    }

    private void TryAddCandidate(
        Dictionary<string, Candidate> target,
        string directory,
        string fileName,
        string? fallbackVersion,
        bool fromProfileDirectory)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Path.Combine(directory, fileName));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        if (target.TryGetValue(fullPath, out var existing))
        {
            if (fromProfileDirectory && !existing.FromProfileDirectory)
                target[fullPath] = existing with { FromProfileDirectory = true };
            return;
        }

        if (!SafeFileExists(fullPath))
            return;

        var resolvedVersion = versionResolver(fullPath);
        if (string.IsNullOrWhiteSpace(resolvedVersion))
            resolvedVersion = fallbackVersion;
        Version? parsed = Version.TryParse(resolvedVersion?.Trim(), out var v) ? v : null;
        target[fullPath] = new Candidate(fullPath, resolvedVersion?.Trim(), parsed, fromProfileDirectory);
    }

    private bool SafeFileExists(string path)
    {
        try { return fileExists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { return false; }
    }

    private static bool VersionsEqualExact(Version left, Version right)
    {
        if (left.Major != right.Major || left.Minor != right.Minor || left.Build != right.Build)
            return false;
        if (right.Revision < 0)
            return true;
        return left.Revision == right.Revision;
    }

    private static bool IsX86Path(string path)
        => path.Contains("Program Files (x86)", StringComparison.OrdinalIgnoreCase);

    private sealed record Candidate(string FilePath, string? VersionText, Version? ParsedVersion, bool FromProfileDirectory);
}
