namespace AdminConsoleFor1C.App;

public sealed record ScopeNavigationRequest(Guid? ServerId, string? ClusterUuid = null, string? InfobaseUuid = null);
public sealed record BackupNavigationRequest(Guid? ServerId = null, string? ClusterUuid = null, string? InfobaseUuid = null, bool OpenHistory = false, bool OpenNewJobDialog = false, bool OpenJobs = false);
public sealed record ServiceNavigationRequest(string? ServiceName = null);
public sealed record SessionsNavigationRequest(Guid? ServerId = null, bool FilterBlockedOnly = false);

public sealed class AppNavigationService
{
    public event Action<AdminConsoleSection, object?>? NavigationRequested;

    public AdminConsoleSection CurrentSection { get; private set; } = AdminConsoleSection.Overview;

    internal void SetCurrentSection(AdminConsoleSection section)
        => CurrentSection = section;

    public void NavigateToOverview()
        => NavigationRequested?.Invoke(AdminConsoleSection.Overview, null);

    public void NavigateToClusters(Guid? serverId = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Clusters, serverId is null ? null : new ScopeNavigationRequest(serverId));

    public void NavigateToAgents(string? serviceName = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Agents, string.IsNullOrWhiteSpace(serviceName) ? null : new ServiceNavigationRequest(serviceName));

    public void NavigateToProcesses()
        => NavigationRequested?.Invoke(AdminConsoleSection.Processes, null);

    public void NavigateToInfobases(Guid? serverId = null, string? clusterUuid = null, string? infobaseUuid = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Infobases, new ScopeNavigationRequest(serverId, clusterUuid, infobaseUuid));

    public void NavigateToBackups(Guid? serverId = null, string? clusterUuid = null, string? infobaseUuid = null, bool openHistory = false, bool openNewJobDialog = false, bool openJobs = false)
        => NavigationRequested?.Invoke(AdminConsoleSection.Backups, new BackupNavigationRequest(serverId, clusterUuid, infobaseUuid, openHistory, openNewJobDialog, openJobs));

    public void NavigateToSessions(Guid? serverId = null, string? clusterUuid = null, string? infobaseUuid = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Sessions, new ScopeNavigationRequest(serverId, clusterUuid, infobaseUuid));

    public void NavigateToBlockedSessions(Guid? serverId = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Sessions, new SessionsNavigationRequest(serverId, FilterBlockedOnly: true));

    public void NavigateToLicenses(Guid? serverId = null, string? clusterUuid = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Licenses, new ScopeNavigationRequest(serverId, clusterUuid));

    public void NavigateToSettings()
        => NavigationRequested?.Invoke(AdminConsoleSection.Settings, null);
}
