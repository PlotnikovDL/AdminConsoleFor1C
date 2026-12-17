using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Services;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class WindowsOneCServiceControllerTests
{
    private static OneCServiceInfo Agent(string name = "1C-Agent", uint? pid = 100) => new()
    {
        Name = name,
        DisplayName = "1C:Enterprise Server Agent",
        Kind = OneCServiceKind.ServerAgent,
        State = "Running",
        Status = "OK",
        ProcessId = pid,
        ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe"
    };

    private static OneCProcessInfo Proc(uint pid, uint? parentPid = null, OneCProcessKind kind = OneCProcessKind.WorkerProcess) => new()
    {
        Name = kind == OneCProcessKind.ServerAgent ? "ragent.exe" : kind == OneCProcessKind.ClusterManager ? "rmngr.exe" : "rphost.exe",
        Kind = kind,
        ProcessId = pid,
        ParentProcessId = parentPid
    };

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RejectsEmptyServiceName(string name)
    {
        var events = new List<string>();
        var controller = new WindowsOneCServiceController(
            new FakeServiceInventory([Agent()]),
            new FakeProcessInventory([]),
            (s, _) => events.Add("start:" + s),
            (s, _) => events.Add("stop:" + s));

        await Assert.ThrowsAsync<ArgumentException>(() => controller.StartAsync(name));
        await Assert.ThrowsAsync<ArgumentException>(() => controller.StopAsync(name));
        await Assert.ThrowsAsync<ArgumentException>(() => controller.RestartAsync(name));
        Assert.Empty(events);
    }

    [Theory]
    [InlineData("CDPUserSvc_1c2a3b")]
    [InlineData("Spooler")]
    [InlineData("UnknownKind")]
    [InlineData("SpoofedExecutable")]
    public async Task RejectsUnknownOrNonOneCServicesForAllLifecycleActions(string name)
    {
        var services = new[]
        {
            Agent(),
            new OneCServiceInfo
            {
                Name = "UnknownKind",
                DisplayName = "1C Fake",
                Kind = OneCServiceKind.Unknown,
                State = "Running",
                Status = "OK",
                ExecutablePath = @"C:\Windows\System32\svchost.exe"
            },
            Agent("SpoofedExecutable") with { ExecutablePath = @"C:\Windows\System32\svchost.exe" }
        };
        var events = new List<string>();
        var controller = new WindowsOneCServiceController(
            new FakeServiceInventory(services),
            new FakeProcessInventory([]),
            (s, _) => events.Add("start:" + s),
            (s, _) => events.Add("stop:" + s));

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync(name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StopAsync(name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.RestartAsync(name));
        Assert.Empty(events);
    }

    [Fact]
    public async Task RestartWaitsForRootAndDescendantProcessesBeforeStarting()
    {
        var events = new List<string>();
        var snapshots = new Queue<IReadOnlyList<OneCProcessInfo>>(
        [
            [Proc(100, null, OneCProcessKind.ServerAgent), Proc(200, 100, OneCProcessKind.ClusterManager), Proc(300, 200, OneCProcessKind.WorkerProcess)],
            [Proc(200, 100, OneCProcessKind.ClusterManager), Proc(300, 200, OneCProcessKind.WorkerProcess)],
            [Proc(300, 200, OneCProcessKind.WorkerProcess)],
            [Proc(999, null, OneCProcessKind.WorkerProcess)]
        ]);
        var processInventory = new FakeProcessInventory(() =>
        {
            var next = snapshots.Count > 1 ? snapshots.Dequeue() : snapshots.Peek();
            events.Add("poll:" + string.Join(',', next.Select(p => p.ProcessId)));
            return next;
        });

        var controller = new WindowsOneCServiceController(
            new FakeServiceInventory([Agent()]),
            processInventory,
            (s, _) => events.Add("start:" + s),
            (s, _) => events.Add("stop:" + s),
            commandTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10));

        await controller.RestartAsync("1C-Agent");

        Assert.Equal(
            [
                "poll:100,200,300",
                "stop:1C-Agent",
                "poll:200,300",
                "poll:300",
                "poll:999",
                "start:1C-Agent"
            ],
            events);
    }

    [Fact]
    public async Task RestartThrowsTimeoutAndDoesNotStartWhenChildProcessHangs()
    {
        var events = new List<string>();
        var controller = new WindowsOneCServiceController(
            new FakeServiceInventory([Agent()]),
            new FakeProcessInventory([Proc(100, null, OneCProcessKind.ServerAgent), Proc(300, 100, OneCProcessKind.WorkerProcess)]),
            (s, _) => events.Add("start:" + s),
            (s, _) => events.Add("stop:" + s),
            commandTimeout: TimeSpan.FromMilliseconds(60),
            pollInterval: TimeSpan.FromMilliseconds(15));

        var error = await Assert.ThrowsAsync<TimeoutException>(() => controller.RestartAsync("1C-Agent"));

        Assert.Contains("100", error.Message);
        Assert.Contains("300", error.Message);
        Assert.Contains("stop:1C-Agent", events);
        Assert.DoesNotContain("start:1C-Agent", events);
    }

    private sealed class FakeServiceInventory(IReadOnlyList<OneCServiceInfo> services) : IOneCServiceInventory
    {
        public Task<IReadOnlyList<OneCServiceInfo>> GetServicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(services);
    }

    private sealed class FakeProcessInventory(Func<IReadOnlyList<OneCProcessInfo>> provider) : IOneCProcessInventory
    {
        public FakeProcessInventory(IReadOnlyList<OneCProcessInfo> processes) : this(() => processes) { }
        public Task<IReadOnlyList<OneCProcessInfo>> GetProcessesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(provider());
    }
}
