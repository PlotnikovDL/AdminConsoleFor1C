namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCServerClustersSnapshot(
    IReadOnlyList<OneCClusterInfo> Clusters,
    DateTimeOffset UpdatedAt,
    string? Warning = null);

public sealed record OneCClusterTopology(
    string ClusterUuid,
    OneCClusterInfo? ClusterInfo,
    IReadOnlyList<OneCClusterServerInfo> Servers,
    IReadOnlyList<OneCClusterManagerInfo> Managers,
    IReadOnlyList<OneCWorkingProcessInfo> Processes,
    DateTimeOffset UpdatedAt,
    string? DetailsMessage = null);
