using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCConnectionTestResult(
    bool Success,
    string? AgentVersion,
    int ClusterCount,
    string Message,
    string? Warning = null);

public interface IOneCServerConnectionTester
{
    Task<OneCConnectionTestResult> TestAsync(
        OneCServerConnectionProfile profile,
        string? clusterPassword,
        CancellationToken cancellationToken = default);
}
