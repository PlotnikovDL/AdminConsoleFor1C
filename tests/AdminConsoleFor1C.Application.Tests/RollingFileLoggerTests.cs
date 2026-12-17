using System.Text;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class RollingFileLoggerTests
{
    [Fact]
    public void WritesRedactedUtf8LogAndRotatesFilesWithinLimit()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "logs-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logger = new RollingFileLogger(directory, filePrefix: "app", maxFileBytes: 180, maxFiles: 3);
            for (var index = 0; index < 8; index++)
            {
                logger.Error(
                    "Test",
                    $"Entry {index} raw-secret --db-pwd=flag-secret --cluster-pwd=\"quoted secret\"",
                    new InvalidOperationException("inner raw-secret"),
                    "raw-secret");
            }

            Assert.True(File.Exists(Path.Combine(directory, "app.log")));
            Assert.True(File.Exists(Path.Combine(directory, "app.1.log")));
            Assert.True(File.Exists(Path.Combine(directory, "app.2.log")));
            Assert.False(File.Exists(Path.Combine(directory, "app.3.log")));

            var allText = string.Join("\n", Directory.GetFiles(directory, "app*.log").Select(f => File.ReadAllText(f, Encoding.UTF8)));
            Assert.DoesNotContain("raw-secret", allText);
            Assert.DoesNotContain("flag-secret", allText);
            Assert.DoesNotContain("quoted secret", allText);
            Assert.Contains("***", allText);

            var rawBytes = File.ReadAllBytes(Path.Combine(directory, "app.log"));
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DoesNotThrowWhenTargetDirectoryIsAnExistingFile()
    {
        var blockingFile = Path.Combine(AppContext.BaseDirectory, "logs-file-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(blockingFile, "block");
            var logger = new RollingFileLogger(blockingFile);
            var exception = Record.Exception(() => logger.Info("Test", "message"));
            Assert.Null(exception);
        }
        finally
        {
            if (File.Exists(blockingFile)) File.Delete(blockingFile);
        }
    }
}
