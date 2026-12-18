using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace AdminConsoleFor1C.Core.Administration;

public static class OneCSoftwareLicenseParser
{
    private static readonly CultureInfo RussianCulture = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly string[] DateFormats =
    [
        "dd.MM.yyyy H:mm:ss",
        "dd.MM.yyyy HH:mm:ss",
        "d.M.yyyy H:mm:ss",
        "d.M.yyyy HH:mm:ss",
        "dd.MM.yyyy H:mm",
        "dd.MM.yyyy HH:mm",
        "d.M.yyyy H:mm",
        "dd.MM.yyyy",
        "d.M.yyyy",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd",
        "MM/dd/yyyy H:mm:ss",
        "MM/dd/yyyy HH:mm:ss",
        "M/d/yyyy H:mm:ss",
        "MM/dd/yyyy",
        "M/d/yyyy"
    ];

    private enum LicenseField
    {
        RegistrationNumber,
        LicenseType,
        ProductNumber,
        ProductName,
        ManufactureDate,
        ExpirationDate,
        UsersCount,
        PinCodesInGroup,
        Binding
    }

    // Strict allow-list of descriptive keys; PIN codes and signature blocks are never captured.
    private static readonly Dictionary<string, LicenseField> AllowedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Регистрационный номер"] = LicenseField.RegistrationNumber,
        ["Registration number"] = LicenseField.RegistrationNumber,
        ["Reg number"] = LicenseField.RegistrationNumber,

        ["Тип лицензии"] = LicenseField.LicenseType,
        ["License type"] = LicenseField.LicenseType,

        ["Номер продукта"] = LicenseField.ProductNumber,
        ["Product number"] = LicenseField.ProductNumber,
        ["Product code"] = LicenseField.ProductNumber,

        ["Наименование продукта"] = LicenseField.ProductName,
        ["Product name"] = LicenseField.ProductName,

        ["Дата производства"] = LicenseField.ManufactureDate,
        ["Дата выпуска"] = LicenseField.ManufactureDate,
        ["Production date"] = LicenseField.ManufactureDate,
        ["Manufacture date"] = LicenseField.ManufactureDate,
        ["Date of manufacture"] = LicenseField.ManufactureDate,
        ["Issue date"] = LicenseField.ManufactureDate,

        ["Срок действия"] = LicenseField.ExpirationDate,
        ["Дата окончания действия"] = LicenseField.ExpirationDate,
        ["Expiration date"] = LicenseField.ExpirationDate,
        ["Expiry date"] = LicenseField.ExpirationDate,
        ["Valid until"] = LicenseField.ExpirationDate,
        ["Validity period"] = LicenseField.ExpirationDate,

        ["Количество пользователей"] = LicenseField.UsersCount,
        ["Number of users"] = LicenseField.UsersCount,
        ["Users count"] = LicenseField.UsersCount,
        ["User count"] = LicenseField.UsersCount,

        ["Количество пинкодов в группе"] = LicenseField.PinCodesInGroup,
        ["Количество пин-кодов в группе"] = LicenseField.PinCodesInGroup,
        ["Number of PIN codes in group"] = LicenseField.PinCodesInGroup,
        ["Number of pincodes in group"] = LicenseField.PinCodesInGroup,
        ["PIN codes in group"] = LicenseField.PinCodesInGroup,

