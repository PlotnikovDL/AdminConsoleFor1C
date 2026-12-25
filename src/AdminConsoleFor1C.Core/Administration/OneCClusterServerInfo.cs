namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCClusterServerInfo
{
    public required string Uuid { get; init; }

    public string? Name { get; init; }

    public string? AgentHost { get; init; }

    public int? AgentPort { get; init; }

    public int? ClusterPort { get; init; }

    public string? PortRange { get; init; }

    public string? Using { get; init; }

    public string? DedicateManagers { get; init; }

    public int? InfobasesLimit { get; init; }

    public int? ConnectionsLimit { get; init; }

    // Reported by rac server list in KiB.
    public long? MemoryLimitKb { get; init; }

    // Reported by rac server list in bytes.
    public long? SafeWorkingProcessesMemoryLimitBytes { get; init; }

    public long? SafeCallMemoryLimitBytes { get; init; }

    public long? CriticalTotalMemoryBytes { get; init; }

    public long? TemporaryAllowedTotalMemoryBytes { get; init; }

    public int? TemporaryAllowedTotalMemoryTimeLimitSec { get; init; }

    public string? ServicePrincipalName { get; init; }

    public string? RestartSchedule { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool HasSameContent(OneCClusterServerInfo? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return string.Equals(Uuid, other.Uuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(AgentHost, other.AgentHost, StringComparison.Ordinal)
            && AgentPort == other.AgentPort
            && ClusterPort == other.ClusterPort
            && string.Equals(PortRange, other.PortRange, StringComparison.Ordinal)
            && string.Equals(Using, other.Using, StringComparison.Ordinal)
            && string.Equals(DedicateManagers, other.DedicateManagers, StringComparison.Ordinal)
            && InfobasesLimit == other.InfobasesLimit
            && ConnectionsLimit == other.ConnectionsLimit
            && MemoryLimitKb == other.MemoryLimitKb
            && SafeWorkingProcessesMemoryLimitBytes == other.SafeWorkingProcessesMemoryLimitBytes
            && SafeCallMemoryLimitBytes == other.SafeCallMemoryLimitBytes
            && CriticalTotalMemoryBytes == other.CriticalTotalMemoryBytes
            && TemporaryAllowedTotalMemoryBytes == other.TemporaryAllowedTotalMemoryBytes
            && TemporaryAllowedTotalMemoryTimeLimitSec == other.TemporaryAllowedTotalMemoryTimeLimitSec
            && string.Equals(ServicePrincipalName, other.ServicePrincipalName, StringComparison.Ordinal)
            && string.Equals(RestartSchedule, other.RestartSchedule, StringComparison.Ordinal);
    }

    public string NameText => string.IsNullOrWhiteSpace(Name) ? "Рабочий сервер" : Name;

    public string AgentAddressText => AgentHost is null || AgentPort is null ? "-" : $"{AgentHost}:{AgentPort}";

    public static OneCClusterServerInfo FromProperties(IReadOnlyDictionary<string, string> properties)
        => new()
        {
            Uuid = RacPropertyReader.GetString(properties, "server") ?? string.Empty,
            Name = RacPropertyReader.GetString(properties, "name"),
            AgentHost = RacPropertyReader.GetString(properties, "agent-host"),
            AgentPort = RacPropertyReader.GetPositiveInt32(properties, "agent-port"),
            ClusterPort = RacPropertyReader.GetPositiveInt32(properties, "cluster-port"),
            PortRange = RacPropertyReader.GetString(properties, "port-range"),
            Using = RacPropertyReader.GetString(properties, "using"),
            DedicateManagers = RacPropertyReader.GetString(properties, "dedicate-managers"),
            InfobasesLimit = RacPropertyReader.GetInt32(properties, "infobases-limit"),
            ConnectionsLimit = RacPropertyReader.GetInt32(properties, "connections-limit"),
            MemoryLimitKb = RacPropertyReader.GetInt64(properties, "memory-limit"),
            SafeWorkingProcessesMemoryLimitBytes = RacPropertyReader.GetInt64(properties, "safe-working-processes-memory-limit"),
            SafeCallMemoryLimitBytes = RacPropertyReader.GetInt64(properties, "safe-call-memory-limit"),
            CriticalTotalMemoryBytes = RacPropertyReader.GetInt64(properties, "critical-total-memory"),
            TemporaryAllowedTotalMemoryBytes = RacPropertyReader.GetInt64(properties, "temporary-allowed-total-memory"),
            TemporaryAllowedTotalMemoryTimeLimitSec = RacPropertyReader.GetInt32(properties, "temporary-allowed-total-memory-time-limit"),
            ServicePrincipalName = RacPropertyReader.GetString(properties, "service-principal-name"),
            RestartSchedule = RacPropertyReader.GetString(properties, "restart-schedule"),
            Properties = properties
        };

    public static IReadOnlyList<OneCClusterServerInfo> ParseList(string? output)
        => OneCRacOutputParser.ParseObjects(output)
            .Select(FromProperties)
            .Where(static s => RacPropertyReader.TryParseNonEmptyGuid(s.Uuid, out _))
            .ToArray();
}
