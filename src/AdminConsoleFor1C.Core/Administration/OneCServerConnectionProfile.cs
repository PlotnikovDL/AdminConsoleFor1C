using System.Net;
using System.Text.Json.Serialization;

namespace AdminConsoleFor1C.Core.Administration;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OneCRasConnectionMode
{
    LocalManaged = 0,
    RemoteServer = 1
}

// Secrets are deliberately absent from the persisted connection profile.
public sealed record OneCServerConnectionProfile
{
    public const int DefaultAgentPort = 1540;
    public const int DefaultRasPort = 1545;

    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required string Host { get; init; }
    public int AgentPort { get; init; } = DefaultAgentPort;
    public OneCRasConnectionMode RasMode { get; init; } = OneCRasConnectionMode.LocalManaged;
    public int RasPort { get; init; } = DefaultRasPort;
    public required string PlatformDirectory { get; init; }
    public required string PlatformVersion { get; init; }
    public string ClusterUser { get; init; } = string.Empty;
    public string InfobaseUser { get; init; } = string.Empty;

    [JsonIgnore]
    public string AgentAddress => FormatAddress(Host, AgentPort);

    [JsonIgnore]
    public string RasAddress => FormatAddress(Host, RasPort);

    [JsonIgnore]
    public int EffectivePort => RasMode == OneCRasConnectionMode.RemoteServer ? RasPort : AgentPort;

    [JsonIgnore]
    public string EndpointAddress => RasMode == OneCRasConnectionMode.RemoteServer ? RasAddress : AgentAddress;

    [JsonIgnore]
    public string EndpointLabel => RasMode == OneCRasConnectionMode.RemoteServer
        ? $"RAS: {RasAddress}"
        : $"Агент: {AgentAddress}";

    public void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 200)
            throw new ArgumentException("Укажите название подключения (до 200 символов).");
        if (string.IsNullOrWhiteSpace(Host) || Host != Host.Trim() || Host.StartsWith('-')
            || (Uri.CheckHostName(Host) == UriHostNameType.Unknown && !IPAddress.TryParse(Host, out _)))
            throw new ArgumentException("Укажите имя сервера или IP-адрес без порта и протокола.");
        if (!Enum.IsDefined(RasMode))
            throw new ArgumentException("Выберите корректный режим подключения к RAS.");
        if (RasMode == OneCRasConnectionMode.LocalManaged && AgentPort is < 1 or > 65535)
            throw new ArgumentException("Порт агента должен быть от 1 до 65535.");
        if (RasMode == OneCRasConnectionMode.RemoteServer && RasPort is < 1 or > 65535)
            throw new ArgumentException("Порт RAS должен быть от 1 до 65535.");
        if (!Version.TryParse(PlatformVersion, out var version) || version.Revision < 0
            || string.IsNullOrWhiteSpace(PlatformDirectory))
            throw new ArgumentException("Выберите полную версию платформы сервера и каталог её средств администрирования.");
        if ((!string.IsNullOrEmpty(ClusterUser) && ClusterUser.Any(char.IsControl))
            || (!string.IsNullOrEmpty(InfobaseUser) && InfobaseUser.Any(char.IsControl)))
            throw new ArgumentException("Имена пользователей не должны содержать управляющие символы.");
    }

    private static string FormatAddress(string host, int port) => host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
}
