using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AdminConsoleFor1C.Infrastructure.Services;

public static class PortableUpdateApplier
{
    public const string ModeArgument = "--apply-portable-update";
    public const string ExecutableFileName = "AdminConsoleFor1C.App.exe";
    internal const string BackupDirectoryPrefix = ".update-backup-";
    internal const string IncompleteRollbackMarkerFileName = ".rollback-incomplete";

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan DefaultParentExitTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DefaultUnlockTimeout = TimeSpan.FromSeconds(15);

    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        PortableUpdateCommand command;
        try
        {
            command = ParseArgs(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        try
        {
            await WaitForParentExitAsync(command.ParentProcessId, DefaultParentExitTimeout);

            var targetExe = Path.Combine(command.TargetDirectory, ExecutableFileName);
            await WaitForFileUnlockAsync(targetExe, DefaultUnlockTimeout);

            ApplyDirectoryUpdate(
                command.SourceDirectory,
                command.TargetDirectory,
                command.ManifestDirectory);

            TryDeleteFile(command.ErrorFilePath);
            if (command.Relaunch)
                TryLaunchExecutable(targetExe, command.TargetDirectory);

            return 0;
        }
        catch (Exception ex)
        {
            var message = $"Не удалось применить портативное обновление: {ex.Message}";
            TryWriteErrorFile(command.ErrorFilePath, message);
            Console.Error.WriteLine(message);

            if (command.Relaunch)
            {
                var targetExe = Path.Combine(command.TargetDirectory, ExecutableFileName);
                if (File.Exists(targetExe))
                    TryLaunchExecutable(targetExe, command.TargetDirectory);
            }

            return 1;
        }
    }

    internal static void ApplyDirectoryUpdate(
        string sourceDirectory,
        string targetDirectory,
        string? manifestDirectory = null,
        Action<string>? beforeReplaceFile = null)
    {
        var source = NormalizeDirectoryPath(sourceDirectory, nameof(sourceDirectory));
        var target = NormalizeDirectoryPath(targetDirectory, nameof(targetDirectory));

        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Каталог с файлами обновления не найден: {source}");
        if (!Directory.Exists(target))
            throw new DirectoryNotFoundException($"Целевой каталог приложения не найден: {target}");
        if (IsDriveRoot(target))
            throw new InvalidOperationException("Нельзя обновлять корневой каталог диска.");
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)
            || IsSubPathOf(source, target)
            || IsSubPathOf(target, source))
        {
            throw new InvalidOperationException("Каталоги источника и назначения обновления не должны пересекаться.");
        }

        var sourceExe = Path.Combine(source, ExecutableFileName);
        var targetExe = Path.Combine(target, ExecutableFileName);
        if (!File.Exists(sourceExe))
            throw new FileNotFoundException($"В архиве обновления отсутствует {ExecutableFileName}.", sourceExe);
        if (!File.Exists(targetExe))
            throw new FileNotFoundException($"В целевой папке отсутствует {ExecutableFileName}.", targetExe);

        var sourceFiles = EnumerateRelativeFiles(source);
        var sourceFileSet = new HashSet<string>(sourceFiles, StringComparer.OrdinalIgnoreCase);
        var previousManifest = LoadManifest(manifestDirectory, target);

        var backupRoot = Path.Combine(target, BackupDirectoryPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backupRoot);

        var movedToBackup = new List<(string RelativePath, string BackupPath)>();
        var createdFiles = new List<string>();
        var createdDirectories = new List<string>();

