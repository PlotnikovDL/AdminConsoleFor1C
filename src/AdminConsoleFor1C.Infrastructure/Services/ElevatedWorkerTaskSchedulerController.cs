using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class ElevatedWorkerTaskSchedulerController(
    WindowsTaskSchedulerService directService,
    ElevatedWorkerOneCServiceController elevatedWorker) : IWindowsTaskSchedulerService
{
    private readonly WindowsTaskSchedulerService directService = directService ?? throw new ArgumentNullException(nameof(directService));
    private readonly ElevatedWorkerOneCServiceController elevatedWorker = elevatedWorker ?? throw new ArgumentNullException(nameof(elevatedWorker));

    public Task<IReadOnlyDictionary<string, BackupScheduledTaskState>> QueryManagedTasksAsync(
        CancellationToken cancellationToken = default)
        => directService.QueryManagedTasksAsync(cancellationToken);

    public Task<BackupScheduledTaskState> GetTaskStateAsync(
        string taskName,
        CancellationToken cancellationToken = default)
        => directService.GetTaskStateAsync(taskName, cancellationToken);

    public async Task RegisterOrUpdateTaskAsync(
        BackupTaskRegistrationRequest request,
        string? windowsPassword = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await directService.RegisterOrUpdateTaskAsync(request, windowsPassword, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException) when (!elevatedWorker.IsProcessElevated)
        {
            await elevatedWorker.RegisterBackupTaskAsync(request, windowsPassword, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetTaskEnabledAsync(
        string taskName,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await directService.SetTaskEnabledAsync(taskName, enabled, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException) when (!elevatedWorker.IsProcessElevated)
        {
            await elevatedWorker.SetBackupTaskEnabledAsync(taskName, enabled, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteTaskAsync(
        string taskName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await directService.DeleteTaskAsync(taskName, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException) when (!elevatedWorker.IsProcessElevated)
        {
            await elevatedWorker.DeleteBackupTaskAsync(taskName, cancellationToken).ConfigureAwait(false);
        }
    }
}
