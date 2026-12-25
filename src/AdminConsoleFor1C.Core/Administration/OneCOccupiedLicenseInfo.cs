namespace AdminConsoleFor1C.Core.Administration;

public enum OneCLicenseOwnerKind
{
    Process = 0,
    Session = 1
}

public enum OneCLicenseKind
{
    Unknown = 0,
    Soft = 1,
    Hasp = 2,
    Other = 3
}

public enum OneCLicenseCategoryFilter
{
    All = 0,
    Client = 1,
    Server = 2
}

public enum OneCLicenseTypeFilter
{
    All = 0,
    Soft = 1,
    Hasp = 2
}

public sealed record OneCLicenseSummary(
    int TotalCount,
    int ClientCount,
    int ServerCount,
    int SoftCount,
    int HaspCount,
    int IssuedByServerCount)
{
    public static OneCLicenseSummary Empty { get; } = new(0, 0, 0, 0, 0, 0);

    public static OneCLicenseSummary Compute(IEnumerable<OneCOccupiedLicenseInfo> licenses)
    {
        ArgumentNullException.ThrowIfNull(licenses);
        int total = 0, client = 0, server = 0, soft = 0, hasp = 0, issuedByServer = 0;
        foreach (var item in licenses)
        {
            total++;
            if (item.OwnerKind == OneCLicenseOwnerKind.Session) client++;
            else if (item.OwnerKind == OneCLicenseOwnerKind.Process) server++;

            switch (item.LicenseKind)
            {
                case OneCLicenseKind.Soft: soft++; break;
                case OneCLicenseKind.Hasp: hasp++; break;
            }

            if (item.IssuedByServer == true) issuedByServer++;
        }

        return new(total, client, server, soft, hasp, issuedByServer);
    }
}

public sealed record OneCOccupiedLicenseInfo
{
    public required OneCLicenseOwnerKind OwnerKind { get; init; }

    public string? ProcessUuid { get; init; }

    public int? Pid { get; init; }

    public string? ProcessHost { get; init; }

    public int? ProcessPort { get; init; }

    public string? SessionUuid { get; init; }

    public string? SessionId { get; init; }

    public string? InfobaseUuid { get; init; }

    public string? InfobaseName { get; init; }

    public string? UserName { get; init; }

    public string? Host { get; init; }

    public string? AppId { get; init; }

    public string? ClientIp { get; init; }

    public string? License { get; init; }

    // 1C rac 8.3/8.5 commonly emit the license URI/path in "full-name" (e.g. file://...lic).
    public string? LicenseFile { get; init; }

    public string? FullName { get; init; }

    public string? Series { get; init; }

    public bool? IssuedByServer { get; init; }

    public string? LicenseType { get; init; }

    public bool? Net { get; init; }

    public int? MaxUsersAll { get; init; }

    public int? MaxUsersCurrent { get; init; }

    public string? RmngrAddress { get; init; }

    public int? RmngrPort { get; init; }

    public int? RmngrPid { get; init; }

    public string? ShortPresentation { get; init; }

    public string? FullPresentation { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool HasSameContent(OneCOccupiedLicenseInfo? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return OwnerKind == other.OwnerKind
            && string.Equals(ProcessUuid, other.ProcessUuid, StringComparison.OrdinalIgnoreCase)
            && Pid == other.Pid
            && string.Equals(ProcessHost, other.ProcessHost, StringComparison.Ordinal)
            && ProcessPort == other.ProcessPort
            && string.Equals(SessionUuid, other.SessionUuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(SessionId, other.SessionId, StringComparison.Ordinal)
            && string.Equals(InfobaseUuid, other.InfobaseUuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(InfobaseName, other.InfobaseName, StringComparison.Ordinal)
            && string.Equals(UserName, other.UserName, StringComparison.Ordinal)
            && string.Equals(Host, other.Host, StringComparison.Ordinal)
            && string.Equals(AppId, other.AppId, StringComparison.Ordinal)
            && string.Equals(ClientIp, other.ClientIp, StringComparison.Ordinal)
            && string.Equals(License, other.License, StringComparison.Ordinal)
            && string.Equals(LicenseFile, other.LicenseFile, StringComparison.Ordinal)
            && string.Equals(FullName, other.FullName, StringComparison.Ordinal)
            && string.Equals(Series, other.Series, StringComparison.Ordinal)
            && IssuedByServer == other.IssuedByServer
            && string.Equals(LicenseType, other.LicenseType, StringComparison.Ordinal)
            && Net == other.Net
            && MaxUsersAll == other.MaxUsersAll
            && MaxUsersCurrent == other.MaxUsersCurrent
            && string.Equals(RmngrAddress, other.RmngrAddress, StringComparison.Ordinal)
            && RmngrPort == other.RmngrPort
            && RmngrPid == other.RmngrPid
            && string.Equals(ShortPresentation, other.ShortPresentation, StringComparison.Ordinal)
            && string.Equals(FullPresentation, other.FullPresentation, StringComparison.Ordinal);
    }

    public string? EffectiveLicenseFile => LicenseFile ?? FullName;

    public OneCLicenseKind LicenseKind
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(LicenseType))
            {
                if (LicenseType.Equals("soft", StringComparison.OrdinalIgnoreCase))
                    return OneCLicenseKind.Soft;
                if (LicenseType.Equals("HASP", StringComparison.OrdinalIgnoreCase))
                    return OneCLicenseKind.Hasp;
                return OneCLicenseKind.Other;
            }

            if (EffectiveLicenseFile is { } file
                && (file.EndsWith(".lic", StringComparison.OrdinalIgnoreCase)
                    || file.StartsWith("file://", StringComparison.OrdinalIgnoreCase)))
            {
                return OneCLicenseKind.Soft;
            }

            return OneCLicenseKind.Unknown;
        }
    }

