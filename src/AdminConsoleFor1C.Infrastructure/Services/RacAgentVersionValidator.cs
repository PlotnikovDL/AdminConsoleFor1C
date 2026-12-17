using System.Text.RegularExpressions;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Infrastructure.Services;

internal sealed record RacAgentVersionCheckResult(string AgentVersion, string? Warning);

internal static class RacAgentVersionValidator
{
    // Use the caller's command wrapper to retain its credential redaction and cancellation behavior.
    public static async Task<RacAgentVersionCheckResult> CheckAsync(
        Func<string[], CancellationToken, Task<string>> runAsync,
        OneCServerConnectionProfile profile,
        CancellationToken cancellationToken,
        bool allowPatchMismatch = false)
    {
        var output = await runAsync(["agent", "version"], cancellationToken);
        var match = Regex.Match(output, @"(?m)^\s*(?:version\s*:\s*)?""?(\d+\.\d+\.\d+\.\d+)""?\s*$");
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var actual))
            throw new InvalidOperationException("Не удалось определить версию агента сервера 1С.");

        var actualText = match.Groups[1].Value;
        if (actualText == profile.PlatformVersion)
            return new(actualText, null);

        if (allowPatchMismatch
            && Version.TryParse(profile.PlatformVersion, out var expected)
            && actual.Major == expected.Major
            && actual.Minor == expected.Minor
            && actual.Build == expected.Build)
        {
            var warning = $"На сервере {profile.EndpointAddress} установлена платформа {actualText}, "
                + $"а в подключении выбрана {profile.PlatformVersion}. Чтение выполнено с предупреждением; "
                + "для изменений (создание баз, завершение сеансов) укажите точную сборку.";
            return new(actualText, warning);
        }

        throw new InvalidOperationException(
            $"На сервере {profile.EndpointAddress} установлена платформа {actualText}, "
            + $"а в подключении выбрана {profile.PlatformVersion}. Выберите соответствующую версию и порт.");
    }
}
