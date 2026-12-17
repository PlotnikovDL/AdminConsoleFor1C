using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Application.Services;

public interface IGitHubReleaseChecker
{
    Task<GitHubReleaseCheckResult> CheckLatestAsync(Version? currentVersion, CancellationToken cancellationToken = default);
}
