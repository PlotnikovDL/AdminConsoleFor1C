namespace AdminConsoleFor1C.App;

public static class AdminConsoleSections
{
    public const string OverviewTag = "overview";
    public const string AgentsTag = "agents";
    public const string ProcessesTag = "processes";
    public const string InfobasesTag = "infobases";
    public const string BackupsTag = "backups";
    public const string ClustersTag = "clusters";
    public const string LicensesTag = "licenses";
    public const string SettingsTag = "settings";
    public const string SessionsTag = "sessions";

    public static AdminConsoleSection FromTag(string? tag)
    {
        return tag?.Trim().ToLowerInvariant() switch
        {
            OverviewTag => AdminConsoleSection.Overview,
            AgentsTag => AdminConsoleSection.Agents,
            ProcessesTag => AdminConsoleSection.Processes,
            InfobasesTag => AdminConsoleSection.Infobases,
            BackupsTag => AdminConsoleSection.Backups,
            ClustersTag => AdminConsoleSection.Clusters,
            LicensesTag => AdminConsoleSection.Licenses,
            SettingsTag => AdminConsoleSection.Settings,
            SessionsTag => AdminConsoleSection.Sessions,
            _ => AdminConsoleSection.Overview
        };
    }

    public static string ToTag(AdminConsoleSection section)
    {
        return section switch
        {
            AdminConsoleSection.Overview => OverviewTag,
            AdminConsoleSection.Agents => AgentsTag,
            AdminConsoleSection.Processes => ProcessesTag,
            AdminConsoleSection.Infobases => InfobasesTag,
            AdminConsoleSection.Backups => BackupsTag,
            AdminConsoleSection.Clusters => ClustersTag,
            AdminConsoleSection.Licenses => LicensesTag,
            AdminConsoleSection.Settings => SettingsTag,
            AdminConsoleSection.Sessions => SessionsTag,
            _ => OverviewTag
        };
    }

    public static bool IsAvailable(AdminConsoleSection section)
    {
        return section is AdminConsoleSection.Overview
            or AdminConsoleSection.Agents
            or AdminConsoleSection.Processes
            or AdminConsoleSection.Clusters
            or AdminConsoleSection.Infobases
            or AdminConsoleSection.Backups
            or AdminConsoleSection.Sessions
            or AdminConsoleSection.Licenses
            or AdminConsoleSection.Settings;
    }

    public static AdminConsoleSection ResolveInitial(string? savedTag)
    {
        var section = FromTag(savedTag);
        return IsAvailable(section) ? section : AdminConsoleSection.Overview;
    }
}
