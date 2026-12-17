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

        return PasswordFlagRegex().Replace(text, $"${{prefix}}{Replacement}");
    }

    [GeneratedRegex(
        @"(?<prefix>--(?:(?:cluster|db|infobase|agent|sagent|admin)-)?pwd\s*=\s*)(?:""[^""]*""|\S+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordFlagRegex();
}
