using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCClusterServerInventory(
    OneCServerConnectionProfile Profile,
    OneCServerClustersSnapshot? Snapshot,
    string? Error);

public sealed class OneCClusterInventoryReader(IOneCClusterClient client)
{
    private readonly IOneCClusterClient client = client ?? throw new ArgumentNullException(nameof(client));

    public const int DefaultMaxConcurrency = ParallelServerInventoryReader.DefaultMaxConcurrency;

    public IAsyncEnumerable<OneCClusterServerInventory> ReadEachAsync(
        IReadOnlyList<OneCServerConnectionProfile> profiles,
        Func<Guid, string?> credentials,
        CancellationToken cancellationToken = default)
        => ParallelServerInventoryReader.ReadEachAsync(
            profiles,
            credentials,
            client.ReadClustersAsync,
            static (profile, snapshot, error) => new OneCClusterServerInventory(profile, snapshot, error),
            cancellationToken);
}
