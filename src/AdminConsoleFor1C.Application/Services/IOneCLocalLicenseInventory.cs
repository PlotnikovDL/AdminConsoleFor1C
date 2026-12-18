using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public interface IOneCLocalLicenseInventory
{
    Task<OneCLocalLicenseInventorySnapshot> ReadAsync(CancellationToken cancellationToken = default);
}

public sealed class NullOneCLocalLicenseInventory : IOneCLocalLicenseInventory
{
    public static NullOneCLocalLicenseInventory Instance { get; } = new();

    private NullOneCLocalLicenseInventory()
    {
    }

    public Task<OneCLocalLicenseInventorySnapshot> ReadAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(OneCLocalLicenseInventorySnapshot.Empty);
}
