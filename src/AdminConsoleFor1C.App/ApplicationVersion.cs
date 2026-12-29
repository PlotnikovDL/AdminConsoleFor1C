using System.Reflection;

namespace AdminConsoleFor1C.App;

internal static class ApplicationVersion
{
    public const string RepositoryUrl = "https://github.com/PlotnikovDL/AdminConsoleFor1C";
    public const string ReleasesUrl = "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases";
    public const string DiscussionsUrl = "https://github.com/PlotnikovDL/AdminConsoleFor1C/discussions";
    public const string IssuesUrl = "https://github.com/PlotnikovDL/AdminConsoleFor1C/issues";
    public const string LicenseUrl = "https://github.com/PlotnikovDL/AdminConsoleFor1C/blob/main/LICENSE";

    public static Version? CurrentVersion { get; } = ParseCurrentVersion();

    public static string DisplayVersion { get; } = CurrentVersion is { } parsed
        ? parsed.ToString(parsed.Revision > 0 ? 4 : 3)
        : "версия не определена";

    public static string WindowTitle { get; } = CreateWindowTitle();

    private static Version? ParseCurrentVersion()
    {
        var value = typeof(ApplicationVersion).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        return Version.TryParse(value, out var parsed) ? parsed : null;
    }

    private static string CreateWindowTitle()
    {
#if DEBUG
        return $"Центр администрирования 1С · {DisplayVersion} · Разработка";
#else
        return $"Центр администрирования 1С · {DisplayVersion}";
#endif
    }
}
