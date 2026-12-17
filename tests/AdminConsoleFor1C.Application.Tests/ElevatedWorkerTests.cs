using System.Runtime.Versioning;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class ElevatedWorkerTests
{
    [Fact]
    public async Task ResultPipeRoundTripsResultForExpectedProcesses()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
        var receive = ElevatedWorkerResultPipe.ReceiveAsync(server, Environment.ProcessId, timeout.Token);
        await ElevatedWorkerResultPipe.SendAsync(pipeName, Environment.ProcessId, new(false, "Ошибка службы 1С"), timeout.Token);
        var result = await receive;

        Assert.False(result.Success);
        Assert.Equal("Ошибка службы 1С", result.ErrorMessage);
    }

    [Fact]
    public async Task ResultPipeRejectsUnexpectedClientPid()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
        var receive = ElevatedWorkerResultPipe.ReceiveAsync(server, int.MaxValue, timeout.Token);
        var send = ElevatedWorkerResultPipe.SendAsync(pipeName, Environment.ProcessId, new(true, null), timeout.Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => receive);
        server.Dispose();
        try { await send; } catch (IOException) { }
    }

    [Fact]
    public async Task ResultPipeRejectsUnexpectedServerPid()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
        var waitTask = server.WaitForConnectionAsync(timeout.Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ElevatedWorkerResultPipe.SendAsync(pipeName, int.MaxValue, new(true, null), timeout.Token));
        await waitTask;
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"..\evil")]
    [InlineData("a/b")]
    public async Task ResultPipeRejectsInvalidPipeName(string pipeName)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ElevatedWorkerResultPipe.SendAsync(pipeName, Environment.ProcessId, new(true, null)));
    }

    [Fact]
    public void ValidateResult_ChecksExitCodeEvenWhenSuccessIsTrue()
    {
        ElevatedWorkerOneCServiceController.ValidateResult(0, new(true, null));

        var mismatch = Assert.Throws<InvalidOperationException>(() =>
            ElevatedWorkerOneCServiceController.ValidateResult(1, new(true, null)));
        Assert.Contains("1", mismatch.Message);

        var failure = Assert.Throws<InvalidOperationException>(() =>
            ElevatedWorkerOneCServiceController.ValidateResult(0, new(false, "Отказ")));
        Assert.Equal("Отказ", failure.Message);

        var missing = Assert.Throws<InvalidOperationException>(() =>
            ElevatedWorkerOneCServiceController.ValidateResult(5, null));
        Assert.Contains("5", missing.Message);
    }

    [Fact]
    public async Task ControllerReportsMissingResultWhenWorkerExitsWithoutConnecting()
    {
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var controller = new ElevatedWorkerOneCServiceController(
            cmdPath,
            useElevation: false,
            postExitResultGrace: TimeSpan.FromMilliseconds(100),
            extraLeadingArguments: ["/c", "exit", "/b", "7", "rem"]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync("AnyService"));
        Assert.Contains("7", error.Message);
    }

    [Fact]
    public async Task ControllerTimesOutWhenWorkerNeverWritesToResultPipe()
    {
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var controller = new ElevatedWorkerOneCServiceController(
            cmdPath,
            useElevation: false,
            operationTimeout: TimeSpan.FromMilliseconds(300),
            extraLeadingArguments: ["/c", "ping", "-n", "15", "127.0.0.1", ">nul", "&&", "rem"]);

        await Assert.ThrowsAsync<TimeoutException>(() => controller.StartAsync("AnyService"));
    }

    [Fact]
    public async Task RealElevatedWorkerReturnsErrorOverNamedPipeForUnknownService()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"Worker executable not found at {workerPath}");

        var controller = new ElevatedWorkerOneCServiceController(workerPath, useElevation: false);
        var missingService = "AdminConsoleFor1C-UnitTest-" + Guid.NewGuid().ToString("N");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync(missingService));
        Assert.Contains(missingService, error.Message);
    }

    [Fact]
    public async Task RealElevatedWorkerRejectsLegacyResultFileArgumentWithoutCreatingFile()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"Worker executable not found at {workerPath}");

        var forbiddenFile = Path.Combine(AppContext.BaseDirectory, "forbidden-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = workerPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                ArgumentList =
                {
                    "service", "start",
                    "--name", "AnyService",
                    "--result-pipe", pipeName,
                    "--parent-pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--result", forbiddenFile
                }
            })!;

            var result = await ElevatedWorkerResultPipe.ReceiveAsync(server, process.Id, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            Assert.Equal(1, process.ExitCode);
            Assert.False(result.Success);
            Assert.Contains("--result", result.ErrorMessage);
            Assert.False(File.Exists(forbiddenFile));
        }
        finally
        {
            if (File.Exists(forbiddenFile)) File.Delete(forbiddenFile);
        }
    }

    [Fact]
    public async Task RealElevatedWorkerRejectsSystemServiceCDPUserSvc()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"Worker executable not found at {workerPath}");

        var controller = new ElevatedWorkerOneCServiceController(workerPath, useElevation: false);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync("CDPUserSvc_1c2a3b"));
        Assert.Contains("CDPUserSvc_1c2a3b", error.Message);
    }

    [Fact]
    public async Task ControllerFailsWhenWorkerReportsSuccessButExitsNonZero()
    {
        var scriptPath = WriteTempScript("""
            $idx = [Array]::IndexOf($args, '--result-pipe')
            $pipeName = $args[$idx + 1]
            $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::Out)
            $pipe.Connect(5000)
            $bytes = [Text.Encoding]::UTF8.GetBytes('{"Success":true,"ErrorMessage":null}')
            $len = [BitConverter]::GetBytes([int]$bytes.Length)
            $pipe.Write($len, 0, 4)
            $pipe.Write($bytes, 0, $bytes.Length)
            $pipe.Flush()
            $pipe.Dispose()
            exit 3
            """);
        try
        {
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var controller = new ElevatedWorkerOneCServiceController(
                powershell,
                useElevation: false,
                extraLeadingArguments: ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath]);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync("AnyService"));
            Assert.Contains("3", error.Message);
            Assert.Contains("подтверждение", error.Message);
        }
        finally
        {
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
        }
    }

    [Fact]
    public async Task ControllerTimesOutWaitingForExitAfterResultIsSent()
    {
        var scriptPath = WriteTempScript("""
            $idx = [Array]::IndexOf($args, '--result-pipe')
            $pipeName = $args[$idx + 1]
            $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::Out)
            $pipe.Connect(5000)
            $bytes = [Text.Encoding]::UTF8.GetBytes('{"Success":true,"ErrorMessage":null}')
            $len = [BitConverter]::GetBytes([int]$bytes.Length)
            $pipe.Write($len, 0, 4)
            $pipe.Write($bytes, 0, $bytes.Length)
            $pipe.Flush()
            $pipe.Dispose()
            Start-Sleep -Seconds 30
            """);
        try
        {
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var controller = new ElevatedWorkerOneCServiceController(
                powershell,
                useElevation: false,
                exitTimeout: TimeSpan.FromMilliseconds(300),
                extraLeadingArguments: ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath]);

            await Assert.ThrowsAsync<TimeoutException>(() => controller.StartAsync("AnyService"));
        }
        finally
        {
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
        }
    }

    private static string WriteTempScript(string content)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "worker-stub-" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task ControllerTimesOutOnRegistrationPipeWhenWorkerNeverConnects()
    {
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var controller = new ElevatedWorkerOneCServiceController(
            cmdPath,
            useElevation: false,
            registrationPipeTimeout: TimeSpan.FromMilliseconds(300),
            extraLeadingArguments: ["/c", "ping", "-n", "15", "127.0.0.1", ">nul", "&&", "rem"]);
        var request = new AdminConsoleFor1C.Core.Services.OneCServiceRegistrationRequest
        {
            ServiceName = "1C:Enterprise 8.3 Server Agent 1540 8.3.27.2170",
            ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe",
            DataDirectory = @"C:\Program Files\1cv8\srvinfo\1540"
        };

        await Assert.ThrowsAsync<TimeoutException>(() => controller.RegisterAsync(request));
    }

    private static string FindBuiltWorkerPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = directory.Parent?.Name ?? "Debug";
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AdminConsoleFor1C.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(
            directory!.FullName,
            "src",
            "AdminConsoleFor1C.ElevatedWorker",
            "bin",
            configuration,
            "net10.0",
            "AdminConsoleFor1C.ElevatedWorker.exe");
    }
}
