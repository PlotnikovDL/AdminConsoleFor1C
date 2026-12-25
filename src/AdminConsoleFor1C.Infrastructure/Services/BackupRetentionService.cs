using System.Diagnostics;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class BackupRetentionService(IBackupHistoryStore historyStore) : IBackupRetentionService
{
    private readonly IBackupHistoryStore historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));

    public Task<BackupRetentionSummary> ApplyRetentionAsync(
        BackupHistoryEntry completedEntry,
        BackupRetentionPolicy policy,
        Action<string>? appendLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(completedEntry);
        ArgumentNullException.ThrowIfNull(policy);

        return Task.Run(() => ApplyRetentionCore(completedEntry, policy.Normalize(), appendLog, cancellationToken), cancellationToken);
    }

    private BackupRetentionSummary ApplyRetentionCore(
        BackupHistoryEntry completedEntry,
        BackupRetentionPolicy policy,
        Action<string>? appendLog,
        CancellationToken cancellationToken)
    {
        if (!policy.IsEnabled || completedEntry.Status != BackupRunStatus.Succeeded || completedEntry.Artifacts.Count == 0)
            return new BackupRetentionSummary();

        var protectedPaths = new HashSet<string>(
            completedEntry.Artifacts.Select(static a => a.FilePath),
            StringComparer.OrdinalIgnoreCase);

        var candidatesByPath = new Dictionary<string, BackupRetentionCandidate>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var targetDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Collect tracked artifacts from backup history for this job/infobase.
        var allHistory = historyStore.Load();
        foreach (var hist in allHistory)
        {
            if (hist.Status != BackupRunStatus.Succeeded)
                continue;
            if (string.Equals(hist.Trigger, "Восстановление", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!MatchesRetentionScope(completedEntry, hist))
                continue;

            foreach (var artifact in hist.Artifacts)
            {
                if (artifact.DeletedByRetention || string.IsNullOrWhiteSpace(artifact.FilePath))
                    continue;
                if (!BackupRetentionEvaluator.TryParseManagedArtifactFileName(
                    artifact.FilePath,
                    completedEntry.InfobaseName,
                    out var parsedFormat,
                    out var parsedTs))
                {
                    continue;
                }

                var format = artifact.Format != BackupArtifactFormat.Unknown ? artifact.Format : parsedFormat;
                candidatesByPath[artifact.FilePath] = new BackupRetentionCandidate(
                    artifact.FilePath,
                    format,
                    parsedTs,
                    artifact.SizeBytes ?? 0L);

                var dir = Path.GetDirectoryName(artifact.FilePath);
                if (!string.IsNullOrWhiteSpace(dir))
                    targetDirectories.Add(dir);
            }
        }

        // 2. Include current run's artifacts and scan their directories so rotation continues cleanly even beyond 500 history entries.
        foreach (var artifact in completedEntry.Artifacts)
        {
            if (string.IsNullOrWhiteSpace(artifact.FilePath))
                continue;
            if (BackupRetentionEvaluator.TryParseManagedArtifactFileName(
                artifact.FilePath,
                completedEntry.InfobaseName,
                out var parsedFormat,
                out var parsedTs))
            {
                candidatesByPath[artifact.FilePath] = new BackupRetentionCandidate(
                    artifact.FilePath,
                    artifact.Format != BackupArtifactFormat.Unknown ? artifact.Format : parsedFormat,
                    parsedTs,
                    artifact.SizeBytes ?? 0L);
            }

            var dir = Path.GetDirectoryName(artifact.FilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                targetDirectories.Add(dir);
        }

        foreach (var dir in targetDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScanManagedArtifactsInDirectory(dir, completedEntry.InfobaseName, candidatesByPath);
        }

        var expired = BackupRetentionEvaluator.SelectExpiredCandidates(
            candidatesByPath.Values.ToArray(),
            policy,
            protectedPaths,
            DateTimeOffset.UtcNow);

        var deletedPaths = new List<string>();
        var deletedPathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long freedBytes = 0;

        foreach (var item in expired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(item.FilePath);
                if (!info.Exists)
                {
                    if (item.Format == BackupArtifactFormat.MsSqlBak && !item.FilePath.StartsWith(@"\\", StringComparison.Ordinal))
                    {
                        var warn = $"Ротация пропустила «{item.FilePath}»: файл не виден с этого ПК (возможно, это локальный путь на удалённом сервере MS SQL - для автоочистки используйте общую UNC-шару или очистку на стороне SQL Server).";
                        warnings.Add(warn);
                        appendLog?.Invoke(warn);
                    }
                    else
                    {
                        // File already removed manually; mark as deleted in history without warning.
                        deletedPathSet.Add(item.FilePath);
                    }
                    continue;
                }

                var size = info.Length;
                info.Delete();
                deletedPaths.Add(item.FilePath);
                deletedPathSet.Add(item.FilePath);
                freedBytes += size;
                appendLog?.Invoke($"Ротация: удалён устаревший файл «{item.FilePath}» ({BackupCommandBuilder.FormatByteSize(size)}).");
            }
            catch (UnauthorizedAccessException ex)
            {
                var hint = item.Format == BackupArtifactFormat.MsSqlBak
                    ? " Для автоочистки копий MS SQL используйте общую UNC-шару с правами записи или очистку на стороне SQL Server."
                    : string.Empty;
                var warn = $"Ротация не смогла удалить «{item.FilePath}»: нет прав доступа ({ex.Message}).{hint}";
                warnings.Add(warn);
                appendLog?.Invoke(warn);
            }
            catch (IOException ex)
            {
                var warn = $"Ротация не смогла удалить «{item.FilePath}»: {ex.Message}";
                warnings.Add(warn);
                appendLog?.Invoke(warn);
            }
        }

        if (deletedPathSet.Count > 0)
            MarkArtifactsDeletedInHistory(allHistory, deletedPathSet);

        return new BackupRetentionSummary
        {
            EvaluatedCount = candidatesByPath.Count,
            DeletedPaths = deletedPaths,
            FreedBytes = freedBytes,
            Warnings = warnings
        };
    }

    private static bool MatchesRetentionScope(BackupHistoryEntry current, BackupHistoryEntry historical)
    {
        if (current.JobId is { } jobId && jobId != Guid.Empty && historical.JobId is { } histJobId && histJobId != Guid.Empty)
            return jobId == histJobId;

        return string.Equals(current.InfobaseKey, historical.InfobaseKey, StringComparison.OrdinalIgnoreCase);
    }

    private static void ScanManagedArtifactsInDirectory(
        string directory,
        string infobaseName,
        Dictionary<string, BackupRetentionCandidate> candidatesByPath)
    {
        try
        {
            if (!Directory.Exists(directory))
                return;

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (!BackupRetentionEvaluator.TryParseManagedArtifactFileName(file, infobaseName, out var format, out var ts))
                    continue;
                if (candidatesByPath.ContainsKey(file))
                    continue;

                var info = new FileInfo(file);
                candidatesByPath[file] = new BackupRetentionCandidate(file, format, ts, info.Exists ? info.Length : 0L);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"BackupRetentionService scan skipped '{directory}': {ex.Message}");
        }
    }

    private void MarkArtifactsDeletedInHistory(
        IReadOnlyList<BackupHistoryEntry> entries,
        HashSet<string> deletedPathSet)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in entries)
        {
            var changed = false;
            var updatedArtifacts = new BackupArtifactInfo[entry.Artifacts.Count];
            for (var i = 0; i < entry.Artifacts.Count; i++)
            {
                var a = entry.Artifacts[i];
                if (!a.DeletedByRetention && deletedPathSet.Contains(a.FilePath))
                {
                    updatedArtifacts[i] = a with { DeletedByRetention = true, DeletedAtUtc = now };
                    changed = true;
                }
                else
                {
                    updatedArtifacts[i] = a;
                }
            }

            if (changed)
                historyStore.Update(entry with { Artifacts = updatedArtifacts });
        }
    }
}