        ["Привязка"] = LicenseField.Binding,
        ["Binding"] = LicenseField.Binding,
        ["Hardware binding"] = LicenseField.Binding
    };

    public static bool TryParse(
        string filePath,
        string? content,
        [NotNullWhen(true)] out OneCLocalSoftwareLicenseInfo? license)
    {
        license = null;
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(content))
            return false;

        var fileName = ExtractFileName(filePath);
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        var values = new Dictionary<LicenseField, string>();
        using var reader = new StringReader(content);
        string? rawLine;
        var isFirstLine = true;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if (isFirstLine)
            {
                isFirstLine = false;
                if (rawLine.Length > 0 && rawLine[0] == '\uFEFF')
                    rawLine = rawLine[1..];
            }

            if (string.IsNullOrWhiteSpace(rawLine))
                continue;

            var colonIndex = rawLine.IndexOf(':');
            if (colonIndex <= 0)
                continue;

            var key = rawLine[..colonIndex].Trim();
            if (key.Length == 0 || !AllowedKeys.TryGetValue(key, out var field))
                continue;

            var value = rawLine[(colonIndex + 1)..].Trim();
            if (value.Length == 0)
                continue;

            if (!values.ContainsKey(field))
                values[field] = value;
        }

        if (values.Count == 0)
            return false;

        values.TryGetValue(LicenseField.RegistrationNumber, out var regNumber);
        values.TryGetValue(LicenseField.LicenseType, out var licenseType);
        values.TryGetValue(LicenseField.ProductNumber, out var productNumber);
        values.TryGetValue(LicenseField.ProductName, out var productName);
        values.TryGetValue(LicenseField.ManufactureDate, out var manufactureRaw);
        values.TryGetValue(LicenseField.ExpirationDate, out var expiresRaw);
        values.TryGetValue(LicenseField.UsersCount, out var usersRaw);
        values.TryGetValue(LicenseField.PinCodesInGroup, out var pinsRaw);
        values.TryGetValue(LicenseField.Binding, out var binding);

        var manufactureDate = TryParseLicenseDate(manufactureRaw, out var mDate) ? mDate : (DateTimeOffset?)null;
        DateTimeOffset? expiresAt = null;
        var isPerpetual = false;
        if (string.IsNullOrWhiteSpace(expiresRaw) || IsPerpetualText(expiresRaw))
        {
            isPerpetual = true;
        }
        else if (TryParseLicenseDate(expiresRaw, out var eDate))
        {
            expiresAt = eDate;
        }

        var (category, isDeveloper) = ClassifyCategory(licenseType, productName);

        license = new OneCLocalSoftwareLicenseInfo
        {
            FilePath = filePath,
            FileName = fileName,
            NormalizedFileName = fileName.ToLowerInvariant(),
            RegistrationNumber = regNumber,
            LicenseType = licenseType,
            ProductNumber = productNumber,
            ProductName = productName,
            ManufactureDate = manufactureDate,
            ManufactureDateRaw = manufactureRaw,
            ExpiresAt = expiresAt,
            ExpiresAtRaw = expiresRaw,
            IsPerpetual = isPerpetual,
            UsersCount = ParsePositiveInt(usersRaw),
            PinCodesInGroup = ParseNonNegativeInt(pinsRaw),
            Binding = binding,
            Category = category,
            IsDeveloperLicense = isDeveloper
        };
        return true;
    }

    public static bool TryParseLicenseDate(string? raw, out DateTimeOffset result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var text = raw.Trim();
        var isUtc = false;
        if (text.EndsWith("(UTC)", StringComparison.OrdinalIgnoreCase))
        {
            isUtc = true;
            text = text[..^5].TrimEnd();
        }
        else if (text.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase))
        {
            isUtc = true;
            text = text[..^4].TrimEnd();
        }
        else if (text.EndsWith("(GMT)", StringComparison.OrdinalIgnoreCase))
        {
            isUtc = true;
            text = text[..^5].TrimEnd();
        }

        if (text.Length == 0)
            return false;

        if (!isUtc && DateTimeOffset.TryParseExact(
            text,
            ["yyyy-MM-ddTHH:mm:ssK", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ssK"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces,
            out var roundtrip))
        {
            result = roundtrip;
            return true;
        }

        var styles = DateTimeStyles.AllowWhiteSpaces | (isUtc ? DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal : DateTimeStyles.AssumeLocal);
        if (DateTimeOffset.TryParseExact(text, DateFormats, RussianCulture, styles, out result)
            || DateTimeOffset.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, styles, out result))
        {
            return true;
        }

        if (DateTimeOffset.TryParse(text, RussianCulture, styles, out result)
            || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, styles, out result))
        {
            return true;
        }

        return false;
    }

    public static string? NormalizeLicenseFileName(string? pathOrUri)
    {
        var fileName = ExtractFileName(pathOrUri);
        return string.IsNullOrWhiteSpace(fileName) ? null : fileName.ToLowerInvariant();
    }

    public static string? NormalizeCanonicalPath(string? pathOrUri)
    {
        var stripped = StripUriPrefix(pathOrUri);
        if (string.IsNullOrWhiteSpace(stripped))
            return null;

        try
        {
            if (stripped.Contains('\\') || stripped.Contains('/'))
                return Path.GetFullPath(stripped).TrimEnd('\\', '/').ToLowerInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return stripped.TrimEnd('\\', '/').ToLowerInvariant();
    }

    private static string? ExtractFileName(string? pathOrUri)
    {
        var stripped = StripUriPrefix(pathOrUri);
        if (string.IsNullOrWhiteSpace(stripped))
            return null;

        var trimmed = stripped.TrimEnd('\\', '/');
        if (trimmed.Length == 0)
            return null;

        var lastSeparator = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        var candidate = lastSeparator >= 0 ? trimmed[(lastSeparator + 1)..] : trimmed;
        return string.IsNullOrWhiteSpace(candidate) ? null : candidate.Trim();
    }

    private static string? StripUriPrefix(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = raw.Trim().Trim('"').Trim();
        if (text.Length == 0)
            return null;

        if (text.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                text = uri.LocalPath;
                if (text.StartsWith(@"\\localhost\", StringComparison.OrdinalIgnoreCase)
                    && text.Length >= 14
                    && char.IsAsciiLetter(text[12])
                    && text[13] == ':')
                {
                    text = text[12..];
                }
            }
            else
            {
                text = text[7..];
                if (text.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase))
                    text = text[9..];
                if (text.Length >= 3 && text[0] == '/' && char.IsAsciiLetter(text[1]) && text[2] == ':')
                    text = text[1..];
                try
                {
                    text = Uri.UnescapeDataString(text);
                }
                catch (UriFormatException)
                {
                }
            }
        }

        return text.Trim();
    }

    private static bool IsPerpetualText(string text)
        => text.Contains("бессроч", StringComparison.OrdinalIgnoreCase)
            || text.Contains("не ограничен", StringComparison.OrdinalIgnoreCase)
            || text.Equals("unlimited", StringComparison.OrdinalIgnoreCase)
            || text.Equals("perpetual", StringComparison.OrdinalIgnoreCase)
            || text.Equals("none", StringComparison.OrdinalIgnoreCase)
            || text.Equals("-", StringComparison.Ordinal);

    private static (OneCLicensePoolCategory Category, bool IsDeveloper) ClassifyCategory(string? licenseType, string? productName)
    {
        var type = licenseType ?? string.Empty;
        var product = productName ?? string.Empty;
        var combined = $"{type} {product}";

        var isDeveloper = combined.Contains("разработчик", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("developer", StringComparison.OrdinalIgnoreCase);
        if (isDeveloper)
            return (OneCLicensePoolCategory.Combined, true);

        var hasClient = combined.Contains("клиентск", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("клиент-сервер", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("однопользовательск", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("многопользовательск", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("single-user", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("multi-user", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("client", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("рабочих мест", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("рабочее место", StringComparison.OrdinalIgnoreCase);
        var hasServer = combined.Contains("сервер", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("server", StringComparison.OrdinalIgnoreCase);

        if ((hasClient && hasServer)
            || combined.Contains("комбинирован", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("combined", StringComparison.OrdinalIgnoreCase))
        {
            return (OneCLicensePoolCategory.Combined, false);
        }

        if (hasServer)
            return (OneCLicensePoolCategory.Server, false);
        if (hasClient)
            return (OneCLicensePoolCategory.Client, false);

        return (OneCLicensePoolCategory.Unknown, false);
    }

    private static int? ParsePositiveInt(string? raw)
        => ParseNonNegativeInt(raw) is > 0 and var value ? value : null;

    private static int? ParseNonNegativeInt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
            return parsed;

        return null;
    }
}
