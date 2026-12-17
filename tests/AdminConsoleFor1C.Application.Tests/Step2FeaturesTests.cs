using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Services;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class Step2FeaturesTests
{
    private const string ClusterId = "11111111-1111-1111-1111-111111111111";
    private const string InfobaseId = "33333333-3333-3333-3333-333333333333";
    private const string SessionId = "22222222-2222-2222-2222-222222222222";
    private const string ProcessId = "44444444-4444-4444-4444-444444444444";

    private static OneCServerConnectionProfile Profile(string version = "8.3.27.2170") => new()
    {
        Name = "Server",
        Host = "server.test",
        PlatformVersion = version,
        PlatformDirectory = @"C:\1C\" + version,
        ClusterUser = "cadmin"
    };

    [Fact]
    public async Task InfobaseClient_ReadInfoPassesAuthAndRedactsBothPasswords()
    {
        var factory = new FakeRasFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2170\n",
            _ => $"infobase : {InfobaseId}\nname : Trade\ndbms : PostgreSQL\nsessions-deny : on\npermission-code : xyz\n"
        });
        var client = new RacInfobaseClient(factory);
        var profile = Profile();
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);
        var creds = new OneCInfobaseCredentials("ibadmin", "ib-secret");

        var info = await client.ReadInfoAsync(profile, target, "cluster-secret", creds);
        Assert.True(info.HasDetailedInfo);
        Assert.True(info.AreSessionsDenied);
        Assert.Equal("xyz", info.PermissionCode);

        var cmd = Assert.Single(factory.Sessions[0].Commands, c => c.Contains("info"));
        Assert.Contains("--infobase=" + InfobaseId, cmd);
        Assert.Contains("--infobase-user=ibadmin", cmd);
        Assert.Contains("--infobase-pwd=ib-secret", cmd);

        var failingFactory = new FakeRasFactory(args => args[0] == "agent"
            ? "version : 8.3.27.2170\n"
            : throw new InvalidOperationException("Failed cluster-secret and ib-secret"));
        var err = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RacInfobaseClient(failingFactory).ReadInfoAsync(profile, target, "cluster-secret", creds));
        Assert.DoesNotContain("cluster-secret", err.Message);
        Assert.DoesNotContain("ib-secret", err.Message);
    }

    [Fact]
    public async Task InfobaseClient_UpdateSendsOnlySpecifiedFlagsAndRetriesOn10054()
    {
        var attempts = 0;
        var factory = new FakeRasFactory(args =>
        {
            if (args[0] == "agent") return "version : 8.3.27.2170\n";
            if (++attempts == 1) throw new InvalidOperationException("Socket error 10054 forcibly closed");
            return "";
        });
        var profile = Profile();
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);

        await new RacInfobaseClient(factory).UpdateAsync(
            profile,
            target,
            new OneCInfobaseUpdateOptions { SessionsDeny = true, PermissionCode = "upd" },
            "cpwd",
            null);

        Assert.Equal(2, attempts);
        var cmd = factory.Sessions[0].Commands.Last();
        Assert.Contains("--sessions-deny=on", cmd);
        Assert.Contains("--permission-code=upd", cmd);
        Assert.DoesNotContain(cmd, a => a.StartsWith("--scheduled-jobs-deny", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InfobaseClient_UpdateNormalizesDatesToIsoAndClearsYearOne()
    {
        var factory = new FakeRasFactory(args => args[0] == "agent" ? "version : 8.3.27.2170\n" : "");
        var profile = Profile();
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);

        await new RacInfobaseClient(factory).UpdateAsync(
            profile,
            target,
            new OneCInfobaseUpdateOptions { DeniedFrom = "2026-12-17 20:00", DeniedTo = "0001-01-01T00:00:00" },
            null,
            null);

        var cmd = factory.Sessions[0].Commands.Last();
        Assert.Contains("--denied-from=2026-12-17T20:00:00", cmd);
        Assert.Contains("--denied-to=", cmd);
    }

    [Fact]
    public async Task InfobaseClient_UpdateAndDropRejectPatchMismatch()
    {
        var factory = new FakeRasFactory(_ => "version : 8.3.27.2214\n");
        var profile = Profile("8.3.27.2170");
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);
        var client = new RacInfobaseClient(factory);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.UpdateAsync(profile, target, new OneCInfobaseUpdateOptions { SessionsDeny = true }, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.DropAsync(profile, target, new OneCInfobaseDropOptions(), null));
    }

    [Fact]
    public async Task InfobaseClient_DropOmitsDestructiveFlagsByDefault()
    {
        var factory = new FakeRasFactory(args => args[0] == "agent" ? "version : 8.3.27.2170\n" : "");
        var profile = Profile();
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);
        var client = new RacInfobaseClient(factory);

        await client.DropAsync(profile, target, new OneCInfobaseDropOptions(), null);
        var defaultCmd = factory.Sessions[0].Commands.Last();
        Assert.Contains("drop", defaultCmd);
        Assert.DoesNotContain("--drop-database", defaultCmd);
        Assert.DoesNotContain("--clear-database", defaultCmd);

        await client.DropAsync(profile, target, new OneCInfobaseDropOptions(DropDatabase: true), null);
        var dropCmd = factory.Sessions[1].Commands.Last();
        Assert.Contains("--drop-database", dropCmd);
        Assert.DoesNotContain("--clear-database", dropCmd);

        await client.DropAsync(profile, target, new OneCInfobaseDropOptions(ClearDatabase: true), null);
        var clearCmd = factory.Sessions[2].Commands.Last();
        Assert.Contains("--clear-database", clearCmd);
        Assert.DoesNotContain("--drop-database", clearCmd);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.DropAsync(profile, target, new OneCInfobaseDropOptions(DropDatabase: true, ClearDatabase: true), null));
    }

    [Fact]
    public async Task SessionClient_RequestsLicensesAndEnrichesRphostAndInfobaseSessions()
    {
        var factory = new FakeRasFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2170\n",
            "cluster" => $"cluster : {ClusterId}\nname : \"C\"\n",
            "infobase" => $"infobase : {InfobaseId}\nname : \"Trade\"\n",
            "process" => $"process : {ProcessId}\nhost : app01\nport : 1560\npid : 9001\n",
            _ => $"session : {SessionId}\nsession-id : 5\nuser-name : \"User\"\nprocess : {ProcessId}\nlicense-type : HASP\n"
        });
        var profile = Profile();
        var client = new RacServerSessionClient(factory);

        var snapshot = await client.ReadAsync(profile, null);
        var session = Assert.Single(Assert.Single(snapshot.Clusters).Sessions);
        Assert.Equal("app01:1560 (PID 9001)", session.ProcessPresentation);
        Assert.Equal("HASP", session.LicenseType);
        Assert.Contains(factory.Sessions[0].Commands, c => c.Contains("session") && c.Contains("--licenses"));

        // ReadInfobaseSessionsAsync must populate missing infobase field.
        var ibSessions = await client.ReadInfobaseSessionsAsync(profile, ClusterId, InfobaseId, null);
        Assert.Equal(InfobaseId, Assert.Single(ibSessions).InfobaseUuid);
    }

    [Fact]
    public async Task SessionClient_ReadsDiagnosticsSeparatelyFromLicensesAndSupportsTerminationMatch()
    {
        const string idleSessionId = "55555555-5555-5555-5555-555555555555";
        const string orphanSessionId = "66666666-6666-6666-6666-666666666666";

        var activeDiagnostics = $"""
            session          : {SessionId}
            session-id       : 11
            infobase         : {InfobaseId}
            process          : {ProcessId}
            user-name        : "Иванов"
            host             : WS-01
            app-id           : 1CV8C
            started-at       : 2026-12-17T22:40:09
            last-active-at   : 2026-12-17T22:43:23
            hibernate        : no
            bytes-all        : 4096
            duration-current : 0
            memory-current   : 0
            cpu-time-current : 0
            cpu-time-total   : 1234
            client-ip        : fe80::1%12
            """;

        var listWithoutLicenses = activeDiagnostics + $"""


            session          : {idleSessionId}
            session-id       : 12
            infobase         : {InfobaseId}
            process          : 00000000-0000-0000-0000-000000000000
            user-name        : "Фоновый"
            host             : APP-01
            app-id           : BackgroundJob
            started-at       : 2026-12-17T22:41:00
            """;

        // Matches real rac 8.3/8.5: `--licenses` omits infobase, session-id, timestamps, process and all metrics.
        var licensesOnly = $"""
            session            : {SessionId}
            user-name          : "Иванов"
            host               : WS-01
            app-id             : 1CV8C
            license-type       : soft
            issued-by-server   : no
            net                : no
            series             : "500000000001"
            short-presentation : "Клиент, 500000000001"
            full-presentation  : "Клиент, 100, 500000000001"

            session            : {orphanSessionId}
            license-type       : HASP
            """;

        var factory = new FakeRasFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2170\n",
            "cluster" => $"cluster : {ClusterId}\nname : \"C\"\n",
            "infobase" => $"infobase : {InfobaseId}\nname : \"Trade\"\n",
            "process" => $"process : {ProcessId}\nhost : app01\nport : 1560\npid : 9001\n",
            "session" when args.Contains("info") => activeDiagnostics,
            "session" when args.Contains("terminate") => string.Empty,
            "session" when args.Contains("--licenses") => licensesOnly,
            "session" => listWithoutLicenses,
            _ => string.Empty
        });

        var profile = Profile();
        var client = new RacServerSessionClient(factory);

        var snapshot = await client.ReadAsync(profile, null);
        var cluster = Assert.Single(snapshot.Clusters);
        Assert.Equal(string.Empty, cluster.DetailsMessage);
        Assert.Equal(2, cluster.Sessions.Count);

        var readCommands = factory.Sessions[0].Commands;
        Assert.Contains(readCommands, c => c.Contains("session") && c.Contains("list") && !c.Contains("--licenses"));
        Assert.Contains(readCommands, c => c.Contains("session") && c.Contains("list") && c.Contains("--licenses"));
        Assert.Contains(readCommands, c => c.Contains("process") && c.Contains("list"));

        var active = cluster.Sessions[0];
        Assert.Equal("11", active.SessionId);
        Assert.Equal(InfobaseId, active.InfobaseUuid);
        Assert.Equal("2026-12-17T22:40:09", active.StartedAt);
        Assert.Equal(1234, active.CpuTimeAll);
        Assert.Equal(4096, active.BytesAll);
        Assert.Equal("fe80::1%12", active.ClientIp);
        Assert.Equal("app01:1560 (PID 9001)", active.ProcessPresentation);
        Assert.Equal("soft", active.LicenseType);
        Assert.Equal(false, active.LicenseIssuedByServer);
        Assert.Equal("Клиент, 100, 500000000001", active.LicenseFullPresentation);

        var idle = cluster.Sessions[1];
        Assert.Null(idle.ProcessUuid);
        Assert.Null(idle.ProcessPresentation);
        Assert.Null(idle.LicenseType);

        // Termination re-reads `session info` (without `--licenses`) and requires InfobaseUuid + StartedAt to match.
        var termResults = await client.TerminateAsync(profile, null, [new OneCSessionTarget(profile.Id, ClusterId, active)], "Stop");
        Assert.True(Assert.Single(termResults).Success);

        // ReadInfobaseSessionsAsync also splits diagnostics and licenses calls with `--infobase=...`.
        var ibSessions = await client.ReadInfobaseSessionsAsync(profile, ClusterId, InfobaseId, null);
        Assert.Equal(2, ibSessions.Count);
        Assert.Equal("soft", ibSessions[0].LicenseType);
        Assert.Equal("11", ibSessions[0].SessionId);
        var ibCommands = factory.Sessions[2].Commands;
        Assert.Contains(ibCommands, c => c.Contains("session") && c.Contains($"--infobase={InfobaseId}") && !c.Contains("--licenses"));
        Assert.Contains(ibCommands, c => c.Contains("session") && c.Contains($"--infobase={InfobaseId}") && c.Contains("--licenses"));
    }

    [Fact]
    public async Task SessionClient_KeepsDiagnosticsWhenLicensesFailAndSkipsUnusedEnrichmentCalls()
    {
        var profile = Profile();
        var idleSession = $"""
            session    : {SessionId}
            session-id : 1
            infobase   : {InfobaseId}
            process    : 00000000-0000-0000-0000-000000000000
            user-name  : "User"
            """;

        // Failure in `--licenses` must be swallowed as best-effort; empty process UUID must skip `process list`.
        var failingLicFactory = new FakeRasFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2170\n",
            "cluster" => $"cluster : {ClusterId}\n",
            "infobase" => string.Empty,
            "session" when args.Contains("--licenses") => throw new InvalidOperationException("license error"),
            "session" => idleSession,
            _ => string.Empty
        });
        var snap = await new RacServerSessionClient(failingLicFactory).ReadAsync(profile, null);
        var cluster = Assert.Single(snap.Clusters);
        Assert.Equal(string.Empty, cluster.DetailsMessage);
        var session = Assert.Single(cluster.Sessions);
        Assert.Equal("1", session.SessionId);
        Assert.Null(session.LicenseType);
        Assert.Null(session.ProcessUuid);
        Assert.DoesNotContain(failingLicFactory.Sessions[0].Commands, c => c.Contains("process"));

        // Cancellation in `--licenses` must propagate.
        var cancelLicFactory = new FakeRasFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2170\n",
            "cluster" => $"cluster : {ClusterId}\n",
            "infobase" => string.Empty,
            "session" when args.Contains("--licenses") => throw new OperationCanceledException(),
            "session" => idleSession,
            _ => string.Empty
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => new RacServerSessionClient(cancelLicFactory).ReadAsync(profile, null));

        // Empty session list must skip both `--licenses` and `process list`.
        var emptyFactory = new FakeRasFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2170\n",
            "cluster" => $"cluster : {ClusterId}\n",
            _ => string.Empty
        });
        var emptySnap = await new RacServerSessionClient(emptyFactory).ReadAsync(profile, null);
        Assert.Empty(Assert.Single(emptySnap.Clusters).Sessions);
        Assert.DoesNotContain(emptyFactory.Sessions[0].Commands, c => c.Contains("--licenses"));
        Assert.DoesNotContain(emptyFactory.Sessions[0].Commands, c => c.Contains("process"));
    }

    [Fact]
    public async Task ServiceController_TerminateProcessRejectsNonOneCAndInvalidPid()
    {
        var controller = new WindowsOneCServiceController();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => controller.TerminateProcessAsync(0, "rphost.exe", null));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => controller.TerminateProcessAsync((uint)int.MaxValue + 1, "rphost.exe", null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TerminateProcessAsync((uint)Environment.ProcessId, "notepad.exe", null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TerminateProcessAsync((uint)Environment.ProcessId, "rphost.exe", null));
    }

    [Fact]
    public void ServiceController_ResolveChangeServiceConfigPasswordMatchesWin32Contract()
    {
        var baseReq = new OneCServiceRegistrationRequest
        {
            ServiceName = "svc",
            ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe",
            DataDirectory = @"C:\ProgramData\1C\srvinfo\1540"
        };

        // gMSA / managed accounts must receive NULL (Win32 ChangeServiceConfigW).
        Assert.Null(WindowsOneCServiceController.ResolveChangeServiceConfigPassword(
            baseReq with { Account = OneCServiceAccount.GroupManagedServiceAccount, UserName = @"CORP\svc$" }, "ignored"));
        Assert.Null(WindowsOneCServiceController.ResolveChangeServiceConfigPassword(
            baseReq with { Account = OneCServiceAccount.WindowsUser, UserName = @"CORP\svc$" }, "ignored"));

        // Built-in accounts expect empty string.
        Assert.Equal(string.Empty, WindowsOneCServiceController.ResolveChangeServiceConfigPassword(
            baseReq with { Account = OneCServiceAccount.NetworkService }, "ignored"));
        Assert.Equal(string.Empty, WindowsOneCServiceController.ResolveChangeServiceConfigPassword(
            baseReq with { Account = OneCServiceAccount.LocalSystem }, null));
        Assert.Equal(string.Empty, WindowsOneCServiceController.ResolveChangeServiceConfigPassword(
            baseReq with { Account = OneCServiceAccount.LocalService }, null));

        // Regular Windows user receives the provided password.
        Assert.Equal("pw!", WindowsOneCServiceController.ResolveChangeServiceConfigPassword(
            baseReq with { Account = OneCServiceAccount.WindowsUser, UserName = @"CORP\user" }, "pw!"));
    }

    [Fact]
    public void ServiceController_CollectConfiguredPortsIncludesDefaultsWhenOmitted()
    {
        var agent = new OneCServiceInfo
        {
            Name = "a",
            DisplayName = "a",
            Kind = OneCServiceKind.ServerAgent,
            State = "Running",
            Status = "OK"
        };
        var agentPorts = WindowsOneCServiceController.CollectConfiguredPorts(agent);
        Assert.Contains(1540, agentPorts);
        Assert.Contains(1541, agentPorts);
        Assert.Contains(1560, agentPorts);
        Assert.Contains(1591, agentPorts);

        var ras = new OneCServiceInfo
        {
            Name = "r",
            DisplayName = "r",
            Kind = OneCServiceKind.AdministrationServer,
            State = "Running",
            Status = "OK"
        };
        Assert.Contains(1545, WindowsOneCServiceController.CollectConfiguredPorts(ras));

        var dbg = new OneCServiceInfo
        {
            Name = "d",
            DisplayName = "d",
            Kind = OneCServiceKind.DebugServer,
            State = "Running",
            Status = "OK"
        };
        Assert.Contains(1550, WindowsOneCServiceController.CollectConfiguredPorts(dbg));
    }

    [Fact]
    public void Tcp6RowOwnerPid_MatchesWin32MibLayout()
    {
        Assert.Equal(56, Marshal.SizeOf<WindowsOneCProcessInventory.Tcp6RowOwnerPid>());
        Assert.Equal(20, (int)Marshal.OffsetOf<WindowsOneCProcessInventory.Tcp6RowOwnerPid>(nameof(WindowsOneCProcessInventory.Tcp6RowOwnerPid.LocalPort)));
        Assert.Equal(48, (int)Marshal.OffsetOf<WindowsOneCProcessInventory.Tcp6RowOwnerPid>(nameof(WindowsOneCProcessInventory.Tcp6RowOwnerPid.State)));
        Assert.Equal(52, (int)Marshal.OffsetOf<WindowsOneCProcessInventory.Tcp6RowOwnerPid>(nameof(WindowsOneCProcessInventory.Tcp6RowOwnerPid.OwningPid)));
    }

    [Fact]
    public async Task ServiceRegistrationPipe_RoundTripsUpdatePayload()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = ServiceRegistrationPipe.CreateServer(out var name);
        var update = new OneCServiceUpdateRequest
        {
            OriginalServiceName = "1C:Enterprise 8.3 Server Agent 1540 8.3.27.2170",
            DisplayName = "Custom Name",
            ExpectedCommandLine = "\"ragent.exe\"",
            Configuration = new OneCServiceRegistrationRequest
            {
                ServiceName = "1C:Enterprise 8.3 Server Agent 1540 8.3.27.2170",
                ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe",
                DataDirectory = @"C:\ProgramData\1C\srvinfo\1540"
            }
        };
        var receive = ServiceRegistrationPipe.ReceiveUpdateAsync(name, Environment.ProcessId, timeout.Token);
        await ServiceRegistrationPipe.SendUpdateAsync(server, Environment.ProcessId, update, "upd-secret", timeout.Token);
        var received = await receive;
        Assert.Equal("Custom Name", received.Request.DisplayName);
        Assert.Equal("upd-secret", received.Password);
    }

    [Fact]
    public async Task ElevatedController_BypassesWorkerWhenAlreadyElevated()
    {
        var fakeDirect = new RecordingServiceController();
        // Deliberately point at a missing path: bypassing must never spawn the worker.
        using var controller = new ElevatedWorkerOneCServiceController(
            @"C:\nonexistent\worker.exe",
            useElevation: true,
            allowDirectWhenElevated: true,
            isElevatedProvider: static () => true,
            directController: fakeDirect);

        Assert.True(controller.IsProcessElevated);
        Assert.False(((IElevatedSessionController)controller).WillPromptForElevation);
        await controller.StartAsync("svc1");
        await controller.StopAsync("svc2");
        await controller.TerminateProcessAsync(123, "rphost.exe", 999);
        Assert.Equal(["start:svc1", "stop:svc2", "kill:123:rphost.exe"], fakeDirect.Calls);
    }

    [Fact]
    public async Task ElevatedController_SessionWorkerHandlesMultipleCallsAndShutsDownCleanly()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"Worker not found at {workerPath}");

        using var controller = new ElevatedWorkerOneCServiceController(
            workerPath,
            useElevation: false,
            registrationPipeTimeout: TimeSpan.FromSeconds(10),
            operationTimeout: TimeSpan.FromSeconds(15));

        await controller.StartSessionAsync();
        Assert.True(controller.IsSessionActive);

        // Two consecutive calls over the same persistent session; both fail safely on non-1C service names.
        var err1 = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync("CDPUserSvc_1c2a3b"));
        Assert.Contains("CDPUserSvc_1c2a3b", err1.Message);
        Assert.True(controller.IsSessionActive);

        var err2 = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync("Spooler"));
        Assert.Contains("Spooler", err2.Message);
        Assert.True(controller.IsSessionActive);

        await controller.StopSessionAsync();
        Assert.False(controller.IsSessionActive);
    }

    [Fact]
    public async Task ElevatedController_DisposeUnderNonPumpingSyncContextDoesNotDeadlock()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"Worker not found at {workerPath}");

        var controller = new ElevatedWorkerOneCServiceController(
            workerPath,
            useElevation: false,
            registrationPipeTimeout: TimeSpan.FromSeconds(10),
            operationTimeout: TimeSpan.FromSeconds(15));
        await controller.StartSessionAsync();
        Assert.True(controller.IsSessionActive);

        // Simulate a blocked UI thread whose SynchronizationContext cannot pump during synchronous Dispose().
        var disposeTask = Task.Run(() =>
        {
            var previous = SynchronizationContext.Current;
            var blocking = new BlockingSyncContext();
            SynchronizationContext.SetSynchronizationContext(blocking);
            try { controller.Dispose(); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        });

        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(controller.IsSessionActive);
    }

    [Fact]
    public async Task ElevatedController_CallerCancellationResetsSessionToAvoidDesync()
    {
        var workerPath = FindBuiltWorkerPath();
        Assert.True(File.Exists(workerPath), $"Worker not found at {workerPath}");

        using var controller = new ElevatedWorkerOneCServiceController(
            workerPath,
            useElevation: false,
            registrationPipeTimeout: TimeSpan.FromSeconds(10),
            operationTimeout: TimeSpan.FromSeconds(15));
        await controller.StartSessionAsync();
        Assert.True(controller.IsSessionActive);

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(10);
        try
        {
            await controller.StartAsync("Spooler", cts.Token);
        }
        catch (OperationCanceledException)
        {
            Assert.False(controller.IsSessionActive);
            return;
        }
        catch (InvalidOperationException)
        {
            // Worker completed the fast rejection before the 10 ms cancellation fired; test explicitly with pre-canceled token.
        }

        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.StartAsync("Spooler", preCanceled.Token));
        await controller.StopSessionAsync();
    }

    [Fact]
    public async Task ServiceController_UpdateRejectsChangingServiceKind()
    {
        var existing = new OneCServiceInfo
        {
            Name = "agent-1540",
            DisplayName = "agent-1540",
            Kind = OneCServiceKind.ServerAgent,
            ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe",
            RawCommandLine = "\"C:\\Program Files\\1cv8\\8.3.27.2170\\bin\\ragent.exe\" /srvc /agent",
            State = "Stopped",
            Status = "OK"
        };
        var controller = new WindowsOneCServiceController(
            new StubServiceInventory([existing]),
            new StubProcessInventory());

        var update = new OneCServiceUpdateRequest
        {
            OriginalServiceName = "agent-1540",
            DisplayName = "agent-1540",
            ExpectedCommandLine = existing.RawCommandLine,
            Configuration = new OneCServiceRegistrationRequest
            {
                ServiceKind = OneCServiceKind.AdministrationServer,
                ServiceName = "agent-1540",
                ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ras.exe",
                RasPort = 1545
            }
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.UpdateAsync(update));
        Assert.Contains("тип", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindBuiltWorkerPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = directory.Parent?.Name ?? "Debug";
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AdminConsoleFor1C.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "src", "AdminConsoleFor1C.ElevatedWorker", "bin", configuration, "net10.0", "AdminConsoleFor1C.ElevatedWorker.exe");
    }

    private sealed class FakeRasFactory(Func<IReadOnlyList<string>, string> response) : IOneCRasSessionFactory
    {
        public List<FakeRasSession> Sessions { get; } = [];
        public Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken token)
        {
            var session = new FakeRasSession(response);
            Sessions.Add(session);
            return Task.FromResult<IOneCRasSession>(session);
        }
    }

    private sealed class FakeRasSession(Func<IReadOnlyList<string>, string> response) : IOneCRasSession
    {
        public List<IReadOnlyList<string>> Commands { get; } = [];
        public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken token)
        {
            Commands.Add(arguments);
            return Task.FromResult(response(arguments));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingServiceController : IOneCServiceController
    {
        public List<string> Calls { get; } = [];
        public Task RegisterAsync(OneCServiceRegistrationRequest request, string? password = null, CancellationToken cancellationToken = default) { Calls.Add("register:" + request.ServiceName); return Task.CompletedTask; }
        public Task StartAsync(string serviceName, CancellationToken cancellationToken = default) { Calls.Add("start:" + serviceName); return Task.CompletedTask; }
        public Task StopAsync(string serviceName, CancellationToken cancellationToken = default) { Calls.Add("stop:" + serviceName); return Task.CompletedTask; }
        public Task RestartAsync(string serviceName, CancellationToken cancellationToken = default) { Calls.Add("restart:" + serviceName); return Task.CompletedTask; }
        public Task DeleteAsync(OneCServiceDeletionRequest request, CancellationToken cancellationToken = default) { Calls.Add("delete:" + request.ServiceName); return Task.CompletedTask; }
        public Task TerminateProcessAsync(uint processId, string expectedProcessName, long? expectedStartTimeUtcTicks, CancellationToken cancellationToken = default) { Calls.Add($"kill:{processId}:{expectedProcessName}"); return Task.CompletedTask; }
    }

    private sealed class BlockingSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // Deliberately drop callbacks to mimic a blocked UI thread waiting on Dispose().
        }
    }

    private sealed class StubServiceInventory(IReadOnlyList<OneCServiceInfo> services) : IOneCServiceInventory
    {
        public Task<IReadOnlyList<OneCServiceInfo>> GetServicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(services);
    }

    private sealed class StubProcessInventory : IOneCProcessInventory
    {
        public Task<IReadOnlyList<OneCProcessInfo>> GetProcessesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OneCProcessInfo>>([]);
    }
}
