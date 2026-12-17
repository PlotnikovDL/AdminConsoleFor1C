using System.Globalization;

namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCSessionInfo
{
    public required string Uuid { get; init; }

    public string? SessionId { get; init; }

    public string? InfobaseUuid { get; init; }

    public string? UserName { get; init; }

    public string? Host { get; init; }

    public string? Application { get; init; }

    public string? StartedAt { get; init; }

    public string? LastActiveAt { get; init; }

    public long? BlockedByDbms { get; init; }

    public long? BlockedByLs { get; init; }

    public bool? Hibernate { get; init; }

    public long? DurationCurrent { get; init; }

    public long? DurationCurrentDbms { get; init; }

    public long? DurationLast5Min { get; init; }

    public long? DurationAll { get; init; }

    public long? CpuTimeCurrent { get; init; }

    public long? CpuTimeLast5Min { get; init; }

    public long? CpuTimeAll { get; init; }

    public long? MemoryCurrent { get; init; }

    public long? MemoryLast5Min { get; init; }

    public long? MemoryTotal { get; init; }

    public long? BytesAll { get; init; }

    public long? BytesLast5Min { get; init; }

    public string? ClientIp { get; init; }

    public string? ProcessUuid { get; init; }

    public string? ProcessPresentation { get; init; }

    public string? LicenseType { get; init; }

    public bool? LicenseIssuedByServer { get; init; }

    public bool? LicenseNet { get; init; }

    public string? LicenseSeries { get; init; }

    public string? LicenseShortPresentation { get; init; }

    public string? LicenseFullPresentation { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string UserText => string.IsNullOrWhiteSpace(UserName) ? "Пользователь" : UserName;

    public string InfobaseText => string.IsNullOrWhiteSpace(InfobaseUuid) ? "—" : InfobaseUuid;

    public string StartedAtText => string.IsNullOrWhiteSpace(StartedAt) ? "—" : StartedAt;

    public string LastActiveAtText => string.IsNullOrWhiteSpace(LastActiveAt) ? "—" : LastActiveAt;

    public string ApplicationDisplayName => FormatApplicationName(Application);

    public string ContextText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Host))
            {
                parts.Add(Host);
            }

            if (!string.IsNullOrWhiteSpace(Application))
            {
                parts.Add(Application);
            }

            return parts.Count == 0 ? "—" : string.Join(", ", parts);
        }
    }

    public static string FormatApplicationName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return "—";
        return appId.Trim() switch
        {
            "1CV8C" => "Тонкий клиент",
            "1CV8" => "Толстый клиент",
            "WebClient" => "Веб-клиент",
            "Designer" => "Конфигуратор",
            "BackgroundJob" => "Фоновое задание",
            "SrvrConsole" => "Консоль кластера",
            "COMConnection" or "COMConnector" => "COM-соединение",
            "WSConnection" => "Веб-сервис",
            "HTTPServiceConnection" => "HTTP-сервис",
            "ODataConnection" => "OData",
            "MobileClient" => "Мобильный клиент",
            "MobileApp" => "Мобильное приложение",
            "JobScheduler" => "Планировщик заданий",
            "Debugger" => "Отладчик",
            "RAS" => "Сервер администрирования",
            "RAC" => "Консоль rac",
            "Agent" => "Агент сервера",
            "DumpUtility" => "Выгрузка ИБ",
            "RestoreUtility" => "Загрузка ИБ",
            "SystemBackgroundJob" => "Системное фоновое задание",
            var other => other
        };
    }

    public static IReadOnlyList<OneCSessionInfo> ParseSessions(string? output)
    {
        var objects = OneCRacOutputParser.ParseObjects(output);
        if (objects.Count == 0) return [];

        var merged = new List<Dictionary<string, string>>(objects.Count);
        foreach (var obj in objects)
        {
            var hasSession = obj.TryGetValue("session", out var sessionVal)
                && Guid.TryParse(NormalizeValue(sessionVal), out _);
            if (!hasSession && merged.Count > 0 && LooksLikeLicenseBlock(obj))
            {
                var target = merged[^1];
                foreach (var pair in obj)
                {
                    if (!target.ContainsKey(pair.Key) || string.IsNullOrWhiteSpace(NormalizeValue(target[pair.Key])))
                    {
                        target[pair.Key] = pair.Value;
                    }
                }
                continue;
            }

            merged.Add(new Dictionary<string, string>(obj, StringComparer.OrdinalIgnoreCase));
        }

        return merged
            .Select(FromProperties)
            .Where(static s => Guid.TryParse(s.Uuid, out _))
            .ToArray();
    }

    private static bool LooksLikeLicenseBlock(IReadOnlyDictionary<string, string> properties)
        => properties.ContainsKey("license-type")
            || properties.ContainsKey("short-presentation")
            || properties.ContainsKey("full-presentation")
            || properties.ContainsKey("full-name")
            || properties.ContainsKey("issued-by-server")
            || properties.ContainsKey("client-license");

    public static OneCSessionInfo FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        var uuid = GetNormalized(properties, "session");
        var sessionId = GetNormalized(properties, "session-id");

        return new OneCSessionInfo
        {
            Uuid = uuid ?? sessionId ?? string.Empty,
            SessionId = sessionId,
            InfobaseUuid = GetNormalized(properties, "infobase"),
            UserName = GetNormalized(properties, "user-name"),
            Host = GetNormalized(properties, "host"),
            Application = GetNormalized(properties, "app-id"),
            StartedAt = GetNormalized(properties, "started-at"),
            LastActiveAt = GetNormalized(properties, "last-active-at"),
            BlockedByDbms = GetInt64(properties, "blocked-by-dbms"),
            BlockedByLs = GetInt64(properties, "blocked-by-ls"),
            Hibernate = GetBool(properties, "hibernate"),
            DurationCurrent = GetInt64(properties, "duration-current"),
            DurationCurrentDbms = GetInt64(properties, "duration-current-dbms"),
            DurationLast5Min = GetInt64(properties, "duration-last-5min"),
            DurationAll = GetInt64(properties, "duration-all"),
            CpuTimeCurrent = GetInt64(properties, "cpu-time-current"),
            CpuTimeLast5Min = GetInt64(properties, "cpu-time-last-5min"),
            CpuTimeAll = GetInt64(properties, "cpu-time-all"),
            MemoryCurrent = GetInt64(properties, "memory-current"),
            MemoryLast5Min = GetInt64(properties, "memory-last-5min"),
            MemoryTotal = GetInt64(properties, "memory-total"),
            BytesAll = GetInt64(properties, "bytes-all"),
            BytesLast5Min = GetInt64(properties, "bytes-last-5min"),
            ClientIp = GetNormalized(properties, "client-ip"),
            ProcessUuid = GetNormalized(properties, "process"),
            LicenseType = GetNormalized(properties, "license-type"),
            LicenseIssuedByServer = GetBool(properties, "issued-by-server"),
            LicenseNet = GetBool(properties, "net"),
            LicenseSeries = GetNormalized(properties, "series"),
            LicenseShortPresentation = GetNormalized(properties, "short-presentation")
                ?? GetNormalized(properties, "client-license"),
            LicenseFullPresentation = GetNormalized(properties, "full-presentation")
                ?? GetNormalized(properties, "full-name"),
            Properties = properties
        };
    }

    private static string? GetNormalized(IReadOnlyDictionary<string, string> properties, string key)
        => properties.TryGetValue(key, out var value) ? NormalizeValue(value) : null;

    private static long? GetInt64(IReadOnlyDictionary<string, string> properties, string key)
    {
        var raw = GetNormalized(properties, key);
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static bool? GetBool(IReadOnlyDictionary<string, string> properties, string key)
    {
        var raw = GetNormalized(properties, key);
        if (raw is null) return null;
        if (raw.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("on", StringComparison.OrdinalIgnoreCase)
            || raw == "1")
            return true;
        if (raw.Equals("no", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("off", StringComparison.OrdinalIgnoreCase)
            || raw == "0")
            return false;
        return null;
    }

    private static string? NormalizeValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var unquoted = trimmed.Length >= 2 && trimmed.StartsWith('"') && trimmed.EndsWith('"')
            ? trimmed[1..^1]
            : trimmed;
        return string.IsNullOrWhiteSpace(unquoted) ? null : unquoted;
    }
}
