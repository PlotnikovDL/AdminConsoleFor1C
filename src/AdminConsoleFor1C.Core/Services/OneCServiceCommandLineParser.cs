using System.Text.RegularExpressions;

namespace AdminConsoleFor1C.Core.Services;

public static partial class OneCServiceCommandLineParser
{
    public static OneCServiceCommandLine Parse(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return new OneCServiceCommandLine(null, string.Empty);
        }

        var trimmed = commandLine.Trim();
        if (trimmed.StartsWith('"'))
        {
            var closingQuoteIndex = trimmed.IndexOf('"', 1);
            return closingQuoteIndex > 0
                ? new OneCServiceCommandLine(
                    trimmed[1..closingQuoteIndex],
                    trimmed[(closingQuoteIndex + 1)..].Trim())
                : new OneCServiceCommandLine(null, trimmed);
        }

        var searchStart = 0;
        while (searchStart < trimmed.Length)
        {
            var exeIndex = trimmed.IndexOf(".exe", searchStart, StringComparison.OrdinalIgnoreCase);
            if (exeIndex < 0)
            {
                break;
            }

            var executableEnd = exeIndex + ".exe".Length;
            if (executableEnd == trimmed.Length || char.IsWhiteSpace(trimmed[executableEnd]))
            {
                var candidate = trimmed[..executableEnd];
                if (IsValidUnquotedExecutableCandidate(candidate))
                {
                    return new OneCServiceCommandLine(
                        candidate,
                        trimmed[executableEnd..].Trim());
                }

                break;
            }

            searchStart = executableEnd;
        }

        return new OneCServiceCommandLine(null, trimmed);
    }

    public static string? GetOptionValue(string? arguments, string optionName)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return null;
        }

        var match = OptionRegex(optionName).Match(arguments);
        if (!match.Success)
        {
            return null;
        }

        return match.Groups["quoted"].Success
            ? match.Groups["quoted"].Value
            : match.Groups["value"].Value;
    }

    public static string? GetVersionFromExecutablePath(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        var match = VersionInPathRegex().Match(executablePath);
        return match.Success ? match.Groups["version"].Value : null;
    }

    public static OneCServiceKind GetKind(string? serviceName, string? displayName, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return OneCServiceKind.Unknown;
        }

        var trimmed = executablePath.Trim();
        if (trimmed.Any(static ch => ch == '"' || char.IsControl(ch)))
        {
            return OneCServiceKind.Unknown;
        }

        var executableName = Path.GetFileName(trimmed);
        if (executableName.Equals("ragent.exe", StringComparison.OrdinalIgnoreCase))
        {
            return OneCServiceKind.ServerAgent;
        }

        if (executableName.Equals("ras.exe", StringComparison.OrdinalIgnoreCase))
        {
            return OneCServiceKind.AdministrationServer;
        }

        if (executableName.Equals("dbgs.exe", StringComparison.OrdinalIgnoreCase))
        {
            return OneCServiceKind.DebugServer;
        }

        if (executableName.Equals("crserver.exe", StringComparison.OrdinalIgnoreCase))
        {
            return OneCServiceKind.RepositoryServer;
        }

        if (executableName.Equals("ibsrv.exe", StringComparison.OrdinalIgnoreCase))
        {
            return OneCServiceKind.StandaloneServer;
        }

        return OneCServiceKind.Unknown;
    }

    public static bool IsProbablyOneCService(string? serviceName, string? displayName, string? executablePath)
    {
        return GetKind(serviceName, displayName, executablePath) != OneCServiceKind.Unknown;
    }

    private static Regex OptionRegex(string optionName)
    {
        var escapedName = Regex.Escape(optionName);
        return new Regex(
            $@"(?ix)(?:^|\s)(?:/|-{{1,2}}){escapedName}(?:\s+|[:=])(?:""(?<quoted>[^""]*)""|(?<value>\S+))",
            RegexOptions.CultureInvariant);
    }

    private static bool IsValidUnquotedExecutableCandidate(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)
            || candidate.Any(static ch => ch == '"' || char.IsControl(ch)))
        {
            return false;
        }

        if (candidate.IndexOf(':', startIndex: Math.Min(2, candidate.Length)) >= 0)
        {
            return false;
        }

        if (!candidate.Any(char.IsWhiteSpace))
        {
            return true;
        }

        var isRootedOrExpanded = candidate.StartsWith('\\')
            || candidate.StartsWith('%')
            || (candidate.Length >= 3
                && char.IsAsciiLetter(candidate[0])
                && candidate[1] == ':'
                && candidate[2] is '\\' or '/');
        if (!isRootedOrExpanded)
        {
            return false;
        }

        return !UnquotedSwitchOrPathRegex().IsMatch(candidate)
            && !PrecedingLauncherExtensionRegex().IsMatch(candidate);
    }

    [GeneratedRegex(@"[\\/](?<version>\d+\.\d+\.\d+\.\d+)[\\/]bin[\\/]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionInPathRegex();

    [GeneratedRegex(@"\s[/\\-]", RegexOptions.CultureInvariant)]
    private static partial Regex UnquotedSwitchOrPathRegex();

    [GeneratedRegex(@"\.(?:bat|cmd|com|ps1|vbs|vbe|js|jse|wsf|wsh|msc|msi|dll|scr)\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrecedingLauncherExtensionRegex();
}
