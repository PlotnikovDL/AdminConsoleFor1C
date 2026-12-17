using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public interface IOneCClusterClient
{
    Task<OneCServerClustersSnapshot> ReadClustersAsync(
        OneCServerConnectionProfile profile,
        string? password,
        CancellationToken cancellationToken = default);

    Task<OneCClusterTopology> ReadClusterTopologyAsync(
        OneCServerConnectionProfile profile,
        string clusterUuid,
        string? password,
        CancellationToken cancellationToken = default);
}