        try
        {
            foreach (var relative in sourceFiles)
            {
                beforeReplaceFile?.Invoke(relative);

                var srcPath = Path.Combine(source, relative);
                var dstPath = Path.Combine(target, relative);
                EnsureParentDirectories(target, Path.GetDirectoryName(dstPath), createdDirectories);

                if (File.Exists(dstPath))
                {
                    var backupPath = Path.Combine(backupRoot, relative);
                    var backupDir = Path.GetDirectoryName(backupPath);
                    if (!string.IsNullOrWhiteSpace(backupDir))
                        Directory.CreateDirectory(backupDir);

                    MoveFileWithRetry(dstPath, backupPath);
                    movedToBackup.Add((relative, backupPath));
                }
                else
                {
                    createdFiles.Add(relative);
                }

                File.Copy(srcPath, dstPath, overwrite: true);
            }

            foreach (var oldRelative in previousManifest)
            {
                if (sourceFileSet.Contains(oldRelative))
                    continue;

                var oldFullPath = Path.GetFullPath(Path.Combine(target, oldRelative));
                if (!IsSubPathOf(oldFullPath, target) || !File.Exists(oldFullPath))
                    continue;

                var backupPath = Path.Combine(backupRoot, oldRelative);
                var backupDir = Path.GetDirectoryName(backupPath);
                if (!string.IsNullOrWhiteSpace(backupDir))
                    Directory.CreateDirectory(backupDir);

                MoveFileWithRetry(oldFullPath, backupPath);
                movedToBackup.Add((oldRelative, backupPath));
            }
        }
        catch (Exception ex)
        {
            var (allRestored, markerWritten) = Rollback(target, createdFiles, movedToBackup, createdDirectories, backupRoot);
            if (!allRestored)
            {
                var details = ex.Message.TrimEnd();
                var prefix = details.Length == 0
                    ? string.Empty
                    : details[^1] is '.' or '!' or '?' ? details + " " : details + ". ";
                var backupName = Path.GetFileName(backupRoot);
                var backupNote = markerWritten
                    ? $"резервная копия сохранена в каталоге «{backupName}»."
                    : Directory.Exists(backupRoot)
                        ? $"резервная копия сохранена в каталоге «{backupName}», но не удалось создать маркер защиты от очистки - скопируйте каталог до следующего запуска."
                        : $"каталог резервной копии «{backupName}» недоступен.";
                throw new IOException(
                    $"{prefix}Автоматический откат выполнен не полностью; {backupNote}",
                    ex);
            }
            throw;
        }

        // Remove empty directories left behind by obsolete files removed via manifest.
        foreach (var oldRelative in previousManifest.OrderByDescending(static p => p.Length))
        {
            if (sourceFileSet.Contains(oldRelative))
                continue;
            var dir = Path.GetDirectoryName(Path.Combine(target, oldRelative));
            TryPruneEmptyParents(dir, target);
        }

