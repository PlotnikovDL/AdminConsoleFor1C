using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public enum OneCClientMatchKind
{
    NotFound = 0,
    ReleaseFamily = 1,
    Exact = 2
}

public sealed record OneCClientResolution(
    OneCClientMatchKind MatchKind,
    string? ExecutablePath,
    string? ResolvedVersion,
    string? Message)
{
    public bool Found => MatchKind != OneCClientMatchKind.NotFound && !string.IsNullOrWhiteSpace(ExecutablePath);
}

public interface IOneCClientExecutableResolver
{
    Task<OneCClientResolution> ResolveAsync(
        string? platformDirectory,
        string? targetVersion,
        OneCClientLaunchMode mode,
        CancellationToken cancellationToken = default);
}
