namespace AdminConsoleFor1C.Core.Services;

public static class OneCServiceNaming
{
    public static string BuildServerAgentName(string version, int agentPort)
    {
        var platformVersion = ParseVersion(version);
        if (agentPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(agentPort), "Порт агента должен быть от 1 до 65535.");

        return $"1C:Enterprise {platformVersion.Major}.{platformVersion.Minor} Server Agent {agentPort} {platformVersion}";
    }

    public static string BuildAdministrationServerName(string version, int rasPort)
    {
        var platformVersion = ParseVersion(version);
        if (rasPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(rasPort), "Порт RAS должен быть от 1 до 65535.");

        return $"1C:Enterprise {platformVersion.Major}.{platformVersion.Minor} Remote Server {rasPort} {platformVersion}";
    }

    private static Version ParseVersion(string version)
    {
        if (!Version.TryParse(version, out var platformVersion) || platformVersion.Revision < 0)
            throw new ArgumentException("Не удалось определить полную версию сервера 1С.", nameof(version));
        return platformVersion;
    }
}
