using System.Globalization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class ServerConnectionItemViewModel(OneCServerConnectionProfile profile) : ObservableObject
{
    public OneCServerConnectionProfile Profile { get; } = profile;
    public bool IsDiscovered { get; init; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SourceText))]
    public partial OneCServiceInfo? LocalService { get; set; }
    public string SourceText => LocalService is { } service
        ? $"Локальная служба · {service.State switch { "Stopped" => "Остановлена", "Paused" => "Приостановлена", _ => service.StateDisplayName }}"
        : Profile.RasMode == OneCRasConnectionMode.RemoteServer
            ? "Удалённый RAS · сохранённое подключение"
            : "Сохранённое подключение";
    public string Name => ServerConnectionPresentation.DisplayName(Profile, Environment.MachineName);
    public string AddressText => $"{Profile.EndpointLabel} · Платформа: {Profile.PlatformVersion}";
    public override string ToString() => $"{Name} · {AddressText}";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Summary))] public partial string Status { get; set; } = "Не подключён";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? Warning { get; set; }
    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial bool IsMonitoring { get; set; }
    public OneCServerSessionSnapshot? Snapshot { get; set; }
    public string Summary => Snapshot is not null && string.IsNullOrWhiteSpace(Error)
        ? $"Сеансов: {Snapshot.Clusters.Sum(c => c.Sessions.Count)}" : Status;
}

