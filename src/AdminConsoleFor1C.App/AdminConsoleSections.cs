namespace AdminConsoleFor1C.App;

public static class AdminConsoleSections
{
    public const string AgentsTag = "agents";
    public const string ProcessesTag = "processes";
    public const string InfobasesTag = "infobases";
    public const string ClustersTag = "clusters";
    public const string LicensesTag = "licenses";
    public const string SettingsTag = "settings";
    public const string SessionsTag = "sessions";

    public static AdminConsoleSection FromTag(string tag)
    {
        return tag switch
        {
            AgentsTag => AdminConsoleSection.Agents,
            ProcessesTag => AdminConsoleSection.Processes,
            InfobasesTag => AdminConsoleSection.Infobases,
            ClustersTag => AdminConsoleSection.Clusters,
            LicensesTag => AdminConsoleSection.Licenses,
            SettingsTag => AdminConsoleSection.Settings,
            SessionsTag => AdminConsoleSection.Sessions,
            _ => AdminConsoleSection.Agents
        };
    }
}
