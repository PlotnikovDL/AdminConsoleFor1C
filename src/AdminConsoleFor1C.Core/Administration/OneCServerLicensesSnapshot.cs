namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCClusterLicensesSnapshot(
    OneCClusterInfo Cluster,
    IReadOnlyList<OneCOccupiedLicenseInfo> ProcessLicenses,
    IReadOnlyList<OneCOccupiedLicenseInfo> SessionLicenses,
    string? DetailsMessage = null);

public sealed record OneCServerLicensesSnapshot(
    IReadOnlyList<OneCClusterLicensesSnapshot> Clusters,
    DateTimeOffset UpdatedAt,
    string? Warning = null);
