using System.Diagnostics;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class BackupToolLocator(IOneCAdministrationToolInventory toolInventory) : IBackupToolLocator
{
    private readonly IOneCAdministrationToolInventory toolInventory = toolInventory ?? throw new ArgumentNullException(nameof(toolInventory));

    public async Task<BackupToolInventory> DiscoverAsync(
        string? preferredPlatformDirectory,
        string? targetPlatformVersion,
        string? configuredPgDumpPath,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<string> knownPaths = string.IsNullOrWhiteSpace(preferredPlatformDirectory)
            ? []
            : [Path.Combine(preferredPlatformDirectory.Trim(), "ibcmd.exe")];

        var allTools = await toolInventory.GetToolsAsync(knownPaths, cancellationToken).ConfigureAwait(false);
        var ibcmdTools = allTools
            .Where(static t => t.Kind == OneCAdministrationToolKind.Ibcmd)
            .OrderByDescending(static t => t.Version, OneCPlatformVersionComparer.Instance)
            .ThenBy(static t => t.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var (matchedIbcmd, ibcmdWarning) = MatchIbcmd(ibcmdTools, preferredPlatformDirectory, targetPlatformVersion);
        var (pgDumpPath, pgRestorePath, pgVersion) = await Task.Run(
            () => LocatePostgresTools(configuredPgDumpPath, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        return new BackupToolInventory(ibcmdTools, matchedIbcmd, ibcmdWarning, pgDumpPath, pgRestorePath, pgVersion);
    }

    private static (OneCAdministrationToolInfo? Match, string? Warning) MatchIbcmd(
        OneCAdministrationToolInfo[] ibcmdTools,
        string? preferredPlatformDirectory,
        string? targetPlatformVersion)
    {
        if (ibcmdTools.Length == 0)
            return (null, "Утилита ibcmd.exe не найдена на этом компьютере.");

        var normalizedTarget = targetPlatformVersion?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedTarget) && Version.TryParse(normalizedTarget, out var parsedTarget) && parsedTarget.Build >= 0)
        {
            var exact = ibcmdTools
                .Where(t => Version.TryParse(t.Version, out var v)
                    && v.Major == parsedTarget.Major
                    && v.Minor == parsedTarget.Minor
                    && v.Build == parsedTarget.Build
                    && (parsedTarget.Revision < 0 || v.Revision == parsedTarget.Revision))
                .OrderByDescending(t => IsInDirectory(t.FilePath, preferredPlatformDirectory))
                .FirstOrDefault();
            if (exact is not null)
                return (exact, null);

            var family = ibcmdTools
                .Where(t => Version.TryParse(t.Version, out var v)
                    && v.Major == parsedTarget.Major
                    && v.Minor == parsedTarget.Minor
                    && v.Build == parsedTarget.Build)
                .OrderByDescending(static t => t.Version, OneCPlatformVersionComparer.Instance)
                .FirstOrDefault();
            if (family is not null)
                return (family, $"Точная сборка {normalizedTarget} не найдена, будет использована ibcmd {family.VersionText}.");
        }

        if (!string.IsNullOrWhiteSpace(preferredPlatformDirectory))
        {
            var fromDir = ibcmdTools.FirstOrDefault(t => IsInDirectory(t.FilePath, preferredPlatformDirectory));
            if (fromDir is not null)
                return (fromDir, null);
        }

        var latest = ibcmdTools[0];
        var warning = !string.IsNullOrWhiteSpace(normalizedTarget)
            ? $"Сборка {normalizedTarget} не найдена, выбрана доступная ibcmd {latest.VersionText}."
            : null;
        return (latest, warning);
    }

    private static bool IsInDirectory(string filePath, string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;
        var fileDir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(fileDir)) return false;
        var normalized = directory.Trim().TrimEnd('\\', '/');
        return string.Equals(fileDir.TrimEnd('\\', '/'), normalized, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileDir.TrimEnd('\\', '/'), Path.Combine(normalized, "bin"), StringComparison.OrdinalIgnoreCase);
    }

    private static (string? PgDump, string? PgRestore, string? PgVersion) LocatePostgresTools(
        string? configuredPgDumpPath,
        CancellationToken cancellationToken)
    {
        string? pgDump = null;
        string? pgRestore = null;

        if (!string.IsNullOrWhiteSpace(configuredPgDumpPath))
        {
            var trimmed = configuredPgDumpPath.Trim().Trim('"');
            if (File.Exists(trimmed))
            {
                if (trimmed.EndsWith("pg_dump.exe", StringComparison.OrdinalIgnoreCase))
                {
                    pgDump = trimmed;
                    var sibling = Path.Combine(Path.GetDirectoryName(trimmed) ?? string.Empty, "pg_restore.exe");
                    if (File.Exists(sibling)) pgRestore = sibling;
                }
                else if (trimmed.EndsWith("pg_restore.exe", StringComparison.OrdinalIgnoreCase))
                {
                    pgRestore = trimmed;
                    var sibling = Path.Combine(Path.GetDirectoryName(trimmed) ?? string.Empty, "pg_dump.exe");
                    if (File.Exists(sibling)) pgDump = sibling;
                }
            }
            else if (Directory.Exists(trimmed))
            {
                var dumpInDir = Path.Combine(trimmed, "pg_dump.exe");
                var restoreInDir = Path.Combine(trimmed, "pg_restore.exe");
                if (File.Exists(dumpInDir)) pgDump = dumpInDir;
                if (File.Exists(restoreInDir)) pgRestore = restoreInDir;
            }
        }

        if (pgDump is null)
        {
            foreach (var dir in GetPostgresCandidateDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidateDump = Path.Combine(dir, "pg_dump.exe");
                if (File.Exists(candidateDump))
                {
                    pgDump = candidateDump;
                    var candidateRestore = Path.Combine(dir, "pg_restore.exe");
                    if (File.Exists(candidateRestore)) pgRestore = candidateRestore;
                    break;
                }
            }
        }

        string? version = null;
        if (!string.IsNullOrWhiteSpace(pgDump))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(pgDump);
                version = !string.IsNullOrWhiteSpace(info.ProductVersion) ? info.ProductVersion.Trim() : info.FileVersion?.Trim();
            }
            catch (Exception) { }
        }

        return (pgDump, pgRestore, version);
    }

    private static IEnumerable<string> GetPostgresCandidateDirectories()
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRoot(string? programFiles)
        {
            if (string.IsNullOrWhiteSpace(programFiles)) return;
            var pgRoot = Path.Combine(programFiles, "PostgreSQL");
            if (!Directory.Exists(pgRoot)) return;
            try
            {
                // Prefer highest version number first (18, 17, 16, 15, ...).
                var versionDirs = Directory.EnumerateDirectories(pgRoot)
                    .OrderByDescending(static d =>
                    {
                        var name = Path.GetFileName(d);
                        return Version.TryParse(name, out var v) ? v
                            : int.TryParse(name, out var major) ? new Version(major, 0)
                            : new Version(0, 0);
                    });
                foreach (var vDir in versionDirs)
                {
                    var bin = Path.Combine(vDir, "bin");
                    if (Directory.Exists(bin) && seen.Add(bin))
                        dirs.Add(bin);
                }
            }
            catch (Exception) { }
        }

        AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        AddRoot(Environment.GetEnvironmentVariable("ProgramW6432"));
        AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

        var envPath = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            foreach (var part in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Directory.Exists(part) && seen.Add(part))
                    dirs.Add(part);
            }
        }

        return dirs;
    }
}