    public bool HasLicenseData =>
        License is not null
        || LicenseFile is not null
        || FullName is not null
        || Series is not null
        || LicenseType is not null
        || ShortPresentation is not null
        || FullPresentation is not null;

    public bool MatchesCategory(OneCLicenseCategoryFilter filter) => filter switch
    {
        OneCLicenseCategoryFilter.Client => OwnerKind == OneCLicenseOwnerKind.Session,
        OneCLicenseCategoryFilter.Server => OwnerKind == OneCLicenseOwnerKind.Process,
        _ => true
    };

    public bool MatchesType(OneCLicenseTypeFilter filter) => filter switch
    {
        OneCLicenseTypeFilter.Soft => LicenseKind == OneCLicenseKind.Soft,
        OneCLicenseTypeFilter.Hasp => LicenseKind == OneCLicenseKind.Hasp,
        _ => true
    };

    public static OneCOccupiedLicenseInfo FromProperties(
        IReadOnlyDictionary<string, string> properties,
        OneCLicenseOwnerKind ownerKind)
    {
        var fullName = RacPropertyReader.GetString(properties, "full-name");
        var licenseFile = RacPropertyReader.GetString(properties, "license-file");
        var host = RacPropertyReader.GetString(properties, "host");
        var server = RacPropertyReader.GetString(properties, "server");

        return new OneCOccupiedLicenseInfo
        {
            OwnerKind = ownerKind,
            ProcessUuid = RacPropertyReader.GetNonEmptyGuid(properties, "process"),
            Pid = RacPropertyReader.GetPositiveInt32(properties, "pid"),
            ProcessHost = ownerKind == OneCLicenseOwnerKind.Process ? host ?? server : server,
            ProcessPort = RacPropertyReader.GetPositiveInt32(properties, "port"),
            SessionUuid = RacPropertyReader.GetNonEmptyGuid(properties, "session"),
            SessionId = RacPropertyReader.GetString(properties, "session-id"),
            InfobaseUuid = RacPropertyReader.GetNonEmptyGuid(properties, "infobase"),
            UserName = RacPropertyReader.GetString(properties, "user-name"),
            Host = host,
            AppId = RacPropertyReader.GetString(properties, "app-id"),
            ClientIp = RacPropertyReader.GetString(properties, "client-ip"),
            License = RacPropertyReader.GetString(properties, "license")
                ?? RacPropertyReader.GetString(properties, "client-license")
                ?? RacPropertyReader.GetString(properties, "server-license"),
            LicenseFile = licenseFile ?? fullName,
            FullName = fullName,
            Series = RacPropertyReader.GetString(properties, "series"),
            IssuedByServer = RacPropertyReader.GetBool(properties, "issued-by-server"),
            LicenseType = RacPropertyReader.GetString(properties, "license-type"),
            Net = RacPropertyReader.GetBool(properties, "net"),
            MaxUsersAll = RacPropertyReader.GetInt32(properties, "max-users-all"),
            MaxUsersCurrent = RacPropertyReader.GetInt32(properties, "max-users-cur"),
            RmngrAddress = RacPropertyReader.GetString(properties, "rmngr-address"),
            RmngrPort = RacPropertyReader.GetPositiveInt32(properties, "rmngr-port"),
            RmngrPid = RacPropertyReader.GetPositiveInt32(properties, "rmngr-pid"),
            ShortPresentation = RacPropertyReader.GetString(properties, "short-presentation"),
            FullPresentation = RacPropertyReader.GetString(properties, "full-presentation"),
            Properties = properties
        };
    }

    public static IReadOnlyList<OneCOccupiedLicenseInfo> ParseProcessLicenses(string? output)
        => ParseLicenses(output, OneCLicenseOwnerKind.Process);

    public static IReadOnlyList<OneCOccupiedLicenseInfo> ParseSessionLicenses(string? output)
        => ParseLicenses(output, OneCLicenseOwnerKind.Session);

