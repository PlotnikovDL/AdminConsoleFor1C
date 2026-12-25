using System.Text.RegularExpressions;

namespace AdminConsoleFor1C.Core.Diagnostics;

public static partial class SecretRedactor
{
    public const string Replacement = "***";

    public static string Redact(string? text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        if (secrets is not { Length: > 0 })
        {
            return text;
        }

        var result = text;
        var ordered = secrets
            .Where(static secret => !string.IsNullOrEmpty(secret))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(static secret => secret!.Length);

        foreach (var secret in ordered)
        {
            result = result.Replace(secret!, Replacement, StringComparison.Ordinal);
        }

        return result;
    }

    public static string RedactCommandLineSecrets(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = PasswordFlagRegex().Replace(text, $"${{prefix}}{Replacement}");
        result = ShortPasswordFlagRegex().Replace(result, $"${{prefix}}{Replacement}");
        result = ConnectionStringPasswordRegex().Replace(result, $"${{prefix}}{Replacement}");
        return result;
    }

    [GeneratedRegex(
        @"(?<prefix>--(?:(?:cluster|db|database|infobase|agent|sagent|admin)-)?(?:pwd|password)\s*(?:=|\s)\s*)(?:""[^""]*""|\S+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PasswordFlagRegex();

    [GeneratedRegex(
        @"(?<prefix>(?:^|\s)-P\s+)(?:""[^""]*""|\S+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ShortPasswordFlagRegex();

    [GeneratedRegex(
        @"(?<prefix>(?:^|[;\s])(?:PGPASSWORD|SQLCMDPASSWORD|Password|Pwd)\s*=\s*)(?:""[^""]*""|'[^']*'|[^;\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConnectionStringPasswordRegex();
}
