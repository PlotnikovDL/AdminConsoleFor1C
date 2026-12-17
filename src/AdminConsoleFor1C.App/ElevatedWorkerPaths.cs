namespace AdminConsoleFor1C.App;

internal static class ElevatedWorkerPaths
{
    private const string WorkerFileName = "AdminConsoleFor1C.App.exe";

    public static string ResolveWorkerPath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath)
            && File.Exists(processPath)
            && string.Equals(Path.GetFileName(processPath), WorkerFileName, StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(processPath);
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, WorkerFileName));
    }
}
