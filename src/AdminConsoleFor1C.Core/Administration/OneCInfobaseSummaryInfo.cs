using System.Globalization;

namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCInfobaseSummaryInfo
{
    public required string Uuid { get; init; }

    public string? ClusterUuid { get; init; }

    public string? Name { get; init; }

    public string? Description { get; init; }

    public string? Dbms { get; init; }

    public string? DbServer { get; init; }

    public string? DbName { get; init; }

    public string? DbUser { get; init; }

    public string? Locale { get; init; }

    public string? DateOffset { get; init; }

    public string? SecurityLevel { get; init; }

    public string? LicenseDistribution { get; init; }

    public string? SessionsDeny { get; init; }

    public string? ScheduledJobsDeny { get; init; }

    public string? DeniedFrom { get; init; }

    public string? DeniedTo { get; init; }

    public string? DeniedMessage { get; init; }

    public string? DeniedParameter { get; init; }

    public string? PermissionCode { get; init; }

    public bool HasDetailedInfo { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool HasSameContent(OneCInfobaseSummaryInfo? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return string.Equals(Uuid, other.Uuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ClusterUuid, other.ClusterUuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(Description, other.Description, StringComparison.Ordinal)
            && string.Equals(Dbms, other.Dbms, StringComparison.Ordinal)
            && string.Equals(DbServer, other.DbServer, StringComparison.Ordinal)
            && string.Equals(DbName, other.DbName, StringComparison.Ordinal)
            && string.Equals(DbUser, other.DbUser, StringComparison.Ordinal)
            && string.Equals(Locale, other.Locale, StringComparison.Ordinal)
            && string.Equals(DateOffset, other.DateOffset, StringComparison.Ordinal)
            && string.Equals(SecurityLevel, other.SecurityLevel, StringComparison.Ordinal)
            && string.Equals(LicenseDistribution, other.LicenseDistribution, StringComparison.Ordinal)
            && string.Equals(SessionsDeny, other.SessionsDeny, StringComparison.Ordinal)
            && string.Equals(ScheduledJobsDeny, other.ScheduledJobsDeny, StringComparison.Ordinal)
            && string.Equals(DeniedFrom, other.DeniedFrom, StringComparison.Ordinal)
            && string.Equals(DeniedTo, other.DeniedTo, StringComparison.Ordinal)
            && string.Equals(DeniedMessage, other.DeniedMessage, StringComparison.Ordinal)
            && string.Equals(DeniedParameter, other.DeniedParameter, StringComparison.Ordinal)
            && string.Equals(PermissionCode, other.PermissionCode, StringComparison.Ordinal)
            && HasDetailedInfo == other.HasDetailedInfo;
    }

    public static bool NullableHasSameContent(OneCInfobaseSummaryInfo? left, OneCInfobaseSummaryInfo? right)
        => ReferenceEquals(left, right) || (left is not null && left.HasSameContent(right));

    public string NameText => string.IsNullOrWhiteSpace(Name) ? "Информационная база" : Name;
    public override string ToString() => NameText;

    public string UuidText => string.IsNullOrWhiteSpace(Uuid) ? "-" : Uuid;

    public string ClusterUuidText => string.IsNullOrWhiteSpace(ClusterUuid) ? "-" : ClusterUuid;

    public string DescriptionText => string.IsNullOrWhiteSpace(Description) ? "-" : Description;

    public string DbmsText => string.IsNullOrWhiteSpace(Dbms) ? "-" : FormatDbms(Dbms);

    public string DbServerText => string.IsNullOrWhiteSpace(DbServer) ? "-" : DbServer;

    public string DbNameText => string.IsNullOrWhiteSpace(DbName) ? "-" : DbName;

    public string DbUserText => string.IsNullOrWhiteSpace(DbUser) ? "-" : DbUser;

    public string LocaleText => string.IsNullOrWhiteSpace(Locale) ? "-" : Locale;

    public string DateOffsetText => string.IsNullOrWhiteSpace(DateOffset) ? "-" : DateOffset;

    public string SecurityLevelText => string.IsNullOrWhiteSpace(SecurityLevel) ? "-" : FormatSecurityLevel(SecurityLevel);

    public string LicenseDistributionText => string.IsNullOrWhiteSpace(LicenseDistribution) ? "-" : FormatLicenseDistribution(LicenseDistribution);

    public string PermissionCodeText => string.IsNullOrWhiteSpace(PermissionCode) ? "-" : PermissionCode;

    public string DeniedMessageText => string.IsNullOrWhiteSpace(DeniedMessage) ? "-" : DeniedMessage;

    public string DeniedParameterText => string.IsNullOrWhiteSpace(DeniedParameter) ? "-" : DeniedParameter;

    public string? DeniedFromInput => FormatRacDateTimeInput(DeniedFrom);

    public string? DeniedToInput => FormatRacDateTimeInput(DeniedTo);

    public string DeniedPeriodText
    {
        get
        {
            var from = FormatRacDateTime(DeniedFrom);
            var to = FormatRacDateTime(DeniedTo);
            if (from is null && to is null) return "-";
            if (from is not null && to is not null) return $"{from} - {to}";
            return from is not null ? $"с {from}" : $"по {to}";
        }
    }

    public bool IsAnyLockActive => AreSessionsDenied || AreScheduledJobsDenied;

    public bool AreSessionsDenied => string.Equals(SessionsDeny, "on", StringComparison.OrdinalIgnoreCase);

    public bool AreScheduledJobsDenied => string.Equals(ScheduledJobsDeny, "on", StringComparison.OrdinalIgnoreCase);

    public bool AreSessionsAllowed => !AreSessionsDenied;

    public bool AreScheduledJobsAllowed => !AreScheduledJobsDenied;

    public string SessionsAccessText => AreSessionsAllowed ? "Разрешен" : "Запрещен";

    public string ScheduledJobsAccessText => AreScheduledJobsAllowed ? "Выполняются" : "Заблокированы";

    public string DatabaseText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Dbms))
            {
                parts.Add($"СУБД: {FormatDbms(Dbms)}");
            }

            if (!string.IsNullOrWhiteSpace(DbServer))
            {
                parts.Add($"Сервер: {DbServer}");
            }

            if (!string.IsNullOrWhiteSpace(DbName))
            {
                parts.Add($"База: {DbName}");
            }

            if (!string.IsNullOrWhiteSpace(DbUser))
            {
                parts.Add($"Пользователь: {DbUser}");
            }

            var text = string.Join(Environment.NewLine, parts);
            return string.IsNullOrWhiteSpace(text) ? "-" : text;
        }
    }

    public string SecurityText => string.IsNullOrWhiteSpace(SecurityLevel)
        ? "-"
        : $"Защищенное соединение: {FormatSecurityLevel(SecurityLevel)}";

    public string LicenseText => string.IsNullOrWhiteSpace(LicenseDistribution)
        ? "Лицензии: -"
        : $"Лицензии: {FormatLicenseDistribution(LicenseDistribution)}";

    public string SecurityAndLicensingText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(SecurityText) && SecurityText != "-")
            {
                parts.Add(SecurityText);
            }

            if (!string.IsNullOrWhiteSpace(LicenseText) && LicenseText != "Лицензии: -")
            {
                parts.Add(LicenseText);
            }

            return parts.Count == 0 ? "-" : string.Join(Environment.NewLine, parts);
        }
    }

    public string RestrictionsText
    {
        get
        {
            var restrictions = new List<string>();
            if (!string.IsNullOrWhiteSpace(LicenseDistribution))
            {
                restrictions.Add($"Лицензии: {FormatLicenseDistribution(LicenseDistribution)}");
            }

            if (!string.IsNullOrWhiteSpace(SessionsDeny))
            {
                restrictions.Add($"Вход пользователей: {FormatSessionsDenyFlag(SessionsDeny)}");
            }

            if (!string.IsNullOrWhiteSpace(ScheduledJobsDeny))
            {
                restrictions.Add($"Регламентные задания: {FormatScheduledJobsDenyFlag(ScheduledJobsDeny)}");
            }

            return restrictions.Count == 0 ? "-" : string.Join(Environment.NewLine, restrictions);
        }
    }

    public static OneCInfobaseSummaryInfo FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        properties.TryGetValue("infobase", out var uuid);
        properties.TryGetValue("cluster", out var clusterUuid);
        properties.TryGetValue("name", out var name);
        properties.TryGetValue("descr", out var description);
        properties.TryGetValue("dbms", out var dbms);
        properties.TryGetValue("db-server", out var dbServer);
        properties.TryGetValue("db-name", out var dbName);
        properties.TryGetValue("db-user", out var dbUser);
        properties.TryGetValue("locale", out var locale);
        properties.TryGetValue("date-offset", out var dateOffset);
        properties.TryGetValue("security-level", out var securityLevel);
        properties.TryGetValue("license-distribution", out var licenseDistribution);
        properties.TryGetValue("sessions-deny", out var sessionsDeny);
        properties.TryGetValue("scheduled-jobs-deny", out var scheduledJobsDeny);
        properties.TryGetValue("denied-from", out var deniedFrom);
        properties.TryGetValue("denied-to", out var deniedTo);
        properties.TryGetValue("denied-message", out var deniedMessage);
        properties.TryGetValue("denied-parameter", out var deniedParameter);
        properties.TryGetValue("permission-code", out var permissionCode);

        return new OneCInfobaseSummaryInfo
        {
            Uuid = NormalizeValue(uuid) ?? string.Empty,
            ClusterUuid = NormalizeValue(clusterUuid),
            Name = NormalizeValue(name),
            Description = NormalizeValue(description),
            Dbms = NormalizeValue(dbms),
            DbServer = NormalizeValue(dbServer),
            DbName = NormalizeValue(dbName),
            DbUser = NormalizeValue(dbUser),
            Locale = NormalizeValue(locale),
            DateOffset = NormalizeValue(dateOffset),
            SecurityLevel = NormalizeValue(securityLevel),
            LicenseDistribution = NormalizeValue(licenseDistribution),
            SessionsDeny = NormalizeValue(sessionsDeny),
            ScheduledJobsDeny = NormalizeValue(scheduledJobsDeny),
            DeniedFrom = NormalizeValue(deniedFrom),
            DeniedTo = NormalizeValue(deniedTo),
            DeniedMessage = NormalizeValue(deniedMessage),
            DeniedParameter = NormalizeValue(deniedParameter),
            PermissionCode = NormalizeValue(permissionCode),
            HasDetailedInfo = !string.IsNullOrWhiteSpace(dbms)
                || !string.IsNullOrWhiteSpace(dbServer)
                || !string.IsNullOrWhiteSpace(dbName)
                || !string.IsNullOrWhiteSpace(sessionsDeny)
                || !string.IsNullOrWhiteSpace(scheduledJobsDeny),
            Properties = properties
        };
    }

    private static string FormatDbms(string value)
    {
        return value switch
        {
            "MSSQLServer" => "MS SQL Server",
            "PostgreSQL" => "PostgreSQL",
            "IBMDB2" => "IBM DB2",
            "OracleDatabase" => "Oracle Database",
            _ => value
        };
    }

    private static string FormatSecurityLevel(string value)
    {
        return value switch
        {
            "0" => "выключено",
            "1" => "только соединение",
            "2" => "постоянно",
            _ => value
        };
    }

    private static string FormatLicenseDistribution(string value)
    {
        return value switch
        {
            "allow" => "выдаются",
            "deny" => "запрещены",
            _ => value
        };
    }

    private static string FormatSessionsDenyFlag(string value)
    {
        return value switch
        {
            "on" => "запрещен",
            "off" => "разрешен",
            _ => value
        };
    }

    private static string FormatScheduledJobsDenyFlag(string value)
    {
        return value switch
        {
            "on" => "заблокированы",
            "off" => "выполняются",
            _ => value
        };
    }

    private static string? FormatRacDateTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed)
            || DateTime.TryParse(value, out parsed)
            ? parsed.Year <= 1 ? null : parsed.ToString("G")
            : value;
    }

    private static string? FormatRacDateTimeInput(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed)
            || DateTime.TryParse(value, out parsed)
            ? parsed.Year <= 1 ? null : parsed.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
            : value;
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
