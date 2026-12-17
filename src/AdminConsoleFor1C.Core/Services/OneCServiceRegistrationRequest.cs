using System.Globalization;
using System.Net;

namespace AdminConsoleFor1C.Core.Services;

public sealed record OneCServiceRegistrationRequest
{
    public OneCServiceKind ServiceKind { get; init; } = OneCServiceKind.ServerAgent;
    public string ServiceName { get; init; } = string.Empty;
    public string DisplayName => ServiceName;
    public string ExecutablePath { get; init; } = string.Empty;
    public string DataDirectory { get; init; } = string.Empty;
    public int AgentPort { get; init; } = 1540;
    public int ClusterPort { get; init; } = 1541;
    public int ProcessPortStart { get; init; } = 1560;
    public int ProcessPortEnd { get; init; } = 1591;
    public int? DebugPort { get; init; }
    public int RasPort { get; init; } = 1545;
    public string RasAgentHost { get; init; } = "localhost";
    public int RasAgentPort { get; init; } = 1540;
    public bool AutomaticStart { get; init; } = true;
    public OneCServiceStartMode? StartMode { get; init; }
    public OneCServiceAccount Account { get; init; } = OneCServiceAccount.NetworkService;
    public string? UserName { get; init; }
    public bool AllowExistingDataDirectory { get; init; }
    public bool AllowStoppedServicePortConflict { get; init; }

    public OneCServiceStartMode EffectiveStartMode => StartMode
        ?? (AutomaticStart ? OneCServiceStartMode.Automatic : OneCServiceStartMode.Manual);

    public bool IsGroupManagedServiceAccount =>
        Account == OneCServiceAccount.GroupManagedServiceAccount
        || (Account == OneCServiceAccount.WindowsUser
            && !string.IsNullOrWhiteSpace(UserName)
            && UserName.Trim().EndsWith('$'));

    public bool RequiresPassword => Account == OneCServiceAccount.WindowsUser && !IsGroupManagedServiceAccount;

    public string? ServiceStartName => Account switch
    {
        OneCServiceAccount.NetworkService => @"NT AUTHORITY\NetworkService",
        OneCServiceAccount.LocalService => @"NT AUTHORITY\LocalService",
        OneCServiceAccount.LocalSystem => null,
        OneCServiceAccount.WindowsUser => UserName,
        OneCServiceAccount.GroupManagedServiceAccount => UserName,
        _ => throw new ArgumentOutOfRangeException(nameof(Account))
    };

