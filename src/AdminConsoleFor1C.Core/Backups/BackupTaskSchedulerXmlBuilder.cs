using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace AdminConsoleFor1C.Core.Backups;

public static partial class BackupTaskSchedulerXmlBuilder
{
    public const string TaskFolderName = "AdminConsoleFor1C";
    public const string TaskFolderPath = "\\" + TaskFolderName;
    public const string BackupRunModeArgument = "--backup-run";

    private static readonly XNamespace TaskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static string BuildTaskName(string? infobaseName, Guid jobId)
    {
        var safeBase = SanitizeTaskNameToken(infobaseName);
        if (safeBase.Length > 48)
            safeBase = safeBase[..48].TrimEnd('-', '_');
        if (string.IsNullOrWhiteSpace(safeBase))
            safeBase = "infobase";

        var shortId = (jobId == Guid.Empty ? Guid.NewGuid() : jobId).ToString("N")[..8];
        return $"{TaskFolderPath}\\Backup-{safeBase}-{shortId}";
    }

    public static bool IsManagedTaskPath(string? taskPath)
    {
        if (string.IsNullOrWhiteSpace(taskPath))
            return false;

        var trimmed = taskPath.Trim();
        if (!trimmed.StartsWith(TaskFolderPath + "\\", StringComparison.OrdinalIgnoreCase))
            return false;

        var leaf = trimmed[(TaskFolderPath.Length + 1)..];
        if (leaf.Length is 0 or > 120)
            return false;
        if (leaf.Contains('\\') || leaf.Contains('/') || leaf.Contains("..", StringComparison.Ordinal))
            return false;

        return ManagedTaskLeafRegex().IsMatch(leaf);
    }

    public static string ExtractTaskLeafName(string taskPath)
    {
        if (!IsManagedTaskPath(taskPath))
            throw new ArgumentException("Указано недопустимое имя задачи Планировщика Windows (разрешена только папка \\AdminConsoleFor1C).", nameof(taskPath));

        return taskPath.Trim()[(TaskFolderPath.Length + 1)..];
    }

