using System.Text;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Core.Backups;

public static class BackupEventLogFormatter
{
    public const string EventSourceName = "AdminConsoleFor1C";
    public const string FallbackEventSourceName = "Application";

    // Event IDs kept within 1..1000 so Windows EventCreate.exe renders descriptions cleanly without extra message DLLs.
    public const int BackupSucceededEventId = 101;
    public const int BackupWarningOrCancelledEventId = 102;
    public const int BackupFailedEventId = 103;
    public const int RestoreSucceededEventId = 110;
    public const int RestoreFailedEventId = 111;
    public const int RetentionWarningEventId = 120;
    public const int TestEventId = 199;

    private const int MaxMessageLength = 16000;

    public static (int EventId, BackupEventLogSeverity Severity, string Message) Format(BackupHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var isRestore = string.Equals(entry.Trigger, "Восстановление", StringComparison.OrdinalIgnoreCase);
        var hasRetentionWarnings = entry.Retention is { HasWarnings: true };
        var hasStepWarnings = entry.Steps.Any(static s => s.Status == BackupStepStatus.Warning);

        int eventId;
        BackupEventLogSeverity severity;

        if (isRestore)
        {
            if (entry.Status == BackupRunStatus.Succeeded)
            {
                eventId = RestoreSucceededEventId;
                severity = BackupEventLogSeverity.Information;
            }
            else if (entry.Status == BackupRunStatus.Cancelled)
            {
                eventId = BackupWarningOrCancelledEventId;
                severity = BackupEventLogSeverity.Warning;
            }
            else
            {
                eventId = RestoreFailedEventId;
                severity = BackupEventLogSeverity.Error;
            }
        }
        else
        {
            switch (entry.Status)
            {
                case BackupRunStatus.Succeeded when hasRetentionWarnings || hasStepWarnings:
                    eventId = hasRetentionWarnings ? RetentionWarningEventId : BackupWarningOrCancelledEventId;
                    severity = BackupEventLogSeverity.Warning;
                    break;
                case BackupRunStatus.Succeeded:
                    eventId = BackupSucceededEventId;
                    severity = BackupEventLogSeverity.Information;
                    break;
                case BackupRunStatus.Cancelled:
                    eventId = BackupWarningOrCancelledEventId;
                    severity = BackupEventLogSeverity.Warning;
                    break;
                default:
                    eventId = BackupFailedEventId;
                    severity = BackupEventLogSeverity.Error;
                    break;
            }
        }

        var sb = new StringBuilder();
        var title = isRestore ? "Восстановление информационной базы 1С" : "Резервное копирование информационной базы 1С";
        sb.AppendLine(title);
        if (!string.IsNullOrWhiteSpace(entry.JobName))
            sb.AppendLine($"Задание: {entry.JobName}");
        sb.AppendLine($"Информационная база: {entry.InfobaseName}");
        sb.AppendLine($"Сервер 1С: {entry.ServerName} ({entry.PlatformVersion})");
        sb.AppendLine($"СУБД: {BackupCommandBuilder.FormatDbmsDisplayName(entry.DbmsKind)} ({entry.DbServer ?? "-"} / {entry.DbName ?? "-"})");
        sb.AppendLine($"Запуск: {entry.Trigger} · Режим: {entry.Mode}");
        sb.AppendLine($"Статус: {entry.Status} - {entry.StatusSummary}");
        sb.AppendLine($"Длительность: {FormatDuration(entry.Duration)} · Размер: {BackupCommandBuilder.FormatByteSize(entry.TotalSizeBytes > 0 ? entry.TotalSizeBytes : null)}");

        if (entry.Artifacts.Count > 0)
        {
            sb.AppendLine("Файлы:");
            foreach (var artifact in entry.Artifacts)
            {
                var verified = artifact.Verified ? ", проверен" : string.Empty;
                sb.AppendLine($"- {artifact.FormatLabel}: {artifact.FilePath} ({artifact.SizeText}{verified})");
            }
        }

        if (entry.Retention is { } retention)
        {
            sb.AppendLine($"Ротация: удалено {retention.DeletedCount}, освобождено {BackupCommandBuilder.FormatByteSize(retention.FreedBytes)}");
            foreach (var warning in retention.Warnings)
                sb.AppendLine($"Предупреждение ротации: {warning}");
        }

        var message = SecretRedactor.RedactCommandLineSecrets(sb.ToString().TrimEnd());
        if (message.Length > MaxMessageLength)
            message = message[..MaxMessageLength] + Environment.NewLine + "...";

        return (eventId, severity, message);
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours} ч {duration.Minutes} мин";
        if (duration.TotalMinutes >= 1)
            return $"{(int)duration.TotalMinutes} мин {duration.Seconds} с";
        return $"{Math.Max(1, (int)Math.Round(duration.TotalSeconds))} с";
    }
}