    public IReadOnlyList<string> Validate(IEnumerable<OneCServiceInfo>? existingServices = null, string? ignoredServiceName = null)
    {
        var errors = new List<string>();
        if (ServiceKind is not (OneCServiceKind.ServerAgent or OneCServiceKind.AdministrationServer))
            errors.Add("Поддерживается регистрация только агента сервера (ragent.exe) и сервера администрирования (ras.exe).");

        if (string.IsNullOrWhiteSpace(ServiceName) || ServiceName.Length > 256
            || ServiceName.Any(c => char.IsControl(c) || c is '/' or '\\' or '"')
            || ServiceName != ServiceName.Trim())
            errors.Add("Укажите системное имя службы: до 256 символов, без кавычек, слешей и пробелов по краям.");

        if (ServiceKind == OneCServiceKind.AdministrationServer)
        {
            if (!IsLocalPath(ExecutablePath) || !ExecutablePath.EndsWith("\\ras.exe", StringComparison.OrdinalIgnoreCase))
                errors.Add("Укажите полный локальный путь к ras.exe.");
            if (RasPort is < 1 or > 65535)
                errors.Add("Порт RAS должен быть целым числом от 1 до 65535.");
            if (!IsValidHost(RasAgentHost))
                errors.Add("Укажите имя хоста или IP-адрес агента кластера без порта и протокола.");
            if (RasAgentPort is < 1 or > 65535)
                errors.Add("Порт агента кластера должен быть целым числом от 1 до 65535.");
        }
        else
        {
            if (!IsLocalPath(ExecutablePath) || !ExecutablePath.EndsWith("\\ragent.exe", StringComparison.OrdinalIgnoreCase))
                errors.Add("Укажите полный локальный путь к ragent.exe.");
            if (!IsLocalPath(DataDirectory) || DataDirectory.TrimEnd('\\').Length <= 2)
                errors.Add("Укажите полный путь к отдельному локальному каталогу данных кластера.");
            else if (IsProtectedDataDirectory(DataDirectory))
                errors.Add("Нельзя использовать системный каталог или каталог приложения в качестве каталога данных кластера.");

            var ports = new[] { AgentPort, ClusterPort, ProcessPortStart, ProcessPortEnd };
            if (ports.Any(p => p is < 1 or > 65535) || DebugPort is < 1 or > 65535)
                errors.Add("Порты должны быть целыми числами от 1 до 65535.");
            if (ProcessPortStart > ProcessPortEnd)
                errors.Add("Начало диапазона рабочих процессов должно быть не больше конца.");
            if (AgentPort == ClusterPort || DebugPort == AgentPort || DebugPort == ClusterPort
                || InProcessRange(AgentPort) || InProcessRange(ClusterPort)
                || (DebugPort is { } debug && InProcessRange(debug)))
                errors.Add("Порты агента, кластера и отладки должны различаться и находиться вне диапазона рабочих процессов.");
        }

        if (!Enum.IsDefined(Account))
            errors.Add("Выберите учетную запись службы.");
        if (StartMode is { } startMode && !Enum.IsDefined(startMode))
            errors.Add("Выберите корректный тип запуска службы.");

        if (Account == OneCServiceAccount.GroupManagedServiceAccount)
        {
            if (!IsQualifiedGmsaName(UserName))
                errors.Add(@"Укажите gMSA в формате ДОМЕН\имя$ (с символом $ в конце, без локальной точки).");
        }
        else if (Account == OneCServiceAccount.WindowsUser)
        {
            if (IsGroupManagedServiceAccount)
            {
                if (!IsQualifiedGmsaName(UserName))
                    errors.Add(@"Укажите gMSA в формате ДОМЕН\имя$ (с символом $ в конце, без локальной точки).");
            }
            else if (!IsQualifiedUserName(UserName))
            {
                errors.Add(@"Выберите пользователя или укажите имя в формате .\пользователь, ДОМЕН\пользователь или пользователь@домен.");
            }
        }

        foreach (var service in existingServices ?? [])
        {
            if (!string.IsNullOrWhiteSpace(ignoredServiceName) && Same(ignoredServiceName, service.Name))
                continue;

            if (Same(ServiceName, service.Name) || Same(DisplayName, service.DisplayName)
                || Same(ServiceName, service.DisplayName) || Same(DisplayName, service.Name))
                errors.Add($"Имя уже занято службой «{service.DisplayName}» ({service.Name}).");

            var isStopped = IsStopped(service);
            if (ServiceKind == OneCServiceKind.ServerAgent
                && !string.IsNullOrWhiteSpace(service.DataDirectory)
                && Same(NormalizeDirectory(DataDirectory), NormalizeDirectory(service.DataDirectory)))
            {
                if (!isStopped)
                    errors.Add($"Каталог данных уже используется работающей службой «{service.DisplayName}». Остановите её перед обновлением.");
                else if (!AllowExistingDataDirectory)
                    errors.Add($"Каталог данных уже используется службой «{service.DisplayName}».");
            }

            if (ConflictsWithPorts(service))
            {
                if (!isStopped)
                    errors.Add($"Порты пересекаются с работающей службой «{service.DisplayName}» ({service.Name}).");
                else if (!AllowStoppedServicePortConflict)
                    errors.Add($"Порты пересекаются с настройками службы «{service.DisplayName}» ({service.Name}).");
            }
        }

        return errors;
    }

    public IReadOnlyList<string> GetStoppedServiceConflicts(
        IEnumerable<OneCServiceInfo>? existingServices,
        string? ignoredServiceName = null)
    {
        var conflicts = new List<string>();
        foreach (var service in existingServices ?? [])
        {
            if (!string.IsNullOrWhiteSpace(ignoredServiceName) && Same(ignoredServiceName, service.Name))
                continue;
            if (!IsStopped(service))
                continue;

            if (ServiceKind == OneCServiceKind.ServerAgent
                && !string.IsNullOrWhiteSpace(service.DataDirectory)
                && IsLocalPath(DataDirectory)
                && Same(NormalizeDirectory(DataDirectory), NormalizeDirectory(service.DataDirectory)))
            {
                conflicts.Add($"Каталог данных совпадает с остановленной службой «{service.DisplayName}».");
            }

            if (ConflictsWithPorts(service))
            {
                conflicts.Add($"Порты совпадают с остановленной службой «{service.DisplayName}» ({service.Name}).");
            }
        }

        return conflicts;
    }

