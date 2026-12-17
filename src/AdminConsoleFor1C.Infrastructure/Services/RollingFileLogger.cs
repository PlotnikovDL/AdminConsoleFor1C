using System.Globalization;
using System.Text;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class RollingFileLogger
{
    public const long DefaultMaxFileBytes = 2 * 1024 * 1024;
    public const int DefaultMaxFiles = 5;

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock sync = new();
    private readonly string logDirectory;
    private readonly string filePrefix;
    private readonly long maxFileBytes;
    private readonly int maxFiles;

    public RollingFileLogger(
        string logDirectory,
        string filePrefix = "app",
        long maxFileBytes = DefaultMaxFileBytes,
        int maxFiles = DefaultMaxFiles)
    {
        if (string.IsNullOrWhiteSpace(logDirectory))
        {
            throw new ArgumentException("Log directory must be specified.", nameof(logDirectory));
        }

        if (string.IsNullOrWhiteSpace(filePrefix)
            || filePrefix.Any(static ch => ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
        {
            throw new ArgumentException("Log file prefix contains invalid characters.", nameof(filePrefix));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFiles);

        this.logDirectory = logDirectory;
        this.filePrefix = filePrefix;
        this.maxFileBytes = maxFileBytes;
        this.maxFiles = maxFiles;
    }

    public string LogDirectory => logDirectory;
    public string CurrentLogPath => Path.Combine(logDirectory, $"{filePrefix}.log");

    public void Info(string source, string message, params string?[] secrets)
        => Write("INFO", source, message, exception: null, secrets);

    public void Warning(string source, string message, params string?[] secrets)
        => Write("WARN", source, message, exception: null, secrets);

    public void Error(string source, string message, Exception? exception = null, params string?[] secrets)
        => Write("ERROR", source, message, exception, secrets);

    public void Fatal(string source, string message, Exception? exception = null, params string?[] secrets)
        => Write("FATAL", source, message, exception, secrets);

    public void Write(string level, string source, string message, Exception? exception = null, params string?[] secrets)
    {
        try
        {
            var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
            var builder = new StringBuilder();
            builder.Append(timestamp)
                .Append(" [").Append(string.IsNullOrWhiteSpace(level) ? "INFO" : level.Trim().ToUpperInvariant()).Append("] [")
                .Append(string.IsNullOrWhiteSpace(source) ? "App" : source.Trim()).Append("] ")
                .AppendLine(Sanitize(message, secrets));

            if (exception is not null)
            {
                builder.AppendLine(Sanitize(exception.ToString(), secrets));
            }

            var payload = Utf8WithoutBom.GetBytes(builder.ToString());

            lock (sync)
            {
                Directory.CreateDirectory(logDirectory);
                RotateIfNeeded(payload.Length);

                using var stream = new FileStream(
                    CurrentLogPath,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite);
                stream.Write(payload, 0, payload.Length);
                stream.Flush();
            }
        }
        catch (Exception)
        {
            // Logging must never crash the application or mask an unhandled exception.
        }
    }

    private void RotateIfNeeded(int incomingBytes)
    {
        var currentPath = CurrentLogPath;
        if (!File.Exists(currentPath))
        {
            return;
        }

        var info = new FileInfo(currentPath);
        if (info.Length == 0 || info.Length + incomingBytes <= maxFileBytes)
        {
            return;
        }

        if (maxFiles == 1)
        {
            File.Delete(currentPath);
            return;
        }

        var oldestPath = GetArchivePath(maxFiles - 1);
        if (File.Exists(oldestPath))
        {
            File.Delete(oldestPath);
        }

        for (var index = maxFiles - 2; index >= 1; index--)
        {
            var sourcePath = GetArchivePath(index);
            if (File.Exists(sourcePath))
            {
                File.Move(sourcePath, GetArchivePath(index + 1), overwrite: true);
            }
        }

        File.Move(currentPath, GetArchivePath(1), overwrite: true);
    }

    private string GetArchivePath(int index) => Path.Combine(logDirectory, $"{filePrefix}.{index}.log");

    private static string Sanitize(string? text, string?[] secrets)
    {
        var redacted = SecretRedactor.Redact(text, secrets);
        return SecretRedactor.RedactCommandLineSecrets(redacted);
    }
}
