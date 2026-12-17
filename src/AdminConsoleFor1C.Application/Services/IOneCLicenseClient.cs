using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public interface IOneCLicenseClient
{
    Task<OneCServerLicensesSnapshot> ReadAsync(
        OneCServerConnectionProfile profile,
        string? password,
        CancellationToken cancellationToken = default);
}