public sealed record ServerSessionRow(OneCServerConnectionProfile Profile, string ClusterUuid, string ClusterName,
    string InfobaseName, OneCSessionInfo Session)
{
    private static readonly string[] IsoDateFormats =
    [
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd"
    ];

    public string SessionKey => $"{Profile.Id:N}|{ClusterUuid.ToUpperInvariant()}|{Session.Uuid.ToUpperInvariant()}";
    public string ServerText => ServerConnectionPresentation.DisplayName(Profile, Environment.MachineName);
    public string ServerDetails => $"{Profile.EndpointLabel} · Платформа: {Profile.PlatformVersion}";
    public string SessionId => Session.SessionId
        ?? (Session.Properties.TryGetValue("session-id", out var value) ? value : Session.Uuid);
    public long SessionIdNumber => long.TryParse(SessionId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) ? num : long.MaxValue;
    public string UserName => Session.UserName ?? "-";
    public string Host => Session.Host ?? "-";
    public string ApplicationRaw => Session.Application ?? "-";
    public string Application => Session.ApplicationDisplayName;
    public string ApplicationTooltip => string.IsNullOrWhiteSpace(Session.Application) || Application == ApplicationRaw
        ? Application
        : $"{Application} ({ApplicationRaw})";
    public bool IsDesigner => string.Equals(Session.Application, "Designer", StringComparison.OrdinalIgnoreCase);
    public bool IsBackgroundJob => string.Equals(Session.Application, "BackgroundJob", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Session.Application, "SystemBackgroundJob", StringComparison.OrdinalIgnoreCase);
    public bool IsSensitiveSession => IsDesigner || IsBackgroundJob;

    public string StartedAt => FormatDateWithSeconds(Session.StartedAt);
    public DateTime StartedAtSort => ParseDateSort(Session.StartedAt);
    public string LastActiveAt => FormatDateWithSeconds(Session.LastActiveAt);
    public DateTime LastActiveAtSort => ParseDateSort(Session.LastActiveAt);

    public long BlockedByDbmsValue => Session.BlockedByDbms ?? 0;
    public bool IsBlockedByDbms => BlockedByDbmsValue > 0;
    public string BlockedByDbmsText => IsBlockedByDbms ? Session.BlockedByDbms!.Value.ToString(CultureInfo.InvariantCulture) : "-";
    public long BlockedByLsValue => Session.BlockedByLs ?? 0;
    public bool IsBlockedByLs => BlockedByLsValue > 0;
    public string BlockedByLsText => IsBlockedByLs ? Session.BlockedByLs!.Value.ToString(CultureInfo.InvariantCulture) : "-";
    public bool IsBlocked => IsBlockedByDbms || IsBlockedByLs;

    public bool IsHibernate => Session.Hibernate == true;
    public int HibernateSort => IsHibernate ? 1 : 0;
    public string HibernateText => Session.Hibernate switch { true => "Да", false => "Нет", null => "-" };

    public TableCellTone ApplicationTone => IsDesigner
        ? TableCellTone.Accent
        : IsBackgroundJob ? TableCellTone.Neutral : TableCellTone.Default;
    public TableCellTone BlockedByDbmsTone => IsBlockedByDbms ? TableCellTone.Critical : TableCellTone.Neutral;
    public TableCellTone BlockedByLsTone => IsBlockedByLs ? TableCellTone.Attention : TableCellTone.Neutral;
    public TableCellTone HibernateTone => IsHibernate ? TableCellTone.Attention : TableCellTone.Neutral;

    public bool CanOpenInfobase => Guid.TryParse(Session.InfobaseUuid, out var guid) && guid != Guid.Empty;
    public string SessionUuidText => string.IsNullOrWhiteSpace(Session.Uuid) ? "-" : Session.Uuid;
    public string ClusterDisplayText => string.IsNullOrWhiteSpace(ClusterName) ? "-" : ClusterName;
    public string DetailsSubtitle => $"{InfobaseName} · сеанс {SessionId}";

    public long DurationCurrentValue => Session.DurationCurrent ?? -1;
    public string DurationCurrentText => FormatDurationMs(Session.DurationCurrent);
    public string DurationTooltip => $"Текущий: {FormatDurationMs(Session.DurationCurrent)} · СУБД: {FormatDurationMs(Session.DurationCurrentDbms)} · 5 мин: {FormatDurationMs(Session.DurationLast5Min)} · Всего: {FormatDurationMs(Session.DurationAll)}";

    public long CpuTimeValue => Session.CpuTimeCurrent ?? Session.CpuTimeAll ?? -1;
    public string CpuTimeText => FormatDurationMs(Session.CpuTimeCurrent ?? Session.CpuTimeAll);
    public string CpuTimeTooltip => $"Текущее: {FormatDurationMs(Session.CpuTimeCurrent)} · 5 мин: {FormatDurationMs(Session.CpuTimeLast5Min)} · Всего: {FormatDurationMs(Session.CpuTimeAll)}";

    public long MemoryValue => Session.MemoryCurrent ?? long.MinValue;
    public string MemoryText => FormatSignedBytes(Session.MemoryCurrent);
    public string MemoryTooltip => $"Текущая: {FormatSignedBytes(Session.MemoryCurrent)} · 5 мин: {FormatSignedBytes(Session.MemoryLast5Min)} · Всего: {FormatSignedBytes(Session.MemoryTotal)}";

    public long BytesAllValue => Session.BytesAll ?? -1;
    public string BytesAllText => FormatBytes(Session.BytesAll);
    public string BytesLast5MinText => FormatBytes(Session.BytesLast5Min);
    public string DurationCurrentDbmsText => FormatDurationMs(Session.DurationCurrentDbms);
    public string DurationLast5MinText => FormatDurationMs(Session.DurationLast5Min);
    public string DurationAllText => FormatDurationMs(Session.DurationAll);
    public string CpuTimeLast5MinText => FormatDurationMs(Session.CpuTimeLast5Min);
    public string CpuTimeAllText => FormatDurationMs(Session.CpuTimeAll);
    public string MemoryLast5MinText => FormatSignedBytes(Session.MemoryLast5Min);
    public string MemoryTotalText => FormatSignedBytes(Session.MemoryTotal);
    public string LicenseSeriesText => string.IsNullOrWhiteSpace(Session.LicenseSeries) ? "-" : Session.LicenseSeries;
    public string LicenseIssuedByText => Session.LicenseIssuedByServer switch { true => "Сервером", false => "Клиентом", null => "-" };
    public string LicenseScopeText => Session.LicenseNet switch { true => "Сетевая", false => "Локальная", null => "-" };
    public string LicenseFullPresentationText => !string.IsNullOrWhiteSpace(Session.LicenseFullPresentation)
        ? Session.LicenseFullPresentation
        : !string.IsNullOrWhiteSpace(Session.LicenseShortPresentation)
            ? Session.LicenseShortPresentation
            : "-";

    public string ClientIpText => string.IsNullOrWhiteSpace(Session.ClientIp) ? "-" : Session.ClientIp;
    private string? ActiveProcessUuid => Session.ProcessUuid?.Trim() is { Length: > 0 } trimmed
        && !(Guid.TryParse(trimmed, out var guid) && guid == Guid.Empty)
        ? trimmed
        : null;
    public string RphostText => !string.IsNullOrWhiteSpace(Session.ProcessPresentation)
        ? Session.ProcessPresentation
        : ActiveProcessUuid is not { } uuid
            ? "-"
            : uuid.Length > 8 ? uuid[..8] + "…" : uuid;
    public string RphostTooltip => !string.IsNullOrWhiteSpace(Session.ProcessPresentation)
        ? (ActiveProcessUuid is { } uuid ? $"{Session.ProcessPresentation}\nUUID: {uuid}" : Session.ProcessPresentation)
        : ActiveProcessUuid ?? "Процесс rphost не назначен (нет активного вызова)";

    public string LicenseTypeText => FormatLicenseType(Session);
    public string LicenseTooltip
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Session.LicenseFullPresentation))
                parts.Add(Session.LicenseFullPresentation);
            else if (!string.IsNullOrWhiteSpace(Session.LicenseShortPresentation))
                parts.Add(Session.LicenseShortPresentation);
            if (!string.IsNullOrWhiteSpace(Session.LicenseType))
                parts.Add($"Тип: {Session.LicenseType}");
            if (!string.IsNullOrWhiteSpace(Session.LicenseSeries))
                parts.Add($"Серия: {Session.LicenseSeries}");
            if (Session.LicenseIssuedByServer is { } issuedByServer)
                parts.Add(issuedByServer ? "Выдана сервером" : "Выдана клиентом");
            if (Session.LicenseNet is { } net)
                parts.Add(net ? "Сетевая" : "Локальная");
            return parts.Count == 0 ? "Нет данных о лицензии" : string.Join("\n", parts);
        }
    }

    public string ConfirmationText => $"{Profile.EndpointAddress} ({Profile.PlatformVersion}) · {InfobaseName} · {UserName} · {Application} · сеанс {SessionId}";
    public OneCSessionTarget Target => new(Profile.Id, ClusterUuid, Session);
    public override string ToString() => ConfirmationText;

    public bool HasSamePresentation(ServerSessionRow? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Profile == other.Profile
            && string.Equals(ClusterUuid, other.ClusterUuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ClusterName, other.ClusterName, StringComparison.Ordinal)
            && string.Equals(InfobaseName, other.InfobaseName, StringComparison.Ordinal)
            && Session.HasSameContent(other.Session);
    }

    public string BuildSummaryText() => string.Join(Environment.NewLine,
        $"Пользователь: {UserName}",
        $"База: {InfobaseName}",
        $"Приложение: {ApplicationTooltip}",
        $"Компьютер: {Host}",
        $"IP клиента: {ClientIpText}",
        $"Сеанс: {SessionId} ({SessionUuidText})",
        $"Сервер: {ServerText} ({ServerDetails})",
        $"Кластер: {ClusterDisplayText}",
        $"Начало: {StartedAt}",
        $"Активность: {LastActiveAt}",
        $"Спящий: {HibernateText}",
        $"Блокировки: СУБД={BlockedByDbmsText}, 1С={BlockedByLsText}",
        $"Вызов: {DurationTooltip}",
        $"CPU: {CpuTimeTooltip}",
        $"RAM: {MemoryTooltip}",
        $"Обмен: всего {BytesAllText}, 5 мин {BytesLast5MinText}",
        $"rphost: {RphostText}",
        $"Лицензия: {LicenseTypeText} | серия: {LicenseSeriesText} | выдана: {LicenseIssuedByText} | область: {LicenseScopeText}",
        $"Представление лицензии: {LicenseFullPresentationText}");

    private static string FormatDateWithSeconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "-";
        if (TryParseDate(value, out var date))
            return date.Year > 1 ? date.ToString("G") : "-";
        return value;
    }

    private static DateTime ParseDateSort(string? value)
        => TryParseDate(value, out var date) && date.Year > 1 ? date : DateTime.MinValue;

    private static bool TryParseDate(string? value, out DateTime date)
        => DateTime.TryParseExact(value?.Trim(), IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            || DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.None, out date)
            || DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static string FormatDurationMs(long? milliseconds)
    {
        if (milliseconds is null) return "-";
        var ms = milliseconds.Value;
        if (ms < 0) return "-";
        if (ms < 1000) return $"{ms} мс";
        if (ms < 60_000) return $"{ms / 1000.0:0.##} с";
        var span = TimeSpan.FromMilliseconds(ms);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes}:{span.Seconds:D2}";
    }

    public static string FormatBytes(long? bytes)
        => bytes is null || bytes.Value < 0 ? "-" : FormatByteMagnitude(bytes.Value);

    // 1C rac session memory counters (memory-current, memory-last-5min, memory-total) can be negative net deltas.
    public static string FormatSignedBytes(long? bytes)
        => bytes is null
            ? "-"
            : bytes.Value < 0
                ? "-" + FormatByteMagnitude(Math.Abs((double)bytes.Value))
                : FormatByteMagnitude(bytes.Value);

    private static string FormatByteMagnitude(double value)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }
        return unitIndex == 0 ? $"{value:0} {units[unitIndex]}" : $"{value:0.#} {units[unitIndex]}";
    }

    private static string FormatLicenseType(OneCSessionInfo session)
    {
        string? core = session.LicenseType switch
        {
            null or "" => null,
            var t when t.Equals("HASP", StringComparison.OrdinalIgnoreCase) => "HASP",
            var t when t.Equals("soft", StringComparison.OrdinalIgnoreCase) => "Программная",
            var other => other
        };
        if (core is null && !string.IsNullOrWhiteSpace(session.LicenseShortPresentation))
            return session.LicenseShortPresentation;
        if (core is null) return "-";
        return session.LicenseIssuedByServer == true ? $"{core} (серв.)" : core;
    }
}

public sealed record ServerConnectionFilter(Guid? Id, string Name, ServerConnectionItemViewModel? Connection = null,
    string ScopeDescription = "Общий список сеансов")
{
    public string Details => Connection?.AddressText ?? ScopeDescription;
    public string SelectionText => Connection is null ? Name : $"{Name} · {Connection.Profile.PlatformVersion}";
    public override string ToString() => Name;

    public bool HasSamePresentation(ServerConnectionFilter? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Id == other.Id
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(Details, other.Details, StringComparison.Ordinal)
            && string.Equals(SelectionText, other.SelectionText, StringComparison.Ordinal)
            && ReferenceEquals(Connection, other.Connection);
    }
}
