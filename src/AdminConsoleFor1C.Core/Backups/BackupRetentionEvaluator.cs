using System.Globalization;

namespace AdminConsoleFor1C.Core.Backups;

public sealed record BackupRetentionCandidate(
    string FilePath,
    BackupArtifactFormat Format,
    DateTimeOffset TimestampUtc,
    long SizeBytes);

public static class BackupRetentionEvaluator
{
    public static bool TryParseManagedArtifactFileName(
        string? fileName,
        string infobaseName,
        out BackupArtifactFormat format,
        out DateTimeOffset timestampUtc)
    {
        format = BackupArtifactFormat.Unknown;
        timestampUtc = default;

        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(infobaseName))
            return false;

        var leaf = Path.GetFileName(fileName.Trim());
        format = BackupCommandBuilder.DetectArtifactFormat(leaf);
        if (format == BackupArtifactFormat.Unknown)
            return false;

        var ext = Path.GetExtension(leaf);
        var stem = leaf[..^ext.Length];
        var expectedPrefix = BackupCommandBuilder.SanitizeFileNamePart(infobaseName) + "_";
        if (!stem.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var stampPart = stem[expectedPrefix.Length..];
        if (stampPart.Length != 15)
            return false;

        if (!DateTime.TryParseExact(
            stampPart,
            "yyyyMMdd_HHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var parsedLocal))
        {
            return false;
        }

        timestampUtc = new DateTimeOffset(parsedLocal).ToUniversalTime();
        return true;
    }

    public static IReadOnlyList<BackupRetentionCandidate> SelectExpiredCandidates(
        IReadOnlyList<BackupRetentionCandidate> candidates,
        BackupRetentionPolicy? policy,
        ISet<string>? protectedPaths,
        DateTimeOffset nowUtc)
    {
        if (candidates is null || candidates.Count == 0 || policy is null)
            return [];

        var normalized = policy.Normalize();
        if (!normalized.IsEnabled)
            return [];

        var protectedSet = protectedPaths is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(protectedPaths, StringComparer.OrdinalIgnoreCase);

        var minKeep = Math.Max(1, normalized.MinimumCopiesToKeep);
        var expired = new List<BackupRetentionCandidate>();

        // Evaluate each artifact format independently so SqlAndDt keeps N SQL backups AND N .dt dumps.
        foreach (var group in candidates
            .Where(static c => c.Format != BackupArtifactFormat.Unknown && !string.IsNullOrWhiteSpace(c.FilePath))
            .GroupBy(static c => c.Format))
        {
            var distinct = group
                .GroupBy(static c => c.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(static g => g.OrderByDescending(static x => x.TimestampUtc).First())
                .OrderByDescending(static c => c.TimestampUtc)
                .ThenByDescending(static c => c.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distinct.Count <= minKeep)
                continue;

            if (normalized.Kind == BackupRetentionKind.KeepLastCount)
            {
                var keepCount = Math.Max(minKeep, normalized.KeepCount);
                for (var i = keepCount; i < distinct.Count; i++)
                {
                    if (!protectedSet.Contains(distinct[i].FilePath))
                        expired.Add(distinct[i]);
                }
            }
            else if (normalized.Kind == BackupRetentionKind.KeepDays)
            {
                var cutoffUtc = nowUtc.ToUniversalTime().AddDays(-normalized.KeepDays);
                for (var i = minKeep; i < distinct.Count; i++)
                {
                    if (distinct[i].TimestampUtc < cutoffUtc && !protectedSet.Contains(distinct[i].FilePath))
                        expired.Add(distinct[i]);
                }
            }
        }

        return expired
            .OrderBy(static c => c.TimestampUtc)
            .ThenBy(static c => c.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
