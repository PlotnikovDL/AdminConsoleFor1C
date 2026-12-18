using System.Globalization;

namespace AdminConsoleFor1C.Core.Administration;

// Class (not record) so passwords are never leaked by synthesized ToString().
public sealed class OneCInfobaseCredentials(string? userName, string? password)
{
    public string? UserName { get; } = string.IsNullOrWhiteSpace(userName) ? null : userName.Trim();

    public string? Password { get; } = password;

    public bool HasUserName => !string.IsNullOrWhiteSpace(UserName);

    public override string ToString() => HasUserName ? $"OneCInfobaseCredentials(User={UserName})" : "OneCInfobaseCredentials(None)";
}

public sealed record OneCInfobaseTarget(Guid ConnectionId, string ClusterUuid, string InfobaseUuid, string? ExpectedName = null)
{
    public void Validate(OneCServerConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (ConnectionId != profile.Id)
            throw new ArgumentException("Информационная база не относится к выбранному подключению.");
        if (!Guid.TryParse(ClusterUuid, out _))
            throw new ArgumentException("Некорректный идентификатор кластера.");
        if (!Guid.TryParse(InfobaseUuid, out _))
            throw new ArgumentException("Некорректный идентификатор информационной базы.");
    }
}

// Null properties are omitted from `rac infobase update` so unrelated settings are preserved.
public sealed record OneCInfobaseUpdateOptions
{
    public bool? SessionsDeny { get; init; }

    public bool? ScheduledJobsDeny { get; init; }

    public string? DeniedFrom { get; init; }

    public string? DeniedTo { get; init; }

    public string? DeniedMessage { get; init; }

    public string? DeniedParameter { get; init; }

    public string? PermissionCode { get; init; }

    public string? LicenseDistribution { get; init; }

    public string? Description { get; init; }

    public string? Dbms { get; init; }

    public string? DbServer { get; init; }

    public string? DbName { get; init; }

    public string? DbUser { get; init; }

    public bool HasChanges =>
        SessionsDeny is not null
        || ScheduledJobsDeny is not null
        || DeniedFrom is not null
        || DeniedTo is not null
        || DeniedMessage is not null
        || DeniedParameter is not null
        || PermissionCode is not null
        || LicenseDistribution is not null
        || Description is not null
        || Dbms is not null
        || DbServer is not null
        || DbName is not null
        || DbUser is not null;

    public void Validate(bool hasDatabasePasswordChange = false)
    {
        if (!HasChanges && !hasDatabasePasswordChange)
            throw new ArgumentException("Не указаны параметры информационной базы для изменения.");
        if (LicenseDistribution is not null
            && !string.Equals(LicenseDistribution, "allow", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(LicenseDistribution, "deny", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Параметр выдачи лицензий должен иметь значение allow или deny.");
        if (Dbms is not null && Dbms is not ("MSSQLServer" or "PostgreSQL" or "IBMDB2" or "OracleDatabase"))
            throw new ArgumentException("Выберите поддерживаемую СУБД.");
        ValidateOptionalRequiredText(DbServer, "Сервер баз данных");
        ValidateOptionalRequiredText(DbName, "Имя базы данных");
        ValidateNoControlChars(DbUser, "Пользователь СУБД");
        var from = ParseOptionalDateTime(DeniedFrom, "Начало периода блокировки");
        var to = ParseOptionalDateTime(DeniedTo, "Конец периода блокировки");
        if (from is not null && to is not null && from > to)
            throw new ArgumentException("Начало периода блокировки не может быть позже конца.");
        ValidateNoControlChars(PermissionCode, "Код разрешения");
        ValidateNoControlChars(DeniedParameter, "Параметр блокировки");
        ValidateNoControlChars(DeniedMessage, "Сообщение блокировки");
        ValidateNoControlChars(Description, "Описание");
    }

    public static string FormatOptionalDateTimeForRac(string value, string fieldName)
    {
        var parsed = ParseOptionalDateTime(value, fieldName);
        return parsed is null ? string.Empty : parsed.Value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    }

    private static DateTime? ParseOptionalDateTime(string? value, string fieldName)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        string[] exactFormats =
        [
            "yyyy-MM-dd'T'HH:mm:ss",
            "yyyy-MM-dd'T'HH:mm",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm",
            "yyyy-MM-dd"
        ];
        if (DateTime.TryParseExact(trimmed, exactFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            return exact.Year <= 1 ? null : exact;
        if (DateTime.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var local))
            return local.Year <= 1 ? null : local;
        throw new ArgumentException($"{fieldName}: укажите дату и время в формате ГГГГ-ММ-ДДTЧЧ:ММ:СС.");
    }

    private static void ValidateOptionalRequiredText(string? value, string fieldName)
    {
        if (value is null) return;
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"Заполните поле «{fieldName}».");
        if (value != value.Trim())
            throw new ArgumentException($"Удалите пробелы по краям поля «{fieldName}».");
        ValidateNoControlChars(value, fieldName);
    }

    private static void ValidateNoControlChars(string? value, string fieldName)
    {
        if (value is not null && value.Any(char.IsControl))
            throw new ArgumentException($"{fieldName} не должен содержать управляющие символы.");
    }
}

public sealed record OneCInfobaseDropOptions(bool DropDatabase = false, bool ClearDatabase = false)
{
    public void Validate()
    {
        if (DropDatabase && ClearDatabase)
            throw new ArgumentException("Нельзя одновременно указать удаление и очистку базы данных.");
    }
}
