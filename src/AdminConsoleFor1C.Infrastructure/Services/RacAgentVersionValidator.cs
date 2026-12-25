using System.Text.RegularExpressions;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Infrastructure.Services;

internal sealed record RacAgentVersionCheckResult(string AgentVersion, string? Warning, bool IsVerified = true);

internal static class RacAgentVersionValidator
{
    private static readonly Version MinimumAgentVersionCommand = new(8, 3, 16);

    internal static bool ShouldCheckVersion(OneCServerConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.RasMode == OneCRasConnectionMode.LocalManaged)
            return false;

        return !(Version.TryParse(profile.PlatformVersion, out var platformVersion)
            && platformVersion.Build >= 0
            && platformVersion < MinimumAgentVersionCommand);
    }

    // Use the caller's command wrapper to retain its credential redaction and cancellation behavior.
    // `rac agent version` returns the version of ras (not ragent) and was added in 1C 8.3.16.
    // In LocalManaged mode, local rac.exe and ras.exe versions are already verified via FileVersionInfo
    // in TemporaryRasSessionFactory.GetPlatformVersion, and ragent rejects mismatches on the first real command.
    public static async Task<RacAgentVersionCheckResult> CheckAsync(
        Func<string[], CancellationToken, Task<string>> runAsync,
        OneCServerConnectionProfile profile,
        CancellationToken cancellationToken,
        bool allowPatchMismatch = false)
    {
        ArgumentNullException.ThrowIfNull(runAsync);
        ArgumentNullException.ThrowIfNull(profile);
        if (!ShouldCheckVersion(profile))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(profile.PlatformVersion, null, IsVerified: false);
        }

        var output = await runAsync(["agent", "version"], cancellationToken);
        var match = Regex.Match(
            output,
            @"(?m)^\s*(?:version\s*:\s*)?""?(?<version>\d+\.\d+\.\d+\.\d+)""?\s*$",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
            TimeSpan.FromSeconds(1));
        if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out var actual))
            throw new InvalidOperationException("Не удалось определить версию сервера администрирования 1С (RAS).");

        var actualText = match.Groups["version"].Value;
        if (actualText == profile.PlatformVersion)
            return new(actualText, null, IsVerified: true);

        if (allowPatchMismatch
            && Version.TryParse(profile.PlatformVersion, out var expected)
            && actual.Major == expected.Major
            && actual.Minor == expected.Minor
            && actual.Build == expected.Build)
        {
            var warning = $"На сервере {profile.EndpointAddress} установлена платформа {actualText}, "
                + $"а в подключении выбрана {profile.PlatformVersion}. Чтение выполнено с предупреждением; "
                + "для изменений (создание баз, завершение сеансов) укажите точную сборку.";
            return new(actualText, warning, IsVerified: true);
        }

        throw new InvalidOperationException(
            $"На сервере {profile.EndpointAddress} установлена платформа {actualText}, "
            + $"а в подключении выбрана {profile.PlatformVersion}. Выберите соответствующую версию и порт.");
    }
}
