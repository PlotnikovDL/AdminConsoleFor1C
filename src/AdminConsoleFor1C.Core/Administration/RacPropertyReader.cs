using System.Globalization;

namespace AdminConsoleFor1C.Core.Administration;

internal static class RacPropertyReader
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        var unquoted = trimmed.Length >= 2 && trimmed.StartsWith('"') && trimmed.EndsWith('"')
            ? trimmed[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal)
            : trimmed;
        return string.IsNullOrWhiteSpace(unquoted) ? null : unquoted;
    }

    public static string? GetString(IReadOnlyDictionary<string, string> properties, string key)
        => properties.TryGetValue(key, out var value) ? Normalize(value) : null;

    public static bool TryParseNonEmptyGuid(string? value, out Guid guid)
        => Guid.TryParse(value?.Trim(), out guid) && guid != Guid.Empty;

    public static string? GetNonEmptyGuid(IReadOnlyDictionary<string, string> properties, string key)
    {
        var raw = GetString(properties, key);
        return raw is not null && Guid.TryParse(raw, out var guid) && guid == Guid.Empty ? null : raw;
    }

    public static int? GetInt32(IReadOnlyDictionary<string, string> properties, string key)
    {
        var raw = GetString(properties, key);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    public static int? GetPositiveInt32(IReadOnlyDictionary<string, string> properties, string key)
        => GetInt32(properties, key) is > 0 and var value ? value : null;

    public static long? GetInt64(IReadOnlyDictionary<string, string> properties, string key)
    {
        var raw = GetString(properties, key);
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    public static double? GetDouble(IReadOnlyDictionary<string, string> properties, string key)
    {
        var raw = GetString(properties, key);
        if (raw is null) return null;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
                ? parsed
                : null;
    }

    public static bool? GetBool(IReadOnlyDictionary<string, string> properties, string key)
    {
        var raw = GetString(properties, key);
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
}
