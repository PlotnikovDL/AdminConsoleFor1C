namespace AdminConsoleFor1C.App;

public sealed record ScopeNavigationRequest(Guid? ServerId, string? ClusterUuid = null, string? InfobaseUuid = null);

public sealed class AppNavigationService
{
    public event Action<AdminConsoleSection, object?>? NavigationRequested;

    public void NavigateToInfobases(Guid? serverId = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Infobases, new ScopeNavigationRequest(serverId));

    public void NavigateToSessions(Guid? serverId = null, string? clusterUuid = null, string? infobaseUuid = null)
        => NavigationRequested?.Invoke(AdminConsoleSection.Sessions, new ScopeNavigationRequest(serverId, clusterUuid, infobaseUuid));
}
