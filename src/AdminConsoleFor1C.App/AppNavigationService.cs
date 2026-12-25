namespace AdminConsoleFor1C.App;

public sealed record ScopeNavigationRequest(Guid? ServerId, string? ClusterUuid = null, string? InfobaseUuid = null);
public sealed record BackupNavigationRequest(Guid? ServerId = null, string? ClusterUuid = null, string? InfobaseUuid = null, bool OpenHistory = false, bool OpenNewJobDialog = false);
public sealed record ServiceNavigationRequest(string? ServiceName = null);

public sealed class AppNavigationService
{
    public event Action<AdminConsoleSection, object?>? NavigationRequested;

    public AdminConsoleSection CurrentSection { get; private set; } = AdminConsoleSection.Agents;

    internal void SetCurrentSection(AdminConsoleSection section)
        => CurrentSection = section;

    public void NavigateToAgents(string? serviceName = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Agents, string.IsNullOrWhiteSpace(serviceName) ? null : new ServiceNavigationRequest(serviceName));

    public void NavigateToInfobases(Guid? serverId = null, string? clusterUuid = null, string? infobaseUuid = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Infobases, new ScopeNavigationRequest(serverId, clusterUuid, infobaseUuid));

    public void NavigateToBackups(Guid? serverId = null, string? clusterUuid = null, string? infobaseUuid = null, bool openHistory = false, bool openNewJobDialog = false)
        => NavigationRequested?.Invoke(AdminConsoleSection.Backups, new BackupNavigationRequest(serverId, clusterUuid, infobaseUuid, openHistory, openNewJobDialog));

    public void NavigateToSessions(Guid? serverId = null, string? clusterUuid = null, string? infobaseUuid = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Sessions, new ScopeNavigationRequest(serverId, clusterUuid, infobaseUuid));

    public void NavigateToLicenses(Guid? serverId = null, string? clusterUuid = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Licenses, new ScopeNavigationRequest(serverId, clusterUuid));

    public void NavigateToSettings()
        => NavigationRequested?.Invoke(AdminConsoleSection.Settings, null);
}
