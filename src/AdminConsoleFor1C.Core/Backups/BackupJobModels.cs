using System.Globalization;
using System.Text.Json.Serialization;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Core.Backups;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupScheduleKind
{
    Manual = 0,
    Daily = 1,
    Weekly = 2,
    Monthly = 3
}

[Flags]
public enum BackupScheduleDaysOfWeek
{
    None = 0,
    Monday = 1 << 0,
    Tuesday = 1 << 1,
    Wednesday = 1 << 2,
    Thursday = 1 << 3,
    Friday = 1 << 4,
    Saturday = 1 << 5,
    Sunday = 1 << 6,
    Workdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    All = Workdays | Saturday | Sunday
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupSchedulerLogonMode
{
    InteractiveToken = 0,
    StoredPassword = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupRetentionKind
{
    None = 0,
    KeepLastCount = 1,
    KeepDays = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupScheduledTaskStatus
{
    NotRegistered = 0,
    Ready = 1,
    Running = 2,
    Disabled = 3,
    Queued = 4,
    Unknown = 5,
    Error = 6
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupEventLogSeverity
{
    Information = 0,
    Warning = 1,
    Error = 2
}

public sealed record BackupScheduleConfig
{
    public BackupScheduleKind Kind { get; init; } = BackupScheduleKind.Daily;
    public int Hour { get; init; } = 3;
    public int Minute { get; init; }
    public BackupScheduleDaysOfWeek DaysOfWeek { get; init; } = BackupScheduleDaysOfWeek.Sunday;
    public int DayOfMonth { get; init; } = 1;
    public BackupSchedulerLogonMode LogonMode { get; init; } = BackupSchedulerLogonMode.StoredPassword;
    public bool RunWithHighestPrivileges { get; init; }
    public bool StartWhenAvailable { get; init; } = true;
    public bool WakeToRun { get; init; }

    [JsonIgnore]
    public bool IsScheduled => Kind != BackupScheduleKind.Manual;

    [JsonIgnore]
    public string TimeText => string.Create(CultureInfo.InvariantCulture, $"{Math.Clamp(Hour, 0, 23):D2}:{Math.Clamp(Minute, 0, 59):D2}");

    [JsonIgnore]
    public string SummaryText => BackupTaskSchedulerXmlBuilder.FormatScheduleSummary(this);

    public BackupScheduleConfig Normalize()
    {
        var kind = Enum.IsDefined(Kind) ? Kind : BackupScheduleKind.Manual;
        var days = DaysOfWeek & BackupScheduleDaysOfWeek.All;
        if (kind == BackupScheduleKind.Weekly && days == BackupScheduleDaysOfWeek.None)
            days = BackupScheduleDaysOfWeek.Sunday;

        return new BackupScheduleConfig
        {
            Kind = kind,
            Hour = Math.Clamp(Hour, 0, 23),
            Minute = Math.Clamp(Minute, 0, 59),
            DaysOfWeek = days,
            DayOfMonth = Math.Clamp(DayOfMonth, 1, 28),
            LogonMode = Enum.IsDefined(LogonMode) ? LogonMode : BackupSchedulerLogonMode.StoredPassword,
            RunWithHighestPrivileges = RunWithHighestPrivileges,
            StartWhenAvailable = StartWhenAvailable,
            WakeToRun = WakeToRun
        };
    }
}

public sealed record BackupRetentionPolicy
{
    public const int DefaultKeepCount = 7;
    public const int MinKeepCount = 1;
    public const int MaxKeepCount = 365;

    public const int DefaultKeepDays = 14;
    public const int MinKeepDays = 1;
    public const int MaxKeepDays = 3650;

    public BackupRetentionKind Kind { get; init; } = BackupRetentionKind.KeepLastCount;
    public int KeepCount { get; init; } = DefaultKeepCount;
    public int KeepDays { get; init; } = DefaultKeepDays;
    public int MinimumCopiesToKeep { get; init; } = 1;

    [JsonIgnore]
    public bool IsEnabled => Kind != BackupRetentionKind.None;

    [JsonIgnore]
    public string DisplayText => Kind switch
    {
        BackupRetentionKind.KeepLastCount => FormatCopiesCount(Math.Clamp(KeepCount, MinKeepCount, MaxKeepCount)),
        BackupRetentionKind.KeepDays => FormatDaysCount(Math.Clamp(KeepDays, MinKeepDays, MaxKeepDays)),
        _ => "Без удаления"
    };

    public BackupRetentionPolicy Normalize() => new()
    {
        Kind = Enum.IsDefined(Kind) ? Kind : BackupRetentionKind.None,
        KeepCount = KeepCount <= 0 ? DefaultKeepCount : Math.Clamp(KeepCount, MinKeepCount, MaxKeepCount),
        KeepDays = KeepDays <= 0 ? DefaultKeepDays : Math.Clamp(KeepDays, MinKeepDays, MaxKeepDays),
        MinimumCopiesToKeep = MinimumCopiesToKeep <= 0 ? 1 : Math.Clamp(MinimumCopiesToKeep, 1, MaxKeepCount)
    };

    public static string FormatCopiesCount(int count)
    {
        var mod100 = Math.Abs(count) % 100;
        var mod10 = mod100 % 10;
        var noun = mod100 is >= 11 and <= 14
            ? "копий"
            : mod10 == 1
                ? "копия"
                : mod10 is >= 2 and <= 4
                    ? "копии"
                    : "копий";
        return $"{count} {noun}";
    }

    public static string FormatDaysCount(int days)
    {
        var mod100 = Math.Abs(days) % 100;
        var mod10 = mod100 % 10;
        var noun = mod100 is >= 11 and <= 14
            ? "дней"
            : mod10 == 1
                ? "день"
                : mod10 is >= 2 and <= 4
                    ? "дня"
                    : "дней";
        return $"{days} {noun}";
    }
}

public sealed record BackupJobTargetSnapshot
{
    public Guid ServerConnectionId { get; init; }
    public required string ServerName { get; init; }
    public string Host { get; init; } = "localhost";
    public int AgentPort { get; init; } = 1540;
    public int RasPort { get; init; } = 1545;
    public OneCRasConnectionMode RasMode { get; init; } = OneCRasConnectionMode.LocalManaged;
    public string PlatformVersion { get; init; } = string.Empty;
    public string PlatformDirectory { get; init; } = string.Empty;
    public required string ClusterUuid { get; init; }
    public required string ClusterName { get; init; }
    public required string InfobaseUuid { get; init; }
    public required string InfobaseName { get; init; }
    public string? Dbms { get; init; }
    public BackupDbmsKind DbmsKind { get; init; }
    public string? DbServer { get; init; }
    public string? DbName { get; init; }
    public string? DbUser { get; init; }

    [JsonIgnore]
    public string InfobaseKey => $"{ServerConnectionId:N}|{ClusterUuid.ToUpperInvariant()}|{InfobaseUuid.ToUpperInvariant()}";

    public static BackupJobTargetSnapshot FromLive(
        OneCServerConnectionProfile profile,
        OneCClusterInfo cluster,
        OneCInfobaseSummaryInfo infobase)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(infobase);

        var dbmsKind = BackupCommandBuilder.ParseDbmsKind(infobase.Dbms);
        return new BackupJobTargetSnapshot
        {
            ServerConnectionId = profile.Id,
            ServerName = profile.Name,
            Host = profile.Host,
            AgentPort = profile.AgentPort,
            RasPort = profile.RasPort,
            RasMode = profile.RasMode,
            PlatformVersion = profile.PlatformVersion,
            PlatformDirectory = profile.PlatformDirectory,
            ClusterUuid = cluster.Uuid,
            ClusterName = cluster.NameText,
            InfobaseUuid = infobase.Uuid,
            InfobaseName = infobase.NameText,
            Dbms = infobase.Dbms,
            DbmsKind = dbmsKind,
            DbServer = infobase.DbServer,
            DbName = infobase.DbName,
            DbUser = infobase.DbUser
        };
    }

    public OneCServerConnectionProfile ToFallbackProfile() => new()
    {
        Id = ServerConnectionId == Guid.Empty ? Guid.NewGuid() : ServerConnectionId,
        Name = ServerName,
        Host = string.IsNullOrWhiteSpace(Host) ? "localhost" : Host,
        AgentPort = AgentPort is > 0 and <= 65535 ? AgentPort : 1540,
        RasPort = RasPort is > 0 and <= 65535 ? RasPort : 1545,
        RasMode = RasMode,
        PlatformVersion = PlatformVersion,
        PlatformDirectory = PlatformDirectory
    };

    public OneCClusterInfo ToFallbackCluster() => new()
    {
        Uuid = ClusterUuid,
        Name = ClusterName,
        Host = Host,
        Port = AgentPort
    };

    public OneCInfobaseSummaryInfo ToFallbackInfobase() => new()
    {
        Uuid = InfobaseUuid,
        Name = InfobaseName,
        Dbms = Dbms,
        DbServer = DbServer,
        DbName = DbName,
        DbUser = DbUser,
        HasDetailedInfo = !string.IsNullOrWhiteSpace(DbServer) && !string.IsNullOrWhiteSpace(DbName)
    };
}

// Saved backup job profile stored in %AppData%\AdminConsoleFor1C\backup-jobs.json.
// Passwords are never stored here; they live exclusively in Windows DPAPI credential stores.
public sealed record BackupJobProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public bool Enabled { get; init; } = true;
    public required BackupJobTargetSnapshot Target { get; init; }
    public BackupMode Mode { get; init; } = BackupMode.SqlOnly;
    public string? SqlDestinationDirectory { get; init; }
    public string? DtDestinationDirectory { get; init; }
    public bool CopyOnly { get; init; } = true;
    public bool Compression { get; init; } = true;
    public bool Checksum { get; init; } = true;
    public bool VerifyAfter { get; init; } = true;
    public bool LockInfobaseBeforeDt { get; init; } = true;
    public bool TerminateSessionsBeforeDt { get; init; }
    public string? PermissionCode { get; init; } = "backup";
    public string? LockMessage { get; init; } = "Выполняется резервное копирование информационной базы.";
    public bool UseWindowsAuthentication { get; init; }
    public string? DbUserName { get; init; }
    public bool TrustServerCertificate { get; init; } = true;
    public string? InfobaseAdminUserName { get; init; }
    public BackupScheduleConfig Schedule { get; init; } = new();
    public BackupRetentionPolicy Retention { get; init; } = new();
    public bool? WriteEventLog { get; init; }
    public string? ScheduledTaskName { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public string EffectiveTaskName => !string.IsNullOrWhiteSpace(ScheduledTaskName) && BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(ScheduledTaskName)
        ? ScheduledTaskName
        : BackupTaskSchedulerXmlBuilder.BuildTaskName(Target.InfobaseName, Id);

    [JsonIgnore]
    public string EffectiveDbUser => !string.IsNullOrWhiteSpace(DbUserName)
        ? DbUserName.Trim()
        : Target.DbUser?.Trim() ?? string.Empty;

    public BackupJobProfile Normalize()
    {
        var id = Id == Guid.Empty ? Guid.NewGuid() : Id;
        var schedule = (Schedule ?? new BackupScheduleConfig()).Normalize();
        var retention = (Retention ?? new BackupRetentionPolicy()).Normalize();
        var taskName = !string.IsNullOrWhiteSpace(ScheduledTaskName) && BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(ScheduledTaskName)
            ? ScheduledTaskName.Trim()
            : BackupTaskSchedulerXmlBuilder.BuildTaskName(Target.InfobaseName, id);

        return this with
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(Name) ? $"{Target.InfobaseName} - резервная копия" : Name.Trim(),
            Mode = Enum.IsDefined(Mode) ? Mode : BackupMode.SqlOnly,
            SqlDestinationDirectory = TrimOptional(SqlDestinationDirectory),
            DtDestinationDirectory = TrimOptional(DtDestinationDirectory),
            PermissionCode = TrimOptional(PermissionCode) ?? "backup",
            LockMessage = TrimOptional(LockMessage) ?? "Выполняется резервное копирование информационной базы.",
            DbUserName = TrimOptional(DbUserName),
            InfobaseAdminUserName = TrimOptional(InfobaseAdminUserName),
            Schedule = schedule,
            Retention = retention,
            ScheduledTaskName = taskName
        };
    }

    private static string? TrimOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

// Class (not record) so credential-adjacent IPC metadata never prints via synthesized ToString().
public sealed class BackupTaskRegistrationRequest
{
    public required string TaskName { get; init; }
    public required string TaskXml { get; init; }
    public required string UserId { get; init; }
    public BackupSchedulerLogonMode LogonMode { get; init; } = BackupSchedulerLogonMode.StoredPassword;
}

public sealed record BackupScheduledTaskState
{
    public required string TaskName { get; init; }
    public bool Exists { get; init; }
    public bool Enabled { get; init; }
    public BackupScheduledTaskStatus Status { get; init; } = BackupScheduledTaskStatus.NotRegistered;
    public DateTimeOffset? NextRunTime { get; init; }
    public DateTimeOffset? LastRunTime { get; init; }
    public int? LastTaskResult { get; init; }
    public string? UserId { get; init; }
    public BackupSchedulerLogonMode? LogonMode { get; init; }
    public string? DiagnosticMessage { get; init; }
}

public sealed record BackupRetentionSummary
{
    public int EvaluatedCount { get; init; }
    public IReadOnlyList<string> DeletedPaths { get; init; } = [];
    public long FreedBytes { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];

    [JsonIgnore]
    public int DeletedCount => DeletedPaths.Count;

    [JsonIgnore]
    public bool HasWarnings => Warnings.Count > 0;
}

public sealed record BackupEventLogWriteResult(
    bool Written,
    string UsedSource,
    int EventId,
    string? Warning = null);
