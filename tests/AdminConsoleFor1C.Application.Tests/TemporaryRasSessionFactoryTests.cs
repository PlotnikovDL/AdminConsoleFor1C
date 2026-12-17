using System.Diagnostics;
using System.Runtime.Versioning;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class TemporaryRasSessionFactoryTests
{
    [Fact]
    public async Task TerminateAndDrainAsync_KillsProcessAndDoesNotHangOnUnfinishedStreams()
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/c ping -n 15 127.0.0.1 >nul",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        var neverEndingOutput = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        var neverEndingError = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously).Task;

        var stopwatch = Stopwatch.StartNew();
        await TemporaryRasSessionFactory.TerminateAndDrainAsync(
            process,
            neverEndingOutput,
            neverEndingError,
            TimeSpan.FromMilliseconds(200));
        stopwatch.Stop();

        Assert.True(process.HasExited);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"TerminateAndDrainAsync took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void KillOwned_IgnoresAlreadyExitedOrUnstartedProcess()
    {
        using var unstarted = new Process();
        Assert.Null(Record.Exception(() => TemporaryRasSessionFactory.KillOwned(unstarted)));
    }
}
