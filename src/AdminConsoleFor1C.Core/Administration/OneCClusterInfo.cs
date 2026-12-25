namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCClusterInfo
{
    public required string Uuid { get; init; }

    public string? Name { get; init; }

    public string? Host { get; init; }

    public int? Port { get; init; }

    public string? SecurityLevel { get; init; }

    public string? LoadBalancingMode { get; init; }

    public int? ExpirationTimeout { get; init; }

    public int? LifetimeLimit { get; init; }

    public long? MaxMemorySizeKb { get; init; }

    public int? MaxMemoryTimeLimit { get; init; }

    public int? SessionFaultToleranceLevel { get; init; }

    public int? ErrorsCountThreshold { get; init; }

    public bool? KillProblemProcesses { get; init; }

    public bool? KillByMemoryWithDump { get; init; }

    public bool? AllowAccessRightAuditEventsRecording { get; init; }

    public int? PingPeriodMs { get; init; }

    public int? PingTimeoutMs { get; init; }

    public string? RestartSchedule { get; init; }

    public IReadOnlyList<OneCInfobaseSummaryInfo> Infobases { get; init; } = [];

    public IReadOnlyList<OneCSessionInfo> Sessions { get; init; } = [];

    public string? DetailsMessage { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool HasSameClusterMetadata(OneCClusterInfo? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return string.Equals(Uuid, other.Uuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(Host, other.Host, StringComparison.Ordinal)
            && Port == other.Port
            && string.Equals(SecurityLevel, other.SecurityLevel, StringComparison.Ordinal)
            && string.Equals(LoadBalancingMode, other.LoadBalancingMode, StringComparison.Ordinal)
            && ExpirationTimeout == other.ExpirationTimeout
            && LifetimeLimit == other.LifetimeLimit
            && MaxMemorySizeKb == other.MaxMemorySizeKb
            && MaxMemoryTimeLimit == other.MaxMemoryTimeLimit
            && SessionFaultToleranceLevel == other.SessionFaultToleranceLevel
            && ErrorsCountThreshold == other.ErrorsCountThreshold
            && KillProblemProcesses == other.KillProblemProcesses
            && KillByMemoryWithDump == other.KillByMemoryWithDump
            && AllowAccessRightAuditEventsRecording == other.AllowAccessRightAuditEventsRecording
            && PingPeriodMs == other.PingPeriodMs
            && PingTimeoutMs == other.PingTimeoutMs
            && string.Equals(RestartSchedule, other.RestartSchedule, StringComparison.Ordinal)
            && string.Equals(DetailsMessage, other.DetailsMessage, StringComparison.Ordinal);
    }

    public string NameText => string.IsNullOrWhiteSpace(Name) ? "Кластер 1С" : Name;

    public string UuidText => string.IsNullOrWhiteSpace(Uuid) ? "-" : Uuid;

    public string HostText => string.IsNullOrWhiteSpace(Host) ? "-" : Host;

    public string PortText => Port?.ToString() ?? "-";

    public string AddressText => Host is null || Port is null ? "-" : $"{Host}:{Port}";

    public string SecurityLevelText => string.IsNullOrWhiteSpace(SecurityLevel) ? "-" : SecurityLevel;

    public string LoadBalancingModeText => string.IsNullOrWhiteSpace(LoadBalancingMode) ? "-" : LoadBalancingMode;

    public string InfobasesSummaryText => Infobases.Count switch
    {
        0 => "Информационные базы не найдены",
        1 => "1 информационная база",
        >= 2 and <= 4 => $"{Infobases.Count} информационные базы",
        _ => $"{Infobases.Count} информационных баз"
    };

    public static OneCClusterInfo FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        return new OneCClusterInfo
        {
            Uuid = RacPropertyReader.GetString(properties, "cluster") ?? string.Empty,
            Name = RacPropertyReader.GetString(properties, "name"),
            Host = RacPropertyReader.GetString(properties, "host"),
            Port = RacPropertyReader.GetPositiveInt32(properties, "port"),
            SecurityLevel = RacPropertyReader.GetString(properties, "security-level"),
            LoadBalancingMode = RacPropertyReader.GetString(properties, "load-balancing-mode"),
            ExpirationTimeout = RacPropertyReader.GetInt32(properties, "expiration-timeout"),
            LifetimeLimit = RacPropertyReader.GetInt32(properties, "lifetime-limit"),
            MaxMemorySizeKb = RacPropertyReader.GetInt64(properties, "max-memory-size"),
            MaxMemoryTimeLimit = RacPropertyReader.GetInt32(properties, "max-memory-time-limit"),
            SessionFaultToleranceLevel = RacPropertyReader.GetInt32(properties, "session-fault-tolerance-level"),
            ErrorsCountThreshold = RacPropertyReader.GetInt32(properties, "errors-count-threshold"),
            KillProblemProcesses = RacPropertyReader.GetBool(properties, "kill-problem-processes"),
            KillByMemoryWithDump = RacPropertyReader.GetBool(properties, "kill-by-memory-with-dump"),
            AllowAccessRightAuditEventsRecording = RacPropertyReader.GetBool(properties, "allow-access-right-audit-events-recording"),
            PingPeriodMs = RacPropertyReader.GetInt32(properties, "ping-period"),
            PingTimeoutMs = RacPropertyReader.GetInt32(properties, "ping-timeout"),
            RestartSchedule = RacPropertyReader.GetString(properties, "restart-schedule"),
            Properties = properties
        };
    }
}