        SaveManifest(manifestDirectory, target, sourceFiles);
        TryDeleteDirectory(backupRoot);
    }

    internal static string GetManifestFilePath(string manifestDirectory, string targetDirectory)
    {
        var normalizedTarget = NormalizeDirectoryPath(targetDirectory, nameof(targetDirectory)).ToLowerInvariant();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Utf8WithoutBom.GetBytes(normalizedTarget)));
        return Path.Combine(manifestDirectory, hash + ".txt");
    }

    private static PortableUpdateCommand ParseArgs(string[] args)
    {
        var parentPid = 0;
        string? source = null;
        string? target = null;
        string? errorFile = null;
        string? manifestDir = null;
        var relaunch = false;

        for (var i = 0; i < args.Length; i++)
        {
            var flag = args[i];
            if (string.Equals(flag, "--relaunch", StringComparison.Ordinal))
            {
                relaunch = true;
                continue;
            }

            if (i + 1 >= args.Length)
                throw new InvalidOperationException($"Не указано значение параметра {flag}.");

            var value = args[++i];
            switch (flag)
            {
                case "--parent-pid":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parentPid) || parentPid <= 0)
                        throw new InvalidOperationException("Некорректный идентификатор родительского процесса.");
                    break;
                case "--source":
                    source = value;
                    break;
                case "--target":
                    target = value;
                    break;
                case "--error-file":
                    errorFile = value;
                    break;
                case "--manifest-dir":
                    manifestDir = value;
                    break;
                default:
                    throw new InvalidOperationException($"Неизвестный параметр обновления: {flag}.");
            }
        }

        if (parentPid <= 0)
            throw new InvalidOperationException("Не указан --parent-pid.");
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            throw new InvalidOperationException("Не указаны --source и --target.");

        return new PortableUpdateCommand(
            parentPid,
            Path.GetFullPath(source),
            Path.GetFullPath(target),
            string.IsNullOrWhiteSpace(errorFile) ? null : Path.GetFullPath(errorFile),
            string.IsNullOrWhiteSpace(manifestDir) ? null : Path.GetFullPath(manifestDir),
            relaunch);
    }

    private static async Task WaitForParentExitAsync(int parentPid, TimeSpan timeout)
    {
        if (parentPid == Environment.ProcessId)
            throw new InvalidOperationException("Процесс обновления не может ожидать собственный PID.");

        Process? parent = null;
        try
        {
            parent = Process.GetProcessById(parentPid);
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        using (parent)
        {
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                await parent.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("Основной процесс приложения не завершился вовремя.");
            }
        }
    }

    private static async Task WaitForFileUnlockAsync(string filePath, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            if (!File.Exists(filePath))
                return;

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
            }
            catch (UnauthorizedAccessException) when (DateTimeOffset.UtcNow < deadline)
            {
            }

            await Task.Delay(250);
        }
    }

    private static void MoveFileWithRetry(string sourcePath, string destinationPath)
    {
        const int maxAttempts = 6;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < maxAttempts)
            {
                Thread.Sleep(200 * attempt);
            }
        }
    }

    private static (bool AllRestored, bool MarkerWritten) Rollback(
        string target,
        List<string> createdFiles,
        List<(string RelativePath, string BackupPath)> movedToBackup,
        List<string> createdDirectories,
        string backupRoot)
    {
        foreach (var relative in createdFiles)
            TryDeleteFile(Path.Combine(target, relative));

        var allRestored = true;
        for (var i = movedToBackup.Count - 1; i >= 0; i--)
        {
            var (relative, backupPath) = movedToBackup[i];
            if (!File.Exists(backupPath))
            {
                allRestored = false;
                continue;
            }

            var restorePath = Path.Combine(target, relative);
            try
            {
                var restoreDir = Path.GetDirectoryName(restorePath);
                if (!string.IsNullOrWhiteSpace(restoreDir))
                    Directory.CreateDirectory(restoreDir);
                ClearReadOnlyAttribute(restorePath);
                ClearReadOnlyAttribute(backupPath);
                MoveFileWithRetry(backupPath, restorePath);
            }
            catch (Exception)
            {
                allRestored = false;
            }
        }

        for (var i = createdDirectories.Count - 1; i >= 0; i--)
            TryDeleteEmptyDirectory(createdDirectories[i]);

        if (allRestored)
        {
            TryDeleteDirectory(backupRoot);
            return (true, false);
        }

        var markerWritten = TryWriteIncompleteRollbackMarker(backupRoot);
        return (false, markerWritten);
    }

    private static bool TryWriteIncompleteRollbackMarker(string backupRoot)
    {
        try
        {
            if (!Directory.Exists(backupRoot))
                return false;

            var markerPath = Path.Combine(backupRoot, IncompleteRollbackMarkerFileName);
            if (Path.Exists(markerPath))
                return true;

            File.WriteAllBytes(markerPath, []);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IReadOnlyList<string> EnumerateRelativeFiles(string root)
    {
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        var result = new List<string>(files.Length);
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(root, file);
            if (!string.IsNullOrWhiteSpace(relative)
                && !relative.StartsWith("..", StringComparison.Ordinal))
            {
                result.Add(relative);
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static IReadOnlyList<string> LoadManifest(string? manifestDirectory, string target)
    {
        if (string.IsNullOrWhiteSpace(manifestDirectory))
            return [];

        var path = GetManifestFilePath(manifestDirectory, target);
        if (!File.Exists(path))
            return [];

        try
        {
            return File.ReadAllLines(path, Encoding.UTF8)
                .Select(static l => l.Trim())
                .Where(static l => l.Length > 0 && !Path.IsPathRooted(l) && !l.StartsWith("..", StringComparison.Ordinal))
                .ToArray();
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static void SaveManifest(string? manifestDirectory, string target, IReadOnlyList<string> relativeFiles)
    {
        if (string.IsNullOrWhiteSpace(manifestDirectory))
            return;

        try
        {
            Directory.CreateDirectory(manifestDirectory);
            var path = GetManifestFilePath(manifestDirectory, target);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllLines(temp, relativeFiles, Utf8WithoutBom);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
        }
    }

    private static void EnsureParentDirectories(string root, string? directory, List<string> createdDirectories)
    {
        if (string.IsNullOrWhiteSpace(directory) || Directory.Exists(directory))
            return;

        var missing = new Stack<string>();
        var current = directory;
        while (!string.IsNullOrWhiteSpace(current)
            && !Directory.Exists(current)
            && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
        {
            missing.Push(current);
            current = Path.GetDirectoryName(current);
        }

        while (missing.Count > 0)
        {
            var next = missing.Pop();
            Directory.CreateDirectory(next);
            createdDirectories.Add(next);
        }
    }

    private static void TryPruneEmptyParents(string? directory, string stopAt)
    {
        var current = directory;
        while (!string.IsNullOrWhiteSpace(current)
            && IsSubPathOf(current, stopAt)
            && !string.Equals(current, stopAt, StringComparison.OrdinalIgnoreCase))
        {
            if (!TryDeleteEmptyDirectory(current))
                break;
            current = Path.GetDirectoryName(current);
        }
    }

    private static bool TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path, recursive: false);
                return true;
            }
        }
        catch (Exception)
        {
        }
        return false;
    }

    internal static bool TryDeleteDirectory(string path, out Exception? error)
    {
        error = null;
        if (!Directory.Exists(path))
            return true;

        try
        {
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            ClearReadOnlyAttributesRecursive(path);
            try
            {
                Directory.Delete(path, recursive: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex;
                return false;
            }
        }
        catch (IOException ex)
        {
            error = ex;
            return false;
        }
    }

    private static void TryDeleteDirectory(string path)
        => TryDeleteDirectory(path, out _);

    internal static void ClearReadOnlyAttribute(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void ClearReadOnlyAttributesRecursive(string root)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var attrs = File.GetAttributes(entry);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
                }
                catch (Exception)
                {
                }
            }

            var rootAttrs = File.GetAttributes(root);
            if ((rootAttrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(root, rootAttrs & ~FileAttributes.ReadOnly);
        }
        catch (Exception)
        {
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (File.Exists(path))
            {
                ClearReadOnlyAttribute(path);
                File.Delete(path);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void TryWriteErrorFile(string? errorFilePath, string message)
    {
        if (string.IsNullOrWhiteSpace(errorFilePath))
            return;
        try
        {
            var dir = Path.GetDirectoryName(errorFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(errorFilePath, message, Utf8WithoutBom);
        }
        catch (Exception)
        {
        }
    }

    private static void TryLaunchExecutable(string executablePath, string workingDirectory)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = workingDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception)
        {
        }
    }

    internal static string NormalizeDirectoryPath(string path, string paramName)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Путь к каталогу не указан.", paramName);

        var full = Path.GetFullPath(path.Trim());
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 2 && trimmed[1] == ':')
            return trimmed + Path.DirectorySeparatorChar;
        return trimmed.Length == 0 ? full : trimmed;
    }

    internal static bool IsSubPathOf(string candidate, string parent)
    {
        var fullCandidate = Path.GetFullPath(candidate);
        var fullParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (fullParent.Length == 2 && fullParent[1] == ':')
            fullParent += Path.DirectorySeparatorChar;
        else
            fullParent += Path.DirectorySeparatorChar;

        return fullCandidate.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDriveRoot(string normalizedPath)
    {
        var root = Path.GetPathRoot(normalizedPath);
        return !string.IsNullOrWhiteSpace(root)
            && string.Equals(normalizedPath.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }

    private sealed record PortableUpdateCommand(
        int ParentProcessId,
        string SourceDirectory,
        string TargetDirectory,
        string? ErrorFilePath,
        string? ManifestDirectory,
        bool Relaunch);
}
