using System.Globalization;

namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCOccupiedLicenseRecord(
    string RecordKey,
    Guid ServerId,
    string ServerLabel,
    bool IsLocalServer,
    string ClusterName,
    OneCOccupiedLicenseInfo License);

public sealed record OneCLicenseExpirationResult(
    OneCLicenseExpirationState State,
    string Text,
    int? DaysRemaining);

public sealed record OneCAvailableLicensePool
{
    public required string PoolKey { get; init; }

    public required OneCAvailableLicenseSourceKind SourceKind { get; init; }

    public required OneCLicenseKind LicenseKind { get; init; }

    public required OneCLicensePoolCategory Category { get; init; }

    public bool IsDeveloperLicense { get; init; }

    public string? CategoryRaw { get; init; }

    public required string SourceLabel { get; init; }

    public Guid? ServerId { get; init; }

    public bool IsLocalSource { get; init; }

    public required string Title { get; init; }

    public string? Series { get; init; }

    public int? TotalCount { get; init; }

    public bool IsStationLicense { get; init; }

    public int ClientOccupiedCount { get; init; }

    public int ServerOccupiedCount { get; init; }

    public int? HaspLoginCount { get; init; }

    public int EffectiveOccupiedCount { get; init; }

    public int? RemainingCount { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public string? ExpiresAtRaw { get; init; }

    public bool IsPerpetual { get; init; }

    public string? StatusOverride { get; init; }

    public OneCLicenseExpirationState? StatusOverrideSeverity { get; init; }

    public IReadOnlyList<string> MatchedOccupiedKeys { get; init; } = [];

    public OneCLocalSoftwareLicenseInfo? SoftwareDetails { get; init; }

    public OneCHaspDeviceInfo? HaspDevice { get; init; }

    public OneCHaspFeatureInfo? HaspFeature { get; init; }

    public OneCHaspPnpDeviceInfo? HaspPnpDevice { get; init; }

    public OneCHaspServiceState? HaspServiceState { get; init; }

    public string? RacFullPresentation { get; init; }

    public string? RacLicenseFile { get; init; }

    public bool? RacNet { get; init; }

    public string? RacSeries { get; init; }

    public string? RacRmngr { get; init; }

    public string? DetailsNote { get; init; }

    public int RacOccupiedTotal => ClientOccupiedCount + ServerOccupiedCount;

    public bool MatchesType(OneCLicenseTypeFilter filter) => filter switch
    {
        OneCLicenseTypeFilter.Soft => LicenseKind == OneCLicenseKind.Soft,
        OneCLicenseTypeFilter.Hasp => LicenseKind == OneCLicenseKind.Hasp,
        _ => true
    };
}

public sealed record OneCAvailableLicenseSummary(
    int PoolCount,
    int TotalKnownSeats,
    bool HasKnownSeats,
    int StationTotalCount,
    int StationFreeCount,
    int UnknownCapacityCount,
    int OccupiedTotalCount,
    int RemainingKnownSeats,
    int SoftPoolCount,
    int HaspPoolCount,
    int ExpiringSoonCount,
    int ExpiredCount)
{
    public static OneCAvailableLicenseSummary Empty { get; } = new(0, 0, false, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public int AttentionCount => ExpiringSoonCount + ExpiredCount;

    public string TotalSeatsText => FormatCapacity(TotalKnownSeats, HasKnownSeats, StationTotalCount);

    public string RemainingSeatsText => FormatCapacity(RemainingKnownSeats, HasKnownSeats, StationFreeCount);

    public OneCLicenseExpirationState AttentionState => ExpiredCount > 0
        ? OneCLicenseExpirationState.Expired
        : ExpiringSoonCount > 0
            ? OneCLicenseExpirationState.ExpiringSoon
            : OneCLicenseExpirationState.None;

    public static OneCAvailableLicenseSummary Compute(
        IEnumerable<OneCAvailableLicensePool> pools,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pools);

        int poolCount = 0, totalSeats = 0, stationTotal = 0, stationFree = 0, unknownCap = 0;
        int occupiedTotal = 0, remainingSeats = 0, softCount = 0, haspCount = 0;
        int expiringSoon = 0, expired = 0;
        var hasKnownSeats = false;

        foreach (var pool in pools)
        {
            poolCount++;
            if (pool.LicenseKind == OneCLicenseKind.Soft) softCount++;
            else if (pool.LicenseKind == OneCLicenseKind.Hasp) haspCount++;

            if (pool.IsStationLicense)
            {
                stationTotal++;
                if ((pool.RemainingCount ?? 0) > 0)
                    stationFree++;
            }
            else if (pool.TotalCount is > 0 and var cap)
            {
                hasKnownSeats = true;
                totalSeats += cap;
                if (pool.RemainingCount is { } rem)
                    remainingSeats += rem;
            }
            else
            {
                unknownCap++;
            }

            // Use primary count + any extra secondary occupied seats on combined/mixed pools so occupied KPI is honest.
            var extraSecondary = pool.Category == OneCLicensePoolCategory.Server
                ? pool.ClientOccupiedCount
                : pool.ServerOccupiedCount;
            var poolOccupied = pool.SourceKind is OneCAvailableLicenseSourceKind.LocalHaspAcc or OneCAvailableLicenseSourceKind.LocalHaspPnp
                ? pool.EffectiveOccupiedCount
                : pool.EffectiveOccupiedCount + extraSecondary;
            occupiedTotal += poolOccupied;

            var expiration = OneCLicensePoolBuilder.EvaluateExpiration(pool, now);
            if (expiration.State == OneCLicenseExpirationState.Expired)
                expired++;
            else if (expiration.State == OneCLicenseExpirationState.ExpiringSoon)
                expiringSoon++;
        }

        return new OneCAvailableLicenseSummary(
            poolCount,
            totalSeats,
            hasKnownSeats,
            stationTotal,
            stationFree,
            unknownCap,
            occupiedTotal,
            remainingSeats,
            softCount,
            haspCount,
            expiringSoon,
            expired);
    }

    private static string FormatCapacity(int seats, bool hasSeats, int stations)
    {
        if (hasSeats && stations > 0)
            return $"{seats} (+{stations} ПК)";
        if (hasSeats)
            return seats.ToString(CultureInfo.InvariantCulture);
        if (stations > 0)
            return $"{stations} ПК";
        return "-";
    }
}

public static class OneCLicensePoolBuilder
{
    public const int ExpiringSoonThresholdDays = 14;
    public const string LocalSourceLabel = "Этот ПК";
    private const string StationKeyNote = "Локальный ключ на одну рабочую станцию (1 ПК). Точное число сеансов на станции определяется лицензионной политикой 1С.";
    private const string DeveloperLicenseNote = "Комбинированная лицензия (для разработчиков): остаток рассчитан по клиентским местам, серверная лицензия рабочего процесса не вычитается из клиентского лимита.";

