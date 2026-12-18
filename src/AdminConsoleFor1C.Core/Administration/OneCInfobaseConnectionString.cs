using System.Globalization;
using System.Net;

namespace AdminConsoleFor1C.Core.Administration;

public enum OneCClientLaunchMode
{
    ThinClient = 0,
    ThickClient = 1,
    Designer = 2
}

public static class OneCInfobaseConnectionString
{
    public const int DefaultClusterPort = 1541;

    public static string GetExecutableFileName(OneCClientLaunchMode mode) => mode switch
    {
        OneCClientLaunchMode.ThinClient => "1cv8c.exe",
        OneCClientLaunchMode.ThickClient => "1cv8.exe",
        OneCClientLaunchMode.Designer => "1cv8.exe",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };

    public static string GetModeDisplayName(OneCClientLaunchMode mode) => mode switch
    {
        OneCClientLaunchMode.ThinClient => "1С:Предприятие (тонкий клиент)",
        OneCClientLaunchMode.ThickClient => "1С:Предприятие (толстый клиент)",
        OneCClientLaunchMode.Designer => "Конфигуратор",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };

    public static string ResolveHost(
        OneCServerConnectionProfile profile,
        OneCClusterInfo cluster,
        string? localMachineName = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(cluster);

        var clusterHost = StripBrackets(cluster.Host);
        var profileHost = StripBrackets(profile.Host);
        if (string.IsNullOrWhiteSpace(clusterHost))
            return profileHost;

        if (IsLocalHost(clusterHost, localMachineName)
            && !string.IsNullOrWhiteSpace(profileHost)
            && !IsLocalHost(profileHost, localMachineName))
        {
            return profileHost;
        }

        return clusterHost;
    }

    public static string FormatServerAddress(string? host, int? port)
    {
        var normalizedHost = StripBrackets(host);
        ValidateRequiredValue(normalizedHost, "Адрес сервера кластера");
        if (port is < 1 or > 65535)
            throw new ArgumentException("Порт кластера должен быть от 1 до 65535.");

        var isIpv6 = normalizedHost.Contains(':');
        if (port is null || port == DefaultClusterPort)
            return isIpv6 ? $"[{normalizedHost}]" : normalizedHost;

        var portText = port.Value.ToString(CultureInfo.InvariantCulture);
        return isIpv6 ? $"[{normalizedHost}]:{portText}" : $"{normalizedHost}:{portText}";
    }

    public static string Format(
        OneCServerConnectionProfile profile,
        OneCClusterInfo cluster,
        string? infobaseName,
        string? localMachineName = null)
        => Format(ResolveHost(profile, cluster, localMachineName), cluster.Port, infobaseName);

    public static string Format(string? host, int? port, string? infobaseName)
    {
        var serverAddress = FormatServerAddress(host, port);
        var normalizedName = infobaseName?.Trim() ?? string.Empty;
        ValidateRequiredValue(normalizedName, "Имя информационной базы");
        return $"Srvr=\"{Escape(serverAddress)}\";Ref=\"{Escape(normalizedName)}\";";
    }

    // Uses `/S <server>/<ref>` rather than `/IBConnectionString` because 1C expects doubled quotes (`""`)
    // inside `/IBConnectionString`, whereas .NET ProcessStartInfo.ArgumentList escapes quotes as `\"`.
    public static IReadOnlyList<string> BuildLaunchArguments(
        OneCClientLaunchMode mode,
        OneCServerConnectionProfile profile,
        OneCClusterInfo cluster,
        string? infobaseName,
        string? localMachineName = null)
        => BuildLaunchArguments(mode, ResolveHost(profile, cluster, localMachineName), cluster.Port, infobaseName);

    public static IReadOnlyList<string> BuildLaunchArguments(
        OneCClientLaunchMode mode,
        string? host,
        int? port,
        string? infobaseName)
    {
        var serverAddress = FormatServerAddress(host, port);
        var normalizedName = infobaseName?.Trim() ?? string.Empty;
        ValidateRequiredValue(normalizedName, "Имя информационной базы");

        if (serverAddress.IndexOfAny(['/', '\\', '"']) >= 0)
            throw new ArgumentException("Адрес сервера кластера содержит недопустимые для запуска символы.");
        if (normalizedName.IndexOfAny(['/', '\\', '"']) >= 0)
            throw new ArgumentException("Имя информационной базы содержит недопустимые для запуска символы.");

        var verb = mode switch
        {
            OneCClientLaunchMode.ThinClient or OneCClientLaunchMode.ThickClient => "ENTERPRISE",
            OneCClientLaunchMode.Designer => "DESIGNER",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
        };

        return [verb, "/S", $"{serverAddress}/{normalizedName}"];
    }

    public static bool IsLocalHost(string? host, string? localMachineName = null)
    {
        var normalized = StripBrackets(host);
        if (string.IsNullOrWhiteSpace(normalized))
            return false;

        if (normalized.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("127.0.0.1", StringComparison.Ordinal)
            || normalized.Equals("::1", StringComparison.Ordinal)
            || normalized.Equals("0.0.0.0", StringComparison.Ordinal)
            || normalized.Equals("::", StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(localMachineName)
            && normalized.Equals(localMachineName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(normalized, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static string StripBrackets(string? host)
    {
        var trimmed = host?.Trim() ?? string.Empty;
        return trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']'
            ? trimmed[1..^1].Trim()
            : trimmed;
    }

    private static string Escape(string value) => value.Replace("\"", "\"\"", StringComparison.Ordinal);

    private static void ValidateRequiredValue(string value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"Не заполнено поле «{fieldName}».");
        if (value.Any(char.IsControl))
            throw new ArgumentException($"Поле «{fieldName}» не должно содержать управляющие символы.");
    }
}
