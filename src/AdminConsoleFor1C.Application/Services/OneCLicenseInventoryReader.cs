using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCLicenseServerInventory(
    OneCServerConnectionProfile Profile,
    OneCServerLicensesSnapshot? Snapshot,
    string? Error);

public sealed class OneCLicenseInventoryReader(IOneCLicenseClient client)
{
    private readonly IOneCLicenseClient client = client ?? throw new ArgumentNullException(nameof(client));

    public const int DefaultMaxConcurrency = ParallelServerInventoryReader.DefaultMaxConcurrency;

    public IAsyncEnumerable<OneCLicenseServerInventory> ReadEachAsync(
        IReadOnlyList<OneCServerConnectionProfile> profiles,
        Func<Guid, string?> credentials,
        CancellationToken cancellationToken = default)
        => ParallelServerInventoryReader.ReadEachAsync(
            profiles,
            credentials,
            client.ReadAsync,
            static (profile, snapshot, error) => new OneCLicenseServerInventory(profile, snapshot, error),
            cancellationToken);
}