    public static IReadOnlyList<OneCAvailableLicensePool> Build(
        OneCLocalLicenseInventorySnapshot? localInventory,
        IReadOnlyList<OneCOccupiedLicenseRecord>? occupiedRecords)
    {
        var local = localInventory ?? OneCLocalLicenseInventorySnapshot.Empty;
        var occupied = occupiedRecords ?? [];
        var matchedRecordKeys = new HashSet<string>(StringComparer.Ordinal);
        var pools = new List<OneCAvailableLicensePool>();

        // 1. Local software licenses (.lic)
        var localSoftByCanonicalPath = new Dictionary<string, List<OneCLocalSoftwareLicenseInfo>>(StringComparer.OrdinalIgnoreCase);
        var localSoftByFileName = new Dictionary<string, List<OneCLocalSoftwareLicenseInfo>>(StringComparer.OrdinalIgnoreCase);
        var localSoftByRegNumber = new Dictionary<string, List<OneCLocalSoftwareLicenseInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sw in local.SoftwareLicenses)
        {
            var canonical = OneCSoftwareLicenseParser.NormalizeCanonicalPath(sw.FilePath);
            if (!string.IsNullOrWhiteSpace(canonical))
                AddToMultiMap(localSoftByCanonicalPath, canonical, sw);
            AddToMultiMap(localSoftByFileName, sw.NormalizedFileName, sw);
            if (!string.IsNullOrWhiteSpace(sw.RegistrationNumber))
                AddToMultiMap(localSoftByRegNumber, sw.RegistrationNumber.Trim(), sw);
        }