    public static string BuildArguments(Guid jobId, string trigger = "scheduled")
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("Идентификатор задания не может быть пустым.", nameof(jobId));
        var normalizedTrigger = string.Equals(trigger, "manual", StringComparison.OrdinalIgnoreCase) ? "manual" : "scheduled";
        return $"{BackupRunModeArgument} --job-id {jobId:D} --trigger {normalizedTrigger}";
    }

    public static string BuildTaskXml(
        BackupJobProfile job,
        string executablePath,
        string userId,
        int commandTimeoutMinutes = 60,
        DateTimeOffset? startBoundaryAnchor = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Укажите путь к AdminConsoleFor1C.App.exe.", nameof(executablePath));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("Укажите учётную запись Windows для задачи Планировщика.", nameof(userId));

        var normalized = job.Normalize();
        var schedule = normalized.Schedule;
        if (!schedule.IsScheduled)
            throw new InvalidOperationException("Нельзя сформировать XML Планировщика Windows для задания с режимом «Только вручную».");

        var exeFullPath = Path.GetFullPath(executablePath.Trim());
        var workingDirectory = Path.GetDirectoryName(exeFullPath) ?? string.Empty;
        var anchorDate = (startBoundaryAnchor ?? DateTimeOffset.Now).Date;
        var boundary = new DateTime(anchorDate.Year, anchorDate.Month, anchorDate.Day, schedule.Hour, schedule.Minute, 0, DateTimeKind.Unspecified);
        var startBoundaryText = boundary.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

        var totalLimitMinutes = Math.Clamp(commandTimeoutMinutes, 1, 1440) + 30;
        var limitDuration = XmlConvert.ToString(TimeSpan.FromMinutes(totalLimitMinutes));

        var triggerElement = BuildCalendarTrigger(schedule, startBoundaryText);
        var logonTypeText = schedule.LogonMode == BackupSchedulerLogonMode.StoredPassword
            ? "Password"
            : "InteractiveToken";
        var runLevelText = schedule.RunWithHighestPrivileges
            ? "HighestAvailable"
            : "LeastPrivilege";

        var description = $"Резервное копирование 1С: {normalized.Name} ({normalized.Target.InfobaseName} · {normalized.Target.ServerName})";

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(TaskNs + "Task",
                new XAttribute("version", "1.4"),
                new XElement(TaskNs + "RegistrationInfo",
                    new XElement(TaskNs + "Author", userId.Trim()),
                    new XElement(TaskNs + "Description", description),
                    new XElement(TaskNs + "URI", normalized.EffectiveTaskName)),
                new XElement(TaskNs + "Triggers", triggerElement),
                new XElement(TaskNs + "Principals",
                    new XElement(TaskNs + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(TaskNs + "UserId", userId.Trim()),
                        new XElement(TaskNs + "LogonType", logonTypeText),
                        new XElement(TaskNs + "RunLevel", runLevelText))),
                new XElement(TaskNs + "Settings",
                    new XElement(TaskNs + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(TaskNs + "DisallowStartIfOnBatteries", "false"),
                    new XElement(TaskNs + "StopIfGoingOnBatteries", "false"),
                    new XElement(TaskNs + "AllowHardTerminate", "true"),
                    new XElement(TaskNs + "StartWhenAvailable", schedule.StartWhenAvailable ? "true" : "false"),
                    new XElement(TaskNs + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(TaskNs + "IdleSettings",
                        new XElement(TaskNs + "StopOnIdleEnd", "false"),
                        new XElement(TaskNs + "RestartOnIdle", "false")),
                    new XElement(TaskNs + "AllowStartOnDemand", "true"),
                    new XElement(TaskNs + "Enabled", normalized.Enabled ? "true" : "false"),
                    new XElement(TaskNs + "Hidden", "false"),
                    new XElement(TaskNs + "RunOnlyIfIdle", "false"),
                    new XElement(TaskNs + "DisallowStartOnRemoteAppSession", "false"),
                    new XElement(TaskNs + "UseUnifiedSchedulingEngine", "true"),
                    new XElement(TaskNs + "WakeToRun", schedule.WakeToRun ? "true" : "false"),
                    new XElement(TaskNs + "ExecutionTimeLimit", limitDuration),
                    new XElement(TaskNs + "Priority", "7")),
                new XElement(TaskNs + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(TaskNs + "Exec",
                        new XElement(TaskNs + "Command", exeFullPath),
                        new XElement(TaskNs + "Arguments", BuildArguments(normalized.Id, "scheduled")),
                        new XElement(TaskNs + "WorkingDirectory", workingDirectory)))));

        var sb = new StringBuilder();
        using (var writer = XmlWriter.Create(sb, new XmlWriterSettings
        {
            Indent = true,
            OmitXmlDeclaration = false,
            Encoding = Encoding.Unicode
        }))
        {
            doc.Save(writer);
        }

        return sb.ToString();
    }

    public static string FormatScheduleSummary(BackupScheduleConfig? schedule)
    {
        if (schedule is null || schedule.Kind == BackupScheduleKind.Manual)
            return "Только вручную";

        var normalized = schedule.Normalize();
        return normalized.Kind switch
        {
            BackupScheduleKind.Daily => $"Ежедневно, {normalized.TimeText}",
            BackupScheduleKind.Weekly => $"{FormatDaysOfWeek(normalized.DaysOfWeek)}, {normalized.TimeText}",
            BackupScheduleKind.Monthly => $"{normalized.DayOfMonth}-го числа, {normalized.TimeText}",
            _ => "Только вручную"
        };
    }

    public static string FormatDaysOfWeek(BackupScheduleDaysOfWeek days)
    {
        if (days == BackupScheduleDaysOfWeek.All)
            return "Ежедневно";
        if (days == BackupScheduleDaysOfWeek.Workdays)
            return "Пн-Пт";

        var names = new List<string>(7);
        if (days.HasFlag(BackupScheduleDaysOfWeek.Monday)) names.Add("Пн");
        if (days.HasFlag(BackupScheduleDaysOfWeek.Tuesday)) names.Add("Вт");
        if (days.HasFlag(BackupScheduleDaysOfWeek.Wednesday)) names.Add("Ср");
        if (days.HasFlag(BackupScheduleDaysOfWeek.Thursday)) names.Add("Чт");
        if (days.HasFlag(BackupScheduleDaysOfWeek.Friday)) names.Add("Пт");
        if (days.HasFlag(BackupScheduleDaysOfWeek.Saturday)) names.Add("Сб");
        if (days.HasFlag(BackupScheduleDaysOfWeek.Sunday)) names.Add("Вс");
        return names.Count == 0 ? "Вс" : string.Join(", ", names);
    }

    private static XElement BuildCalendarTrigger(BackupScheduleConfig schedule, string startBoundaryText)
    {
        var trigger = new XElement(TaskNs + "CalendarTrigger",
            new XElement(TaskNs + "StartBoundary", startBoundaryText),
            new XElement(TaskNs + "Enabled", "true"));

        switch (schedule.Kind)
        {
            case BackupScheduleKind.Daily:
                trigger.Add(new XElement(TaskNs + "ScheduleByDay",
                    new XElement(TaskNs + "DaysInterval", "1")));
                break;

            case BackupScheduleKind.Weekly:
                var daysElement = new XElement(TaskNs + "DaysOfWeek");
                var days = schedule.DaysOfWeek == BackupScheduleDaysOfWeek.None
                    ? BackupScheduleDaysOfWeek.Sunday
                    : schedule.DaysOfWeek;
                if (days.HasFlag(BackupScheduleDaysOfWeek.Monday)) daysElement.Add(new XElement(TaskNs + "Monday"));
                if (days.HasFlag(BackupScheduleDaysOfWeek.Tuesday)) daysElement.Add(new XElement(TaskNs + "Tuesday"));
                if (days.HasFlag(BackupScheduleDaysOfWeek.Wednesday)) daysElement.Add(new XElement(TaskNs + "Wednesday"));
                if (days.HasFlag(BackupScheduleDaysOfWeek.Thursday)) daysElement.Add(new XElement(TaskNs + "Thursday"));
                if (days.HasFlag(BackupScheduleDaysOfWeek.Friday)) daysElement.Add(new XElement(TaskNs + "Friday"));
                if (days.HasFlag(BackupScheduleDaysOfWeek.Saturday)) daysElement.Add(new XElement(TaskNs + "Saturday"));
                if (days.HasFlag(BackupScheduleDaysOfWeek.Sunday)) daysElement.Add(new XElement(TaskNs + "Sunday"));
                trigger.Add(new XElement(TaskNs + "ScheduleByWeek",
                    daysElement,
                    new XElement(TaskNs + "WeeksInterval", "1")));
                break;

            case BackupScheduleKind.Monthly:
                trigger.Add(new XElement(TaskNs + "ScheduleByMonth",
                    new XElement(TaskNs + "DaysOfMonth",
                        new XElement(TaskNs + "Day", schedule.DayOfMonth.ToString(CultureInfo.InvariantCulture))),
                    new XElement(TaskNs + "Months",
                        new XElement(TaskNs + "January"),
                        new XElement(TaskNs + "February"),
                        new XElement(TaskNs + "March"),
                        new XElement(TaskNs + "April"),
                        new XElement(TaskNs + "May"),
                        new XElement(TaskNs + "June"),
                        new XElement(TaskNs + "July"),
                        new XElement(TaskNs + "August"),
                        new XElement(TaskNs + "September"),
                        new XElement(TaskNs + "October"),
                        new XElement(TaskNs + "November"),
                        new XElement(TaskNs + "December"))));
                break;
        }

        return trigger;
    }

    private static string SanitizeTaskNameToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "infobase";

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.')
                sb.Append(ch);
            else
                sb.Append('_');
        }

        var token = sb.ToString().Trim('.', '_', '-');
        return string.IsNullOrWhiteSpace(token) ? "infobase" : token;
    }

    [GeneratedRegex(@"^[\p{L}\p{Nd}_.\-]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ManagedTaskLeafRegex();
}