    public bool ConflictsWithPorts(OneCServiceInfo service)
    {
        var isAgent = service.Kind == OneCServiceKind.ServerAgent;
        var fixedPorts = new[]
        {
            service.AgentPort ?? (isAgent ? 1540 : (int?)null),
            service.RegPort ?? (isAgent ? 1541 : (int?)null),
            service.AdministrationServerPort ?? (service.Kind == OneCServiceKind.AdministrationServer ? 1545 : (int?)null),
            service.DebugServerPort ?? (service.Kind == OneCServiceKind.DebugServer ? 1550 : (int?)null)
        };
        if (fixedPorts.Any(p => p is { } port && UsesPort(port)))
            return true;

        foreach (var range in (service.PortRange ?? (isAgent ? "1560:1591" : string.Empty)).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = range.Split(':');
            if (int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                && int.TryParse(bounds[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var end))
            {
                if (ServiceKind == OneCServiceKind.AdministrationServer)
                {
                    if (start <= RasPort && end >= RasPort)
                        return true;
                }
                else if (UsesPort(start) || UsesPort(end)
                    || (start <= ProcessPortStart && end >= ProcessPortEnd)
                    || (start <= AgentPort && end >= AgentPort)
                    || (start <= ClusterPort && end >= ClusterPort)
                    || (DebugPort is { } debug && start <= debug && end >= debug))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public bool UsesPort(int port) => ServiceKind == OneCServiceKind.AdministrationServer
        ? port == RasPort
        : port == AgentPort || port == ClusterPort || port == DebugPort || InProcessRange(port);

    public string BuildCommandLine()
    {
        var errors = Validate();
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors));

        if (ServiceKind == OneCServiceKind.AdministrationServer)
        {
            var host = RasAgentHost.Trim();
            if (host.StartsWith('[') && host.EndsWith(']') && host.Length > 2)
                host = host[1..^1];
            var endpoint = host.Contains(':') ? $"[{host}]:{RasAgentPort}" : $"{host}:{RasAgentPort}";
            return $"\"{ExecutablePath}\" cluster --service --port={RasPort} {endpoint}";
        }

        // Remove trailing slashes so they cannot escape the closing quote in Windows argv parsing.
        var dataPath = DataDirectory.TrimEnd('\\');
        // 1C 8.5.1 administrator guide, appendix 4, sections 4.12.2 and 4.12.1.
        // -http is the value of /debug, not an independent server switch.
        return $"\"{ExecutablePath}\" /srvc /agent /regport {ClusterPort} /port {AgentPort}"
            + $" /range {ProcessPortStart}:{ProcessPortEnd} /d \"{dataPath}\""
            + (DebugPort is { } debug ? $" /debug -http /debugServerPort {debug}" : string.Empty);
    }

    public static bool IsProtectedDataDirectory(string path)
    {
        if (!IsLocalPath(path)) return false;
        var fullPath = NormalizeDirectory(path);
        var protectedDirectories = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            AppContext.BaseDirectory
        }.Where(static p => !string.IsNullOrWhiteSpace(p));

        if (protectedDirectories.Any(p => Same(fullPath, Path.GetFullPath(p).TrimEnd('\\'))))
            return true;

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows))
        {
            var winFull = Path.GetFullPath(windows).TrimEnd('\\');
            if (fullPath.StartsWith(winFull + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsStopped(OneCServiceInfo service)
        => string.Equals(service.State, "Stopped", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host != host.Trim() || host.StartsWith('-')
            || host.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '"' or '/' or '\\'))
            return false;
        var hasBrackets = host.StartsWith('[') || host.EndsWith(']');
        var candidate = host.StartsWith('[') && host.EndsWith(']') && host.Length > 2 ? host[1..^1] : host;
        if (candidate.Contains('[') || candidate.Contains(']'))
            return false;
        if (hasBrackets)
            return IPAddress.TryParse(candidate, out var addr) && addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        return Uri.CheckHostName(candidate) != UriHostNameType.Unknown || IPAddress.TryParse(candidate, out _);
    }

    private static bool IsQualifiedUserName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 256
            || name.Any(c => char.IsControl(c) || c is '"' or '/' or ':' or '*' or '?'))
            return false;
        var separator = name.IndexOf('\\');
        if (separator >= 0)
            return separator > 0 && separator < name.Length - 1 && name.LastIndexOf('\\') == separator;
        var at = name.IndexOf('@');
        return at > 0 && at < name.Length - 1 && name.LastIndexOf('@') == at;
    }

    public static bool IsQualifiedGmsaName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 256
            || name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '"' or '/' or ':' or '*' or '?' or '@'))
            return false;
        var separator = name.IndexOf('\\');
        if (separator <= 0 || name.LastIndexOf('\\') != separator)
            return false;
        var domain = name[..separator];
        var account = name[(separator + 1)..];
        if (domain == ".")
            return false;
        return account.Length >= 2 && account.EndsWith('$') && account[..^1].IndexOf('$') < 0;
    }

    private bool InProcessRange(int port) => port >= ProcessPortStart && port <= ProcessPortEnd;
    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static string NormalizeDirectory(string path) => IsLocalPath(path)
        ? Path.GetFullPath(path).TrimEnd('\\')
        : path.TrimEnd('\\');

    private static bool IsLocalPath(string? path) => !string.IsNullOrWhiteSpace(path)
        && path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'
        && !path.Any(c => char.IsControl(c) || c is '"' or '<' or '>' or '|' or '?' or '*' or '/')
        && !path[2..].Contains(':')
        && path == path.Trim();
}

public enum OneCServiceAccount
{
    NetworkService,
    LocalSystem,
    WindowsUser,
    LocalService,
    GroupManagedServiceAccount
}

public enum OneCServiceStartMode
{
    Automatic = 2,
    Manual = 3,
    Disabled = 4
}
