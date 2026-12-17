using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Services;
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
                    ElevatedWorkerCommandRunner.ModeArgument,
                    "service", "start",
                    "--name", "AnyService",
                    "--result-pipe", pipeName,
                    "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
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

    [Fact]
    public async Task ControllerPassesElevatedWorkerModeArgumentFirst()
    {
        var scriptPath = WriteTempScript("""
            $firstArg = if ($args.Length -gt 0) { $args[0] } else { '' }
            $idx = [Array]::IndexOf($args, '--result-pipe')
            $pipeName = $args[$idx + 1]
            $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::Out)
            $pipe.Connect(5000)
            $payload = if ($firstArg -ceq '--elevated-worker') {
                '{"Success":true,"ErrorMessage":null}'
            } else {
                "{`"Success`":false,`"ErrorMessage`":`"Unexpected first arg: $firstArg`"}"
            }
            $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
            $len = [BitConverter]::GetBytes([int]$bytes.Length)
            $pipe.Write($len, 0, 4)
            $pipe.Write($bytes, 0, $bytes.Length)
            $pipe.Flush()
            $pipe.Dispose()
            if ($firstArg -ceq '--elevated-worker') { exit 0 } else { exit 2 }
            """);
        try
        {
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            using var controller = new ElevatedWorkerOneCServiceController(
                powershell,
                useElevation: false,
                extraLeadingArguments: ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath]);

            await controller.StartAsync("AnyService");
        }
        finally
        {
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
        }
    }

    [Fact]
    public async Task RealElevatedWorkerSessionDoesNotCreateVisibleWindow()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"App executable not found at {workerPath}");

        using var server = ElevatedWorkerSessionPipe.CreateServer(out var pipeName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList =
            {
                ElevatedWorkerCommandRunner.ModeArgument,
                "session",
                "--pipe", pipeName,
                "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            }
        })!;

        try
        {
            await server.WaitForConnectionAsync(timeout.Token);
            process.Refresh();
            Assert.Equal(IntPtr.Zero, process.MainWindowHandle);
            Assert.False(HasVisibleWindow(process.Id), "Elevated worker mode created a visible GUI window.");

            await ElevatedWorkerSessionPipe.WriteMessageAsync(
                server,
                new ElevatedWorkerSessionRequest { Action = "ping" },
                timeout.Token);
            var pingResponse = await ElevatedWorkerSessionPipe.ReadMessageAsync<ElevatedWorkerCommandResult>(server, timeout.Token);
            Assert.NotNull(pingResponse);
            Assert.True(pingResponse!.Success);

            Assert.False(HasVisibleWindow(process.Id), "Elevated worker mode created a visible GUI window after ping.");

            await ElevatedWorkerSessionPipe.WriteMessageAsync(
                server,
                new ElevatedWorkerSessionRequest { Action = "shutdown" },
                timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task CommandRunner_ReturnsNonZeroForEmptyAndUnknownCommands()
    {
        Assert.Equal(1, await ElevatedWorkerCommandRunner.RunAsync([]));
        Assert.Equal(1, await ElevatedWorkerCommandRunner.RunAsync(["unknown", "start"]));
        Assert.Equal(1, await ElevatedWorkerCommandRunner.RunAsync(["session"]));
    }

    [Fact]
    public async Task CommandRunner_ExecutesServiceStartAndWritesSuccessOverPipe()
    {
        var stub = new RecordingController();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
        var receiveTask = ElevatedWorkerResultPipe.ReceiveAsync(server, Environment.ProcessId, timeout.Token);

        var exitCode = await ElevatedWorkerCommandRunner.RunAsync(
            [
                "service", "start",
                "--name", "Test1CService",
                "--result-pipe", pipeName,
                "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            ],
            () => stub);

        var result = await receiveTask;
        Assert.Equal(0, exitCode);
        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(["start:Test1CService"], stub.Calls);
    }

    [Fact]
    public async Task CommandRunner_RejectsLegacyResultArgumentAndRedactsSecretsInSession()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
        var receiveTask = ElevatedWorkerResultPipe.ReceiveAsync(server, Environment.ProcessId, timeout.Token);

        var exitCode = await ElevatedWorkerCommandRunner.RunAsync(
            [
                "service", "start",
                "--name", "Test1CService",
                "--result-pipe", pipeName,
                "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                "--result", "ignored.json"
            ],
            static () => new RecordingController());

        var result = await receiveTask;
        Assert.Equal(1, exitCode);
        Assert.False(result.Success);
        Assert.Contains("--result", result.ErrorMessage);

        using var sessionServer = ElevatedWorkerSessionPipe.CreateServer(out var sessionPipeName);
        var sessionTask = ElevatedWorkerCommandRunner.RunAsync(
            ["session", "--pipe", sessionPipeName, "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)],
            static () => new FailingController("Boom with SuperSecretPwd123"));

        await sessionServer.WaitForConnectionAsync(timeout.Token);
        await ElevatedWorkerSessionPipe.WriteMessageAsync(
            sessionServer,
            new ElevatedWorkerSessionRequest
            {
                Action = "start",
                ServiceName = "Svc",
                Password = "SuperSecretPwd123"
            },
            timeout.Token);
        var response = await ElevatedWorkerSessionPipe.ReadMessageAsync<ElevatedWorkerCommandResult>(sessionServer, timeout.Token);
        Assert.NotNull(response);
        Assert.False(response!.Success);
        Assert.DoesNotContain("SuperSecretPwd123", response.ErrorMessage ?? string.Empty);

        await ElevatedWorkerSessionPipe.WriteMessageAsync(
            sessionServer,
            new ElevatedWorkerSessionRequest { Action = "shutdown" },
            timeout.Token);
        Assert.Equal(0, await sessionTask.WaitAsync(timeout.Token));
    }

    [Fact]
    public async Task RealElevatedWorkerSupportsUseShellExecuteWithArgumentListAndSpacesInServiceName()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"App executable not found at {workerPath}");

        var serviceName = "AdminConsoleFor1C Missing " + Guid.NewGuid().ToString("N");
        using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList =
            {
                ElevatedWorkerCommandRunner.ModeArgument,
                "service", "start",
                "--name", serviceName,
                "--result-pipe", pipeName,
                "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            }
        })!;

        try
        {
            var result = await ElevatedWorkerResultPipe.ReceiveAsync(server, process.Id, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            Assert.Equal(1, process.ExitCode);
            Assert.False(result.Success);
            Assert.Contains(serviceName, result.ErrorMessage ?? string.Empty);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task CommandRunner_ExecutesProcessTerminateAndRejectsInvalidPid()
    {
        var stub = new RecordingController();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = ElevatedWorkerResultPipe.CreateServer(out var pipeName);
        var receiveTask = ElevatedWorkerResultPipe.ReceiveAsync(server, Environment.ProcessId, timeout.Token);

        var exitCode = await ElevatedWorkerCommandRunner.RunAsync(
            [
                "process", "terminate",
                "--pid", "4242",
                "--process-name", "rphost.exe",
                "--start-ticks", "123456789",
                "--result-pipe", pipeName,
                "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            ],
            () => stub);

        var result = await receiveTask;
        Assert.Equal(0, exitCode);
        Assert.True(result.Success);
        Assert.Equal(["kill:4242:rphost.exe:123456789"], stub.Calls);

        Assert.Equal(1, await ElevatedWorkerCommandRunner.RunAsync(
            ["process", "terminate", "--pid", "0", "--process-name", "rphost.exe"],
            static () => new RecordingController()));
    }

    private static string FindBuiltWorkerPath() => FindBuiltAppExecutablePath();

    internal static string FindBuiltAppExecutablePath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = directory.Parent?.Name ?? "Debug";
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AdminConsoleFor1C.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var appRoot = Path.Combine(directory!.FullName, "src", "AdminConsoleFor1C.App");
        var candidates = new[]
        {
            Path.Combine(appRoot, "bin", "x64", configuration, "net10.0-windows10.0.26100.0", "win-x64", "AdminConsoleFor1C.App.exe"),
            Path.Combine(appRoot, "bin", configuration, "net10.0-windows10.0.26100.0", "win-x64", "AdminConsoleFor1C.App.exe")
        };

        var existing = candidates
            .Where(File.Exists)
            .OrderByDescending(static exePath =>
            {
                var dllPath = Path.ChangeExtension(exePath, ".dll");
                return File.Exists(dllPath) ? File.GetLastWriteTimeUtc(dllPath) : File.GetLastWriteTimeUtc(exePath);
            })
            .FirstOrDefault();

        return existing ?? candidates[0];
    }

    private static bool HasVisibleWindow(int processId)
    {
        var found = false;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == (uint)processId && IsWindowVisible(hwnd))
            {
                found = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private sealed class RecordingController : IOneCServiceController
    {
        public List<string> Calls { get; } = [];
        public Task RegisterAsync(OneCServiceRegistrationRequest request, string? password = null, CancellationToken cancellationToken = default) { Calls.Add("register:" + request.ServiceName); return Task.CompletedTask; }
        public Task StartAsync(string serviceName, CancellationToken cancellationToken = default) { Calls.Add("start:" + serviceName); return Task.CompletedTask; }
        public Task StopAsync(string serviceName, CancellationToken cancellationToken = default) { Calls.Add("stop:" + serviceName); return Task.CompletedTask; }
        public Task RestartAsync(string serviceName, CancellationToken cancellationToken = default) { Calls.Add("restart:" + serviceName); return Task.CompletedTask; }
        public Task DeleteAsync(OneCServiceDeletionRequest request, CancellationToken cancellationToken = default) { Calls.Add("delete:" + request.ServiceName); return Task.CompletedTask; }
        public Task TerminateProcessAsync(uint processId, string expectedProcessName, long? expectedStartTimeUtcTicks, CancellationToken cancellationToken = default) { Calls.Add($"kill:{processId}:{expectedProcessName}:{expectedStartTimeUtcTicks}"); return Task.CompletedTask; }
    }

    private sealed class FailingController(string error) : IOneCServiceController
    {
        public Task RegisterAsync(OneCServiceRegistrationRequest request, string? password = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException(error);
        public Task StartAsync(string serviceName, CancellationToken cancellationToken = default) => throw new InvalidOperationException(error);
        public Task StopAsync(string serviceName, CancellationToken cancellationToken = default) => throw new InvalidOperationException(error);
        public Task RestartAsync(string serviceName, CancellationToken cancellationToken = default) => throw new InvalidOperationException(error);
        public Task DeleteAsync(OneCServiceDeletionRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException(error);
    }
}
