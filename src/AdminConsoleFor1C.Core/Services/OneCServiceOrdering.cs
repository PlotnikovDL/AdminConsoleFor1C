namespace AdminConsoleFor1C.Core.Services;

public static class OneCServiceOrdering
{
    public static int GetKindOrder(OneCServiceKind kind) => kind switch
    {
        OneCServiceKind.ServerAgent => 0,
        OneCServiceKind.AdministrationServer => 10,
        OneCServiceKind.DebugServer => 20,
        OneCServiceKind.RepositoryServer => 30,
        OneCServiceKind.StandaloneServer => 40,
        _ => 100
    };

    public static int GetPortPriority(OneCServiceKind kind, int? primaryPort)
        => kind == OneCServiceKind.ServerAgent && primaryPort == OneCServerAgentDefaults.AgentPort ? 0 : 1;

    public static IEnumerable<OneCServiceInfo> OrderForDisplay(IEnumerable<OneCServiceInfo> services)
        => services
            .OrderBy(static s => GetKindOrder(s.Kind))
            .ThenBy(static s => GetPortPriority(s.Kind, s.PrimaryPort))
            .ThenBy(static s => s.PrimaryPort ?? int.MaxValue)
            .ThenBy(static s => s.Version, OneCPlatformVersionComparer.Instance)
            .ThenBy(static s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static s => s.Name, StringComparer.OrdinalIgnoreCase);
}
