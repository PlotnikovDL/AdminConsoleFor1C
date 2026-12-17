namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCClusterManagerInfo
{
    public required string Uuid { get; init; }

    public int? Pid { get; init; }

    public string? Using { get; init; }

    public string? Host { get; init; }

    public int? Port { get; init; }

    public string? Description { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string AddressText => Host is null || Port is null ? "-" : $"{Host}:{Port}";

    public static OneCClusterManagerInfo FromProperties(IReadOnlyDictionary<string, string> properties)
        => new()
        {
            Uuid = RacPropertyReader.GetString(properties, "manager") ?? string.Empty,
            Pid = RacPropertyReader.GetPositiveInt32(properties, "pid"),
            Using = RacPropertyReader.GetString(properties, "using"),
            Host = RacPropertyReader.GetString(properties, "host"),
            Port = RacPropertyReader.GetPositiveInt32(properties, "port"),
            Description = RacPropertyReader.GetString(properties, "descr"),
            Properties = properties
        };

    public static IReadOnlyList<OneCClusterManagerInfo> ParseList(string? output)
        => OneCRacOutputParser.ParseObjects(output)
            .Select(FromProperties)
            .Where(static m => RacPropertyReader.TryParseNonEmptyGuid(m.Uuid, out _))
            .ToArray();
}
