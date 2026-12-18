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

    [Theory]
    [InlineData(1545, "srv1.example.test:1540")]
    [InlineData(49152, "office.test:1540")]
    [InlineData(1, "198.51.100.10:2540")]
    [InlineData(65535, "[::1]:1540")]
    public void BuildRasArguments_OmitsMonitorFlagsAndUsesExactClusterArguments(int port, string agentAddress)
    {
        var args = TemporaryRasSessionFactory.BuildRasArguments(port, agentAddress);

        Assert.Equal(["cluster", $"--port={port}", agentAddress], args);
        Assert.DoesNotContain(args, a => a.StartsWith("--monitor", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void BuildRasArguments_RejectsOutOfRangePort(int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TemporaryRasSessionFactory.BuildRasArguments(port, "srv.test:1540"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildRasArguments_RejectsBlankAgentAddress(string agentAddress)
    {
        Assert.Throws<ArgumentException>(() => TemporaryRasSessionFactory.BuildRasArguments(1545, agentAddress));
    }
}
