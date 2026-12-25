using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class IbcmdBackupEngine : IIbcmdBackupEngine
{
    public async Task ExecuteDumpAsync(
        string ibcmdPath,
        OneCInfobaseSummaryInfo infobase,
        string? effectiveDbUser,
        string? dbPassword,
        OneCInfobaseCredentials? ibCreds,
        string outputPath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default)
    {
        var tempDataDir = CreateIsolatedDataDirectory("dump");
        try
        {
            var useStdinPwd = !string.IsNullOrWhiteSpace(effectiveDbUser) && !string.IsNullOrEmpty(dbPassword);
            var args = BackupCommandBuilder.BuildIbcmdDumpArguments(
                infobase,
                tempDataDir,
                outputPath,
                effectiveDbUser,
                useStdinPwd,
                ibCreds);

            await RunIbcmdAsync(ibcmdPath, args, useStdinPwd ? dbPassword : null, ibCreds?.Password, timeoutSeconds, log, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            SafeDeleteDirectory(tempDataDir);
        }
    }

    public async Task ExecuteRestoreAsync(
        string ibcmdPath,
        OneCInfobaseSummaryInfo infobase,
        string? effectiveDbUser,
        string? dbPassword,
        OneCInfobaseCredentials? ibCreds,
        string sourcePath,
        bool force,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default)
    {
        var tempDataDir = CreateIsolatedDataDirectory("restore");
        try
        {
            var useStdinPwd = !string.IsNullOrWhiteSpace(effectiveDbUser) && !string.IsNullOrEmpty(dbPassword);
            var args = BackupCommandBuilder.BuildIbcmdRestoreArguments(
                infobase,
                tempDataDir,
                sourcePath,
                effectiveDbUser,
                useStdinPwd,
                ibCreds,
                force);

            await RunIbcmdAsync(ibcmdPath, args, useStdinPwd ? dbPassword : null, ibCreds?.Password, timeoutSeconds, log, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            SafeDeleteDirectory(tempDataDir);
        }
    }

    public async Task<BackupVerificationResult> VerifyDtFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new BackupVerificationResult(false, BackupArtifactFormat.OneCDt, $"Файл .dt не найден: {filePath}");

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length < 16)
        {
            return new BackupVerificationResult(
                false,
                BackupArtifactFormat.OneCDt,
                $"Файл .dt повреждён или пуст (размер: {fileInfo.Length} Б).",
                fileInfo.Length);
        }

        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 64, useAsync: true);
        var header = new byte[16];
        var read = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken).ConfigureAwait(false);
        var headerText = Encoding.ASCII.GetString(header, 0, read);
        var looksLike1CDt = headerText.StartsWith("1CIBDmpF", StringComparison.Ordinal)
            || (read >= 2 && header[0] == 0x50 && header[1] == 0x4B) // PK zip header in newer/compressed formats
            || (read >= 2 && header[0] == 0x78 && header[1] is 0x01 or 0x5E or 0x9C or 0xDA); // zlib stream

        stream.Position = 0;
        var hashBytes = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        var sha256 = Convert.ToHexString(hashBytes).ToLowerInvariant();

        if (!looksLike1CDt)
        {
            return new BackupVerificationResult(
                false,
                BackupArtifactFormat.OneCDt,
                $"Заголовок файла не похож на формат выгрузки 1С .dt (размер {BackupCommandBuilder.FormatByteSize(fileInfo.Length)}, SHA-256: {sha256[..16]}…).",
                fileInfo.Length,
                sha256);
        }

        var summary = $"Файл .dt читается корректно: заголовок 1С подтверждён, размер {BackupCommandBuilder.FormatByteSize(fileInfo.Length)}, SHA-256: {sha256[..16]}… (для полной логической проверки выполните тестовое восстановление через ibcmd restore).";
        return new BackupVerificationResult(true, BackupArtifactFormat.OneCDt, summary, fileInfo.Length, sha256);
    }

    private static async Task RunIbcmdAsync(
        string ibcmdPath,
        IReadOnlyList<string> arguments,
        string? stdinDatabasePassword,
        string? infobaseUserPassword,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ibcmdPath,
            WorkingDirectory = Path.GetDirectoryName(ibcmdPath) ?? string.Empty,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Не удалось запустить ibcmd.exe («{ibcmdPath}»).");

        try
        {
            if (stdinDatabasePassword is not null)
            {
                await process.StandardInput.WriteLineAsync(stdinDatabasePassword).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Process may have exited immediately with a validation error.
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeoutSeconds > 0)
            linkedCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var errorLines = new List<string>();
        string Clean(string line)
            => SecretRedactor.Redact(SecretRedactor.RedactCommandLineSecrets(line), stdinDatabasePassword, infobaseUserPassword);

        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(linkedCts.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var safe = Clean(line);
                log?.Report(safe);
                if (safe.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) || safe.Contains("Ошибка", StringComparison.OrdinalIgnoreCase))
                {
                    lock (errorLines)
                    {
                        if (errorLines.Count < 30) errorLines.Add(safe);
                    }
                }
            }
        }, CancellationToken.None);

        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(linkedCts.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var safe = Clean(line);
                lock (errorLines)
                {
                    if (errorLines.Count < 30) errorLines.Add(safe);
                }

                log?.Report(safe);
            }
        }, CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (cancellationToken.IsCancellationRequested)
                throw;
            throw new TimeoutException($"Превышено время ожидания ({timeoutSeconds} с) для ibcmd.exe.");
        }

        try { await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false); }
        catch (OperationCanceledException) { }

        if (process.ExitCode != 0)
        {
            var detail = errorLines.Count > 0
                ? string.Join(Environment.NewLine, errorLines.TakeLast(6))
                : $"код возврата {process.ExitCode}";
            throw new InvalidOperationException($"ibcmd завершился с ошибкой ({process.ExitCode}): {detail}");
        }
    }

    private static string CreateIsolatedDataDirectory(string kind)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ac1c-ibcmd-{kind}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void SafeDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception) { }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception) { }
    }
}
