using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Application.Services;

public interface IAppUpdater
{
    AppInstallKind InstallKind { get; }
    string ApplicationDirectory { get; }
    string UpdatesDirectory { get; }

    void CleanupStaleUpdates(Version? currentVersion);
    string? ConsumePendingUpdateError();

    Task<PreparedAppUpdate> DownloadAndPrepareAsync(
        GitHubReleaseInfo release,
        AppUpdateAssetSelection selection,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);

    AppUpdateLaunchResult LaunchPreparedUpdate(PreparedAppUpdate update, bool relaunch = true);
}