        var matchedToSoftware = new Dictionary<string, List<OneCOccupiedLicenseRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in occupied)
        {
            if (!record.IsLocalServer || record.License.LicenseKind != OneCLicenseKind.Soft)
                continue;

            OneCLocalSoftwareLicenseInfo? target = null;
            var fileRef = record.License.EffectiveLicenseFile;
            if (!string.IsNullOrWhiteSpace(fileRef))
            {
                var canonical = OneCSoftwareLicenseParser.NormalizeCanonicalPath(fileRef);
                if (canonical is not null && localSoftByCanonicalPath.TryGetValue(canonical, out var byPath) && byPath.Count == 1)
                {
                    target = byPath[0];
                }
                else
                {
                    var normalizedName = OneCSoftwareLicenseParser.NormalizeLicenseFileName(fileRef);
                    if (normalizedName is not null && localSoftByFileName.TryGetValue(normalizedName, out var byName))
                    {
                        if (byName.Count == 1)
                        {
                            target = byName[0];
                        }
                        else if (!string.IsNullOrWhiteSpace(record.License.Series))
                        {
                            var series = record.License.Series.Trim();
                            var byRegInName = byName
                                .Where(s => string.Equals(s.RegistrationNumber?.Trim(), series, StringComparison.OrdinalIgnoreCase))
                                .ToArray();
                            if (byRegInName.Length == 1)
                                target = byRegInName[0];
                        }
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(record.License.Series)
                && localSoftByRegNumber.TryGetValue(record.License.Series.Trim(), out var byReg)
                && byReg.Count == 1)
            {
                target = byReg[0];
            }

            if (target is not null)
            {
                matchedRecordKeys.Add(record.RecordKey);
                AddToMultiMap(matchedToSoftware, target.FilePath, record);
            }
        }

        foreach (var sw in local.SoftwareLicenses
            .OrderBy(static s => s.ProductName ?? s.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static s => s.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            matchedToSoftware.TryGetValue(sw.FilePath, out var matches);
            var matchList = matches ?? [];
            var clientCount = matchList.Count(static r => r.License.OwnerKind == OneCLicenseOwnerKind.Session);
            var serverCount = matchList.Count(static r => r.License.OwnerKind == OneCLicenseOwnerKind.Process);
            var primaryOccupied = sw.Category == OneCLicensePoolCategory.Server ? serverCount : clientCount;
            var remaining = sw.UsersCount is > 0 and var total
                ? Math.Max(0, total - primaryOccupied)
                : (int?)null;

            var title = !string.IsNullOrWhiteSpace(sw.ProductName)
                ? sw.ProductName
                : !string.IsNullOrWhiteSpace(sw.LicenseType)
                    ? $"Программная лицензия ({sw.LicenseType})"
                    : sw.FileName;

            var note = sw.IsDeveloperLicense
                ? DeveloperLicenseNote
                : sw.Category == OneCLicensePoolCategory.Combined
                    ? "Комбинированная лицензия: остаток рассчитан по клиентским местам."
                    : null;

            pools.Add(new OneCAvailableLicensePool
            {
                PoolKey = $"local-soft|{(OneCSoftwareLicenseParser.NormalizeCanonicalPath(sw.FilePath) ?? sw.NormalizedFileName)}",
                SourceKind = OneCAvailableLicenseSourceKind.LocalSoftware,
                LicenseKind = OneCLicenseKind.Soft,
                Category = sw.Category,
                IsDeveloperLicense = sw.IsDeveloperLicense,
                CategoryRaw = sw.LicenseType,
                SourceLabel = LocalSourceLabel,
                ServerId = null,
                IsLocalSource = true,
                Title = title,
                Series = sw.RegistrationNumber,
                TotalCount = sw.UsersCount,
                IsStationLicense = false,
                ClientOccupiedCount = clientCount,
                ServerOccupiedCount = serverCount,
                EffectiveOccupiedCount = primaryOccupied,
                RemainingCount = remaining,
                ExpiresAt = sw.ExpiresAt,
                ExpiresAtRaw = sw.ExpiresAtRaw,
                IsPerpetual = sw.IsPerpetual,
                MatchedOccupiedKeys = matchList.Select(static r => r.RecordKey).ToArray(),
                SoftwareDetails = sw,
                DetailsNote = note
            });
        }

        // 2. Local (and ACC-visible) hardware HASP keys
        var haspCandidates = BuildHaspCandidates(local);
        var matchedToHasp = new Dictionary<string, List<OneCOccupiedLicenseRecord>>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in occupied)
        {
            if (!record.IsLocalServer || record.License.LicenseKind != OneCLicenseKind.Hasp)
                continue;

            var target = MatchLocalHaspCandidate(record.License, haspCandidates);
            if (target is not null)
            {
                matchedRecordKeys.Add(record.RecordKey);
                AddToMultiMap(matchedToHasp, target.PoolKey, record);
            }
        }

        foreach (var candidate in haspCandidates)
        {
            matchedToHasp.TryGetValue(candidate.PoolKey, out var matches);
            var matchList = matches ?? [];
            var clientCount = matchList.Count(static r => r.License.OwnerKind == OneCLicenseOwnerKind.Session);
            var serverCount = matchList.Count(static r => r.License.OwnerKind == OneCLicenseOwnerKind.Process);
            var racTotal = clientCount + serverCount;
            var logc = candidate.Feature?.LoginCount;
            var effectiveOccupied = Math.Max(logc is > 0 ? logc.Value : 0, racTotal);

            int? total = null;
            int? remaining = null;
            var isStation = candidate.IsStation;
            string? note = candidate.Note;

            var racMaxAll = matchList
                .Select(static r => r.License.MaxUsersAll)
                .Where(static v => v is > 0)
                .Select(static v => v!.Value)
                .DefaultIfEmpty(0)
                .Max();
            var racMaxCur = matchList
                .Select(static r => r.License.MaxUsersCurrent)
                .Where(static v => v is > 0)
                .Select(static v => v!.Value)
                .DefaultIfEmpty(0)
                .Max();
            var racLimit = racMaxAll > 0 ? racMaxAll : racMaxCur > 0 ? racMaxCur : 0;

            if (candidate.NetworkLimit is > 0 and var netLimit)
            {
                total = netLimit;
                remaining = Math.Max(0, netLimit - effectiveOccupied);
            }
            else if (isStation)
            {
                total = null;
                remaining = effectiveOccupied > 0 ? 0 : 1;
                note = string.IsNullOrWhiteSpace(note) ? StationKeyNote : $"{StationKeyNote}\n{note}";
            }
            else if (racLimit > 0)
            {
                total = racLimit;
                remaining = Math.Max(0, racLimit - effectiveOccupied);
            }
            else
            {
                total = null;
                remaining = null;
            }

            var category = clientCount > 0 && serverCount > 0
                ? OneCLicensePoolCategory.Combined
                : serverCount > 0
                    ? OneCLicensePoolCategory.Server
                    : clientCount > 0
                        ? OneCLicensePoolCategory.Client
                        : OneCLicensePoolCategory.Unknown;

            var racSeries = matchList.Select(static r => r.License.Series).FirstOrDefault(static s => !string.IsNullOrWhiteSpace(s));
            var series = candidate.Device?.HaspId ?? racSeries;

            pools.Add(new OneCAvailableLicensePool
            {
                PoolKey = candidate.PoolKey,
                SourceKind = candidate.SourceKind,
                LicenseKind = OneCLicenseKind.Hasp,
                Category = category,
                CategoryRaw = candidate.CategoryRaw,
                SourceLabel = candidate.SourceLabel,
                ServerId = null,
                IsLocalSource = candidate.IsLocalSource,
                Title = candidate.Title,
                Series = series,
                TotalCount = total,
                IsStationLicense = isStation,
                ClientOccupiedCount = clientCount,
                ServerOccupiedCount = serverCount,
                HaspLoginCount = logc,
                EffectiveOccupiedCount = effectiveOccupied,
                RemainingCount = remaining,
                ExpiresAt = candidate.Feature?.ExpiresAt,
                ExpiresAtRaw = candidate.Feature?.LicenseText,
                IsPerpetual = candidate.Feature?.IsPerpetual ?? false,
                StatusOverride = candidate.StatusOverride,
                StatusOverrideSeverity = candidate.StatusOverrideSeverity,
                MatchedOccupiedKeys = matchList.Select(static r => r.RecordKey).ToArray(),
                HaspDevice = candidate.Device,
                HaspFeature = candidate.Feature,
                HaspPnpDevice = candidate.PnpDevice,
                HaspServiceState = local.HaspServiceState,
                RacSeries = racSeries,
                DetailsNote = note
            });
        }

        // 3. Unmatched occupied licenses from rac (remote pools or unmatched local records)
        var unmatchedGroups = new Dictionary<string, List<OneCOccupiedLicenseRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in occupied)
        {
            if (matchedRecordKeys.Contains(record.RecordKey))
                continue;

            var groupKey = BuildRemotePoolGroupKey(record);
            AddToMultiMap(unmatchedGroups, groupKey, record);
        }

        foreach (var (groupKey, group) in unmatchedGroups.OrderBy(static p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var first = group[0];
            var license = first.License;
            var clientCount = group.Count(static r => r.License.OwnerKind == OneCLicenseOwnerKind.Session);
            var serverCount = group.Count(static r => r.License.OwnerKind == OneCLicenseOwnerKind.Process);

            var category = clientCount > 0 && serverCount > 0
                ? OneCLicensePoolCategory.Combined
                : serverCount > 0
                    ? OneCLicensePoolCategory.Server
                    : OneCLicensePoolCategory.Client;

            var maxAllValues = group
                .Select(static r => r.License.MaxUsersAll)
                .Where(static v => v is > 0)
                .Select(static v => v!.Value)
                .ToArray();
            int? total = maxAllValues.Length > 0 ? maxAllValues.Max() : null;

            var primaryOccupied = category == OneCLicensePoolCategory.Server ? serverCount : clientCount;
            int? remaining = total is > 0 and var cap ? Math.Max(0, cap - primaryOccupied) : null;

            var normalizedFile = group
                .Select(static r => OneCSoftwareLicenseParser.NormalizeLicenseFileName(r.License.EffectiveLicenseFile))
                .FirstOrDefault(static f => !string.IsNullOrWhiteSpace(f));
            var rawFile = group
                .Select(static r => r.License.EffectiveLicenseFile)
                .FirstOrDefault(static f => !string.IsNullOrWhiteSpace(f));
            var series = group
                .Select(static r => r.License.Series)
                .FirstOrDefault(static s => !string.IsNullOrWhiteSpace(s));
            var shortPres = group
                .Select(static r => r.License.ShortPresentation)
                .FirstOrDefault(static s => !string.IsNullOrWhiteSpace(s));
            var fullPres = group
                .Select(static r => r.License.FullPresentation)
                .FirstOrDefault(static s => !string.IsNullOrWhiteSpace(s));
            var legacyLic = group
                .Select(static r => r.License.License)
                .FirstOrDefault(static s => !string.IsNullOrWhiteSpace(s));
            var net = group
                .Select(static r => r.License.Net)
                .FirstOrDefault(static n => n is not null);
            var rmngr = group
                .Select(static r => FormatRmngr(r.License))
                .FirstOrDefault(static s => !string.IsNullOrWhiteSpace(s));

            var title = !string.IsNullOrWhiteSpace(shortPres)
                ? shortPres
                : !string.IsNullOrWhiteSpace(legacyLic)
                    ? legacyLic
                    : !string.IsNullOrWhiteSpace(normalizedFile)
                        ? normalizedFile
                        : license.LicenseKind == OneCLicenseKind.Hasp
                            ? "Ключ HASP"
                            : "Программная лицензия";

            var sourceLabel = first.IsLocalServer
                ? $"{LocalSourceLabel} ({first.ServerLabel})"
                : first.ServerLabel;

            var note = first.IsLocalServer
                ? "Получено из rac - соответствующий локальный файл .lic или ключ HASP не найден."
                : "Удалённый пул, восстановленный по занятым лицензиям из rac (срок действия и полностью свободные пулы rac не отдаёт).";

            pools.Add(new OneCAvailableLicensePool
            {
                PoolKey = $"rac|{groupKey}",
                SourceKind = OneCAvailableLicenseSourceKind.RemoteRac,
                LicenseKind = license.LicenseKind,
                Category = category,
                SourceLabel = sourceLabel,
                ServerId = first.ServerId,
                IsLocalSource = first.IsLocalServer,
                Title = title,
                Series = series,
                TotalCount = total,
                IsStationLicense = false,
                ClientOccupiedCount = clientCount,
                ServerOccupiedCount = serverCount,
                EffectiveOccupiedCount = primaryOccupied,
                RemainingCount = remaining,
                StatusOverride = "Активна (из rac)",
                StatusOverrideSeverity = OneCLicenseExpirationState.None,
                MatchedOccupiedKeys = group.Select(static r => r.RecordKey).ToArray(),
                RacFullPresentation = fullPres ?? shortPres,
                RacLicenseFile = rawFile,
                RacNet = net,
                RacSeries = series,
                RacRmngr = rmngr,
                DetailsNote = note
            });
        }

        return pools
            .OrderBy(static p => p.IsLocalSource ? 0 : 1)
            .ThenBy(static p => p.SourceLabel, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static p => p.LicenseKind == OneCLicenseKind.Soft ? 0 : p.LicenseKind == OneCLicenseKind.Hasp ? 1 : 2)
            .ThenBy(static p => p.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static p => p.PoolKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static OneCLicenseExpirationResult EvaluateExpiration(OneCAvailableLicensePool pool, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pool);

        if (!string.IsNullOrWhiteSpace(pool.StatusOverride))
        {
            var state = pool.StatusOverrideSeverity ?? OneCLicenseExpirationState.None;
            return new OneCLicenseExpirationResult(state, pool.StatusOverride, null);
        }

        if (pool.HaspFeature is { IsExpired: true })
            return new OneCLicenseExpirationResult(OneCLicenseExpirationState.Expired, "Истекла", 0);

        if (pool.ExpiresAt is { } expiresAt)
        {
            if (expiresAt <= now)
                return new OneCLicenseExpirationResult(OneCLicenseExpirationState.Expired, "Истекла", 0);

            var daysLeft = (int)Math.Ceiling((expiresAt - now).TotalDays);
            if (daysLeft <= ExpiringSoonThresholdDays)
                return new OneCLicenseExpirationResult(OneCLicenseExpirationState.ExpiringSoon, $"Истекает через {daysLeft} дн.", daysLeft);

            return new OneCLicenseExpirationResult(
                OneCLicenseExpirationState.Valid,
                expiresAt.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                daysLeft);
        }

        if (pool.IsPerpetual)
            return new OneCLicenseExpirationResult(OneCLicenseExpirationState.Perpetual, "Бессрочная", null);

        if (!string.IsNullOrWhiteSpace(pool.ExpiresAtRaw))
            return new OneCLicenseExpirationResult(OneCLicenseExpirationState.None, pool.ExpiresAtRaw, null);

        return new OneCLicenseExpirationResult(OneCLicenseExpirationState.None, "-", null);
    }

    private sealed record HaspCandidate(
        string PoolKey,
        OneCAvailableLicenseSourceKind SourceKind,
        string SourceLabel,
        bool IsLocalSource,
        string Title,
        string CategoryRaw,
        int? NetworkLimit,
        bool IsStation,
        bool IsPrimaryFeatureForDevice,
        string? StatusOverride,
        OneCLicenseExpirationState? StatusOverrideSeverity,
        string? Note,
        OneCHaspDeviceInfo? Device,
        OneCHaspFeatureInfo? Feature,
        OneCHaspPnpDeviceInfo? PnpDevice);

    private static List<HaspCandidate> BuildHaspCandidates(OneCLocalLicenseInventorySnapshot local)
    {
        var candidates = new List<HaspCandidate>();
        var featuresByHaspId = new Dictionary<string, List<OneCHaspFeatureInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var feat in local.HaspFeatures)
            AddToMultiMap(featuresByHaspId, feat.HaspId, feat);

        var hasLocalAccDevice = false;
        foreach (var device in local.HaspDevices
            .OrderBy(static d => d.IsLocal ? 0 : 1)
            .ThenBy(static d => d.Model ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static d => d.HaspId, StringComparer.OrdinalIgnoreCase))
        {
            if (device.IsLocal)
                hasLocalAccDevice = true;

            featuresByHaspId.TryGetValue(device.HaspId, out var deviceFeatures);
            var orderedFeatures = (deviceFeatures ?? [])
                .OrderBy(static f => string.Equals(f.FeatureId, "0", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(static f => int.TryParse(f.FeatureId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue)
                .ThenBy(static f => f.FeatureId, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var sourceLabel = device.IsLocal
                ? LocalSourceLabel
                : string.IsNullOrWhiteSpace(device.Location) ? "Сетевой HASP" : device.Location;
            var model = string.IsNullOrWhiteSpace(device.Model) ? "Ключ HASP" : device.Model;
            var vendorText = SentinelLdkJsonParser.FormatVendor(device.VendorId, device.VendorName);
            var (deviceStatus, deviceSeverity) = EvaluateHaspDeviceHealth(device, null);

            if (orderedFeatures.Length == 0)
            {
                candidates.Add(new HaspCandidate(
                    PoolKey: $"hasp-acc|{device.HaspId}|none",
                    SourceKind: OneCAvailableLicenseSourceKind.LocalHaspAcc,
                    SourceLabel: sourceLabel,
                    IsLocalSource: device.IsLocal,
                    Title: model,
                    CategoryRaw: vendorText,
                    NetworkLimit: null,
                    IsStation: false,
                    IsPrimaryFeatureForDevice: true,
                    StatusOverride: deviceStatus ?? "Активен",
                    StatusOverrideSeverity: deviceSeverity ?? OneCLicenseExpirationState.None,
                    Note: "Sentinel ACC не вернул список функций (features) для этого ключа - ёмкость недоступна.",
                    Device: device,
                    Feature: null,
                    PnpDevice: null));
                continue;
            }

            var multiple = orderedFeatures.Length > 1;
            for (var i = 0; i < orderedFeatures.Length; i++)
            {
                var feat = orderedFeatures[i];
                var isNetwork = feat.LoginLimit is > 0;
                var isRemoteNetOnly = !device.IsLocal
                    && !feat.IsLocal
                    && string.Equals(feat.AccessMode, "Net", StringComparison.OrdinalIgnoreCase);
                var isStation = !isNetwork
                    && !isRemoteNetOnly
                    && feat.LoginLimit == -1
                    && (string.Equals(feat.CountMode, "Station", StringComparison.OrdinalIgnoreCase)
                        || device.IsLocal
                        || feat.IsLocal);
                var (status, severity) = EvaluateHaspDeviceHealth(device, feat);
                var title = multiple
                    ? $"{model} (feature {feat.FeatureId})"
                    : model;
                var modeHint = isNetwork
                    ? "сетевой"
                    : isStation
                        ? "локальный"
                        : null;
                var categoryRaw = modeHint is not null ? $"{vendorText}, {modeHint}" : vendorText;

                candidates.Add(new HaspCandidate(
                    PoolKey: $"hasp-acc|{device.HaspId}|{feat.FeatureId}",
                    SourceKind: OneCAvailableLicenseSourceKind.LocalHaspAcc,
                    SourceLabel: sourceLabel,
                    IsLocalSource: device.IsLocal,
                    Title: title,
                    CategoryRaw: categoryRaw,
                    NetworkLimit: isNetwork ? feat.LoginLimit : null,
                    IsStation: isStation,
                    IsPrimaryFeatureForDevice: i == 0,
                    StatusOverride: status,
                    StatusOverrideSeverity: severity,
                    Note: null,
                    Device: device,
                    Feature: feat,
                    PnpDevice: null));
            }
        }

        // Fall back to active Windows PnP USB devices when ACC could not provide local hardware keys.
        if (!hasLocalAccDevice && local.HaspPnpDevices.Count > 0)
        {
            var collapsed = SentinelLdkJsonParser.CollapsePnpDevices(local.HaspPnpDevices);
            var (statusText, severity, note) = DescribePnpFallback(local.HaspServiceState, local.HaspAccReachable);
            for (var i = 0; i < collapsed.Count; i++)
            {
                var pnp = collapsed[i];
                var keySuffix = !string.IsNullOrWhiteSpace(pnp.InstanceKey)
                    ? pnp.InstanceKey.Trim().ToLowerInvariant()
                    : $"{pnp.Name.ToLowerInvariant()}|{i}";

                candidates.Add(new HaspCandidate(
                    PoolKey: $"hasp-pnp|{keySuffix}",
                    SourceKind: OneCAvailableLicenseSourceKind.LocalHaspPnp,
                    SourceLabel: LocalSourceLabel,
                    IsLocalSource: true,
                    Title: pnp.Name,
                    CategoryRaw: "USB-ключ (PnP)",
                    NetworkLimit: null,
                    IsStation: false,
                    IsPrimaryFeatureForDevice: true,
                    StatusOverride: statusText,
                    StatusOverrideSeverity: severity,
                    Note: note,
                    Device: null,
                    Feature: null,
                    PnpDevice: pnp));
            }
        }

        return candidates;
    }

    private static (string? Status, OneCLicenseExpirationState? Severity) EvaluateHaspDeviceHealth(
        OneCHaspDeviceInfo device,
        OneCHaspFeatureInfo? feature)
    {
        if (device.IsCloned)
            return ("Клонирован", OneCLicenseExpirationState.Expired);
        if (device.IsDisabled || feature is { IsDisabled: true })
            return ("Отключён", OneCLicenseExpirationState.Expired);
        if (feature is { IsUnusable: true })
            return ("Непригоден", OneCLicenseExpirationState.Expired);
        if (feature is { IsExpired: true })
            return ("Истекла", OneCLicenseExpirationState.Expired);
        if (!string.IsNullOrWhiteSpace(device.Alarm))
            return ($"Тревога: {device.Alarm}", OneCLicenseExpirationState.Expired);
        return (null, null);
    }

    private static (string Status, OneCLicenseExpirationState Severity, string Note) DescribePnpFallback(
        OneCHaspServiceState serviceState,
        bool accReachable)
    {
        return serviceState switch
        {
            OneCHaspServiceState.Disabled => (
                "hasplms отключена",
                OneCLicenseExpirationState.ExpiringSoon,
                "Ключ обнаружен через Windows PnP, но служба hasplms (Sentinel LDK License Manager) отключена. Включите и запустите службу, чтобы видеть вендора, ёмкость и занятость."),
            OneCHaspServiceState.Stopped => (
                "hasplms остановлена",
                OneCLicenseExpirationState.ExpiringSoon,
                "Ключ обнаружен через Windows PnP, но служба hasplms (Sentinel LDK License Manager) остановлена. Запустите службу, чтобы видеть вендора, ёмкость и занятость."),
            OneCHaspServiceState.NotInstalled => (
                "hasplms не установлена",
                OneCLicenseExpirationState.ExpiringSoon,
                "Ключ обнаружен через Windows PnP, но служба hasplms (Sentinel LDK License Manager) не установлена. Ёмкость и занятость недоступны."),
            OneCHaspServiceState.Running when !accReachable => (
                "Нет ответа 127.0.0.1:1947",
                OneCLicenseExpirationState.ExpiringSoon,
                "Ключ обнаружен через Windows PnP, но Sentinel Admin Control Center не отвечает на 127.0.0.1:1947. Ёмкость и занятость недоступны."),
            OneCHaspServiceState.Running => (
                "Только PnP (нет в hasplms)",
                OneCLicenseExpirationState.ExpiringSoon,
                "Ключ обнаружен через Windows PnP, но hasplms не вернула его в списке локальных устройств."),
            _ => (
                "Статус hasplms неизвестен",
                OneCLicenseExpirationState.ExpiringSoon,
                "Ключ обнаружен через Windows PnP, но состояние службы hasplms определить не удалось.")
        };
    }

    private static HaspCandidate? MatchLocalHaspCandidate(OneCOccupiedLicenseInfo license, List<HaspCandidate> candidates)
    {
        var primary = candidates.Where(static c => c.IsPrimaryFeatureForDevice).ToArray();
        if (primary.Length == 0)
            return null;

        // 1. Direct match by HASP ID or HASP name.
        var series = license.Series?.Trim();
        if (!string.IsNullOrWhiteSpace(series))
        {
            var direct = primary.FirstOrDefault(c => c.Device is not null
                && (string.Equals(c.Device.HaspId, series, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.Device.HaspName, series, StringComparison.OrdinalIgnoreCase)));
            if (direct is not null)
                return direct;
        }

        // Prefer 1C vendor keys (or PnP fallback whose vendor is unknown) when inferring without HASP ID.
        var oneCOrUnknown = primary
            .Where(static c => c.Device is null || SentinelLdkJsonParser.IsOneCVendor(c.Device.VendorId))
            .ToArray();
        if (oneCOrUnknown.Length == 0)
            return null;

        // 2. Network vs station compatibility match (never merge a network HASP into a local station-only key
        // or into a network key whose seat limit explicitly conflicts with rac).
        if (license.Net == true)
        {
            var network = oneCOrUnknown.Where(static c => c.NetworkLimit is > 0).ToArray();
            var hasExplicitLimit = license.MaxUsersAll is > 0 || license.MaxUsersCurrent is > 0;
            if (license.MaxUsersAll is > 0 and var expectedAll)
            {
                var exactAll = network.Where(c => c.NetworkLimit == expectedAll).ToArray();
                if (exactAll.Length == 1)
                    return exactAll[0];
            }
            if (license.MaxUsersCurrent is > 0 and var expectedCur)
            {
                var exactCur = network.Where(c => c.NetworkLimit == expectedCur).ToArray();
                if (exactCur.Length == 1)
                    return exactCur[0];
            }
            if (!hasExplicitLimit && network.Length == 1)
                return network[0];
            if (oneCOrUnknown.Length == 1 && oneCOrUnknown[0].SourceKind == OneCAvailableLicenseSourceKind.LocalHaspPnp)
                return oneCOrUnknown[0];
            return null;
        }

        if (license.Net == false)
        {
            var station = oneCOrUnknown.Where(static c => c.IsStation && c.IsLocalSource).ToArray();
            if (station.Length == 1)
                return station[0];
            if (oneCOrUnknown.Length == 1 && oneCOrUnknown[0].NetworkLimit is null)
                return oneCOrUnknown[0];
            return null;
        }

        // 3. Single unambiguous local HASP key when rac does not specify net.
        var localOnly = oneCOrUnknown.Where(static c => c.IsLocalSource).ToArray();
        return localOnly.Length == 1 ? localOnly[0] : null;
    }

    private static string BuildRemotePoolGroupKey(OneCOccupiedLicenseRecord record)
    {
        var license = record.License;
        var kind = ((int)license.LicenseKind).ToString(CultureInfo.InvariantCulture);
        string identity;
        if (license.LicenseKind == OneCLicenseKind.Soft)
        {
            identity = OneCSoftwareLicenseParser.NormalizeLicenseFileName(license.EffectiveLicenseFile)
                ?? license.Series?.Trim().ToLowerInvariant()
                ?? license.ShortPresentation?.Trim().ToLowerInvariant()
                ?? license.FullPresentation?.Trim().ToLowerInvariant()
                ?? "soft-unknown";
        }
        else if (license.LicenseKind == OneCLicenseKind.Hasp)
        {
            identity = !string.IsNullOrWhiteSpace(license.Series)
                ? $"series:{license.Series.Trim().ToLowerInvariant()}"
                : $"hasp:{(license.Net?.ToString() ?? "u")}:{(license.MaxUsersAll?.ToString(CultureInfo.InvariantCulture) ?? "u")}:{(license.ShortPresentation?.Trim().ToLowerInvariant() ?? string.Empty)}";
        }
        else
        {
            identity = OneCSoftwareLicenseParser.NormalizeLicenseFileName(license.EffectiveLicenseFile)
                ?? license.Series?.Trim().ToLowerInvariant()
                ?? license.ShortPresentation?.Trim().ToLowerInvariant()
                ?? "other-unknown";
        }

        return $"{record.ServerId:N}|{kind}|{identity}";
    }

    private static string? FormatRmngr(OneCOccupiedLicenseInfo license)
    {
        var address = !string.IsNullOrWhiteSpace(license.RmngrAddress)
            ? (license.RmngrPort is { } port ? $"{license.RmngrAddress}:{port}" : license.RmngrAddress)
            : (license.RmngrPort is { } onlyPort ? $":{onlyPort}" : null);
        var pid = license.RmngrPid is { } p ? $"PID {p}" : null;
        return (address, pid) switch
        {
            (not null, not null) => $"{address} ({pid})",
            (not null, null) => address,
            (null, not null) => pid,
            _ => null
        };
    }

    private static void AddToMultiMap<TKey, TValue>(Dictionary<TKey, List<TValue>> map, TKey key, TValue value)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }
        list.Add(value);
    }
}