    private static IReadOnlyList<OneCOccupiedLicenseInfo> ParseLicenses(string? output, OneCLicenseOwnerKind ownerKind)
    {
        var objects = OneCRacOutputParser.ParseObjects(output);
        if (objects.Count == 0)
            return [];

        var results = new List<OneCOccupiedLicenseInfo>(objects.Count);
        OneCOccupiedLicenseInfo? currentOwner = null;
        var ownerKey = ownerKind == OneCLicenseOwnerKind.Process ? "process" : "session";

        foreach (var obj in objects)
        {
            var hasOwnerKey = obj.ContainsKey(ownerKey);
            var ownerGuid = Guid.Empty;
            var hasOwner = hasOwnerKey
                && RacPropertyReader.TryParseNonEmptyGuid(RacPropertyReader.GetString(obj, ownerKey), out ownerGuid);
            var parsed = FromProperties(obj, ownerKind);
            if (hasOwnerKey)
            {
                if (!hasOwner)
                {
                    currentOwner = null;
                    continue;
                }

                // If rac repeats the same owner GUID without repeating owner metadata, keep the known metadata.
                var previousOwnerId = ownerKind == OneCLicenseOwnerKind.Process
                    ? currentOwner?.ProcessUuid
                    : currentOwner?.SessionUuid;
                if (currentOwner is not null
                    && Guid.TryParse(previousOwnerId, out var previousGuid)
                    && previousGuid == ownerGuid)
                {
                    parsed = InheritOwner(parsed, currentOwner);
                }

                currentOwner = parsed;
            }
            else if (currentOwner is not null && parsed.HasLicenseData)
            {
                // Multi-license rac output may emit continuation blocks without repeating the parent owner header.
                parsed = InheritOwner(parsed, currentOwner);
            }
            else
            {
                currentOwner = null;
                continue;
            }

            if (parsed.HasLicenseData)
                results.Add(parsed);
        }

        return results;
    }

    private static OneCOccupiedLicenseInfo InheritOwner(OneCOccupiedLicenseInfo parsed, OneCOccupiedLicenseInfo owner)
        => parsed with
        {
            ProcessUuid = parsed.ProcessUuid ?? owner.ProcessUuid,
            Pid = parsed.Pid ?? owner.Pid,
            ProcessHost = parsed.ProcessHost ?? owner.ProcessHost,
            ProcessPort = parsed.ProcessPort ?? owner.ProcessPort,
            SessionUuid = parsed.SessionUuid ?? owner.SessionUuid,
            SessionId = parsed.SessionId ?? owner.SessionId,
            InfobaseUuid = parsed.InfobaseUuid ?? owner.InfobaseUuid,
            UserName = parsed.UserName ?? owner.UserName,
            Host = parsed.Host ?? owner.Host,
            AppId = parsed.AppId ?? owner.AppId,
            ClientIp = parsed.ClientIp ?? owner.ClientIp
        };

    public static IReadOnlyList<OneCOccupiedLicenseInfo> EnrichSessionLicenses(
        IReadOnlyList<OneCOccupiedLicenseInfo> licenses,
        IReadOnlyList<OneCSessionInfo> sessions,
        IReadOnlyDictionary<string, string> infobaseNames)
    {
        if (licenses.Count == 0)
            return licenses;

        var sessionMap = new Dictionary<Guid, OneCSessionInfo>();
        foreach (var session in sessions)
        {
            if (Guid.TryParse(session.Uuid, out var guid))
                sessionMap[guid] = session;
        }

        var normalizedInfobases = new Dictionary<Guid, string>();
        foreach (var pair in infobaseNames)
        {
            if (Guid.TryParse(pair.Key, out var guid) && !string.IsNullOrWhiteSpace(pair.Value))
                normalizedInfobases[guid] = pair.Value;
        }

        return licenses.Select(license =>
        {
            var updated = license;
            if (Guid.TryParse(license.SessionUuid, out var sessionGuid)
                && sessionMap.TryGetValue(sessionGuid, out var session))
            {
                updated = updated with
                {
                    SessionId = updated.SessionId ?? session.SessionId,
                    InfobaseUuid = updated.InfobaseUuid ?? session.InfobaseUuid,
                    UserName = updated.UserName ?? session.UserName,
                    Host = updated.Host ?? session.Host,
                    AppId = updated.AppId ?? session.Application,
                    ClientIp = updated.ClientIp ?? session.ClientIp
                };
            }

            if (updated.InfobaseName is null
                && Guid.TryParse(updated.InfobaseUuid, out var ibGuid)
                && normalizedInfobases.TryGetValue(ibGuid, out var ibName))
            {
                updated = updated with { InfobaseName = ibName };
            }

            return updated;
        }).ToArray();
    }
}
