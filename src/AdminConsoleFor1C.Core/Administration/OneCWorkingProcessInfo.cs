namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCWorkingProcessInfo
{
    public required string Uuid { get; init; }

    public string? Host { get; init; }

    public int? Port { get; init; }

    public int? Pid { get; init; }

    public bool? TurnedOn { get; init; }

    public bool? Running { get; init; }

    public string? StartedAt { get; init; }

    public string? Use { get; init; }

    // 1C rac 8.3 and 8.5 emit the typo "available-perfomance"; we also accept the corrected spelling.
    public int? AvailablePerformance { get; init; }

    public int? Capacity { get; init; }

    public int? Connections { get; init; }

    // Verified against live rphost PrivateMemorySize64: rac process list reports memory-size in KiB.
    public long? MemorySizeKb { get; init; }

    public int? MemoryExcessTimeSec { get; init; }

    public int? SelectionSize { get; init; }

    public double? AvgCallTimeSec { get; init; }

    public double? AvgDbCallTimeSec { get; init; }

    public double? AvgLockCallTimeSec { get; init; }

    public double? AvgServerCallTimeSec { get; init; }

    public double? AvgThreads { get; init; }

    public bool? Reserve { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool HasSameContent(OneCWorkingProcessInfo? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return string.Equals(Uuid, other.Uuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Host, other.Host, StringComparison.Ordinal)
            && Port == other.Port
            && Pid == other.Pid
            && TurnedOn == other.TurnedOn
            && Running == other.Running
            && string.Equals(StartedAt, other.StartedAt, StringComparison.Ordinal)
            && string.Equals(Use, other.Use, StringComparison.Ordinal)
            && AvailablePerformance == other.AvailablePerformance
            && Capacity == other.Capacity
            && Connections == other.Connections
            && MemorySizeKb == other.MemorySizeKb
            && MemoryExcessTimeSec == other.MemoryExcessTimeSec
            && SelectionSize == other.SelectionSize
            && Nullable.Equals(AvgCallTimeSec, other.AvgCallTimeSec)
            && Nullable.Equals(AvgDbCallTimeSec, other.AvgDbCallTimeSec)
            && Nullable.Equals(AvgLockCallTimeSec, other.AvgLockCallTimeSec)
            && Nullable.Equals(AvgServerCallTimeSec, other.AvgServerCallTimeSec)
            && Nullable.Equals(AvgThreads, other.AvgThreads)
            && Reserve == other.Reserve;
    }

    public string AddressText => Host is null || Port is null ? "-" : $"{Host}:{Port}";

    public static OneCWorkingProcessInfo FromProperties(IReadOnlyDictionary<string, string> properties)
        => new()
        {
            Uuid = RacPropertyReader.GetString(properties, "process") ?? string.Empty,
            Host = RacPropertyReader.GetString(properties, "host"),
            Port = RacPropertyReader.GetPositiveInt32(properties, "port"),
            Pid = RacPropertyReader.GetPositiveInt32(properties, "pid"),
            TurnedOn = RacPropertyReader.GetBool(properties, "turned-on"),
            Running = RacPropertyReader.GetBool(properties, "running"),
            StartedAt = RacPropertyReader.GetString(properties, "started-at"),
            Use = RacPropertyReader.GetString(properties, "use"),
            AvailablePerformance = RacPropertyReader.GetInt32(properties, "available-perfomance")
                ?? RacPropertyReader.GetInt32(properties, "available-performance"),
            Capacity = RacPropertyReader.GetInt32(properties, "capacity"),
            Connections = RacPropertyReader.GetInt32(properties, "connections"),
            MemorySizeKb = RacPropertyReader.GetInt64(properties, "memory-size"),
            MemoryExcessTimeSec = RacPropertyReader.GetInt32(properties, "memory-excess-time"),
            SelectionSize = RacPropertyReader.GetInt32(properties, "selection-size"),
            AvgCallTimeSec = RacPropertyReader.GetDouble(properties, "avg-call-time"),
            AvgDbCallTimeSec = RacPropertyReader.GetDouble(properties, "avg-db-call-time"),
            AvgLockCallTimeSec = RacPropertyReader.GetDouble(properties, "avg-lock-call-time"),
            AvgServerCallTimeSec = RacPropertyReader.GetDouble(properties, "avg-server-call-time"),
            AvgThreads = RacPropertyReader.GetDouble(properties, "avg-threads"),
            Reserve = RacPropertyReader.GetBool(properties, "reserve"),
            Properties = properties
        };

    public static IReadOnlyList<OneCWorkingProcessInfo> ParseList(string? output)
        => OneCRacOutputParser.ParseObjects(output)
            .Select(FromProperties)
            .Where(static p => RacPropertyReader.TryParseNonEmptyGuid(p.Uuid, out _))
            .ToArray();
}
