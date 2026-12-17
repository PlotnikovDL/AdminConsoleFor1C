using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Core.Tests.Services;

public sealed class Step2FeaturesTests
{
    private static OneCServiceInfo MakeService(
        string name,
        int? agentPort = 1540,
        string state = "Stopped",
        string? dataDir = null,
        OneCServiceKind kind = OneCServiceKind.ServerAgent,
        int? rasPort = null,
        string version = "8.3.27.2170") => new()
    {
        Name = name,
        DisplayName = name,
        Kind = kind,
        State = state,
        Status = "OK",
        AgentPort = kind == OneCServiceKind.ServerAgent ? agentPort : null,
        RegPort = kind == OneCServiceKind.ServerAgent && agentPort is not null ? agentPort + 1 : null,
        PortRange = kind == OneCServiceKind.ServerAgent && agentPort is not null ? $"{agentPort + 20}:{agentPort + 51}" : null,
        AdministrationServerPort = rasPort,
        DataDirectory = dataDir,
        Version = version
    };

    private static OneCServiceRegistrationRequest BaseAgentRequest(int port = 2540) => new()
    {
        ServiceName = $"1C:Enterprise 8.3 Server Agent {port} 8.3.27.2342",
        ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2342\bin\ragent.exe",
        DataDirectory = $@"C:\ProgramData\1C\srvinfo\{port}",
        AgentPort = port,
        ClusterPort = port + 1,
        ProcessPortStart = port + 20,
        ProcessPortEnd = port + 51
    };

    [Fact]
    public void ServiceRegistration_AllowsStoppedServiceReuseOnlyWithExplicitFlags()
    {
        var stopped = MakeService("old-agent", 2540, "Stopped", @"C:\ProgramData\1C\srvinfo\2540");
        var running = MakeService("live-agent", 2540, "Running", @"C:\ProgramData\1C\srvinfo\2540");

        var strict = BaseAgentRequest(2540);
        Assert.Equal(2, strict.Validate([stopped]).Count);
        Assert.Equal(2, strict.GetStoppedServiceConflicts([stopped]).Count);
        Assert.Empty(strict.GetStoppedServiceConflicts([running]));

        var withReuse = strict with { AllowExistingDataDirectory = true, AllowStoppedServicePortConflict = true };
        Assert.Empty(withReuse.Validate([stopped]));
        Assert.Equal(2, withReuse.Validate([running]).Count);
    }

    [Theory]
    [InlineData(@"CORP\svc_1c$", true)]
    [InlineData(@"DOMAIN\a$", true)]
    [InlineData(@".\svc_1c$", false)]
    [InlineData(@"CORP\svc_1c", false)]
    [InlineData(@"svc_1c$", false)]
    [InlineData(@"CORP\$", false)]
    [InlineData(@"CORP\a$b$", false)]
    [InlineData(@"svc$@corp.local", false)]
    public void ServiceRegistration_ValidatesGmsaAccountFormat(string account, bool expectedValid)
    {
        var request = BaseAgentRequest() with
        {
            Account = OneCServiceAccount.GroupManagedServiceAccount,
            UserName = account
        };
        Assert.True(request.IsGroupManagedServiceAccount);
        Assert.False(request.RequiresPassword);
        var errors = request.Validate();
        Assert.Equal(expectedValid, errors.Count == 0);
    }

    [Fact]
    public void ServiceRegistration_DetectsGmsaWhenEnteredUnderWindowsUser()
    {
        var request = BaseAgentRequest() with
        {
            Account = OneCServiceAccount.WindowsUser,
            UserName = @"CORP\1c-agent$"
        };
        Assert.True(request.IsGroupManagedServiceAccount);
        Assert.False(request.RequiresPassword);
        Assert.Empty(request.Validate());
    }

    [Fact]
    public void ServiceRegistration_BuildsRasCommandLineAndChecksOnlyRasPort()
    {
        var ras = new OneCServiceRegistrationRequest
        {
            ServiceKind = OneCServiceKind.AdministrationServer,
            ServiceName = OneCServiceNaming.BuildAdministrationServerName("8.3.27.2170", 1545),
            ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ras.exe",
            RasPort = 1545,
            RasAgentHost = "localhost",
            RasAgentPort = 1540
        };
        Assert.Equal("1C:Enterprise 8.3 Remote Server 1545 8.3.27.2170", ras.ServiceName);
        Assert.Empty(ras.Validate());
        Assert.Equal(
            "\"C:\\Program Files\\1cv8\\8.3.27.2170\\bin\\ras.exe\" cluster --service --port=1545 localhost:1540",
            ras.BuildCommandLine());
        Assert.True(ras.UsesPort(1545));
        Assert.False(ras.UsesPort(1540));

        // Agent on 1540/1541/1560:1591 must NOT conflict with RAS on 1545.
        var agent1540 = MakeService("agent-1540", 1540, "Running");
        Assert.Empty(ras.Validate([agent1540]));

        // Another RAS on 1545 MUST conflict.
        var existingRas = MakeService("ras-1545", null, "Running", kind: OneCServiceKind.AdministrationServer, rasPort: 1545);
        Assert.NotEmpty(ras.Validate([existingRas]));

        // IPv6 host brackets.
        var ipv6Ras = ras with { RasAgentHost = "::1", RasAgentPort = 2540 };
        Assert.EndsWith("[::1]:2540", ipv6Ras.BuildCommandLine());
    }

    [Fact]
    public void ServiceUpdateRequest_IgnoresSelfAndRejectsConflictsWithOthers()
    {
        var self = MakeService("agent-1540", 1540, "Running", @"C:\ProgramData\1C\srvinfo\1540");
        var other = MakeService("agent-2540", 2540, "Running", @"C:\ProgramData\1C\srvinfo\2540");

        var config = BaseAgentRequest(1540) with { ServiceName = "agent-1540" };
        var update = new OneCServiceUpdateRequest
        {
            OriginalServiceName = "agent-1540",
            DisplayName = "agent-1540",
            Configuration = config,
            ExpectedCommandLine = "\"ragent.exe\"",
            ChangeAccount = false
        };
        Assert.Empty(update.Validate([self, other]));

        var colliding = update with { Configuration = config with { AgentPort = 2540, ClusterPort = 2541 } };
        Assert.NotEmpty(colliding.Validate([self, other]));

        var renamedToOther = update with { DisplayName = "agent-2540" };
        Assert.NotEmpty(renamedToOther.Validate([self, other]));
    }

    [Fact]
    public void ServiceOrdering_PlacesPort1540FirstThenAscendingPort()
    {
        var services = new[]
        {
            MakeService("ras-1545", null, kind: OneCServiceKind.AdministrationServer, rasPort: 1545),
            MakeService("agent-5540", 5540, version: "8.3.27.1688"),
            MakeService("agent-2540", 2540, version: "8.5.1.1343"),
            MakeService("agent-540", 540, version: "8.3.27.9999"),
            MakeService("agent-1540", 1540, version: "8.3.27.2170")
        };

        var ordered = OneCServiceOrdering.OrderForDisplay(services).Select(static s => s.Name).ToArray();
        Assert.Equal(["agent-1540", "agent-540", "agent-2540", "agent-5540", "ras-1545"], ordered);
    }

    [Theory]
    [InlineData("cluster --service --port=1545 localhost:1540", "localhost", 1540)]
    [InlineData("cluster --service -p 2545 10.0.0.5:2540", "10.0.0.5", 2540)]
    [InlineData("cluster --service --port 1545 [::1]:3540", "::1", 3540)]
    [InlineData("cluster --service --port=1545 srv01", "srv01", 1540)]
    public void CommandLineParser_ParsesRasTargetAgentAddress(string args, string expectedHost, int expectedPort)
    {
        var address = OneCServiceCommandLineParser.GetRasTargetAgentAddress(args);
        Assert.NotNull(address);
        var (host, port) = OneCServiceCommandLineParser.ParseHostPort(address);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Fact]
    public void ProcessInfo_RecognizesCrserverAndIbsrv()
    {
        Assert.Equal(OneCProcessKind.RepositoryServer, OneCProcessInfo.GetKindByExecutableName("crserver.exe"));
        Assert.Equal(OneCProcessKind.StandaloneServer, OneCProcessInfo.GetKindByExecutableName("IBSRV.EXE"));
        Assert.True(OneCProcessInfo.IsKnownOneCProcessName("crserver.exe"));
        Assert.True(OneCProcessInfo.IsKnownOneCProcessName("ibsrv.exe"));
        Assert.False(OneCProcessInfo.IsKnownOneCProcessName("notepad.exe"));

        var cr = new OneCProcessInfo { Name = "crserver.exe", Kind = OneCProcessKind.RepositoryServer, ProcessId = 10, RepositoryPort = 1542 };
        Assert.Equal("Сервер хранилища", cr.KindDisplayName);
        Assert.Equal("Хранилище: 1542", cr.RoleText);

        var ib = new OneCProcessInfo { Name = "ibsrv.exe", Kind = OneCProcessKind.StandaloneServer, ProcessId = 11, StandalonePort = 8314 };
        Assert.Equal("Автономный сервер", ib.KindDisplayName);
        Assert.Equal("Автономный: 8314", ib.RoleText);
    }

    [Fact]
    public void SessionInfo_ParsesDiagnosticsSeparateLicenseBlockAndAppNames()
    {
        const string output = """
            session          : 22222222-2222-2222-2222-222222222222
            session-id       : 42
            infobase         : 33333333-3333-3333-3333-333333333333
            user-name        : "Иванов"
            host             : WS-01
            app-id           : Designer
            started-at       : 2026-12-17T10:15:30
            last-active-at   : 2026-12-17T10:20:45
            hibernate        : yes
            blocked-by-dbms  : 7
            blocked-by-ls    : 0
            duration-current : 1250
            cpu-time-current : 320
            memory-current   : 104857600
            bytes-all        : 2097152
            client-ip        : 10.1.2.3
            process          : 44444444-4444-4444-4444-444444444444

            license-type       : soft
            issued-by-server   : yes
            net                : yes
            short-presentation : "Серверная, 10 польз."
            """;

        var session = Assert.Single(OneCSessionInfo.ParseSessions(output));
        Assert.Equal("42", session.SessionId);
        Assert.Equal(true, session.Hibernate);
        Assert.Equal(7, session.BlockedByDbms);
        Assert.Equal(0, session.BlockedByLs);
        Assert.Equal(1250, session.DurationCurrent);
        Assert.Equal(320, session.CpuTimeCurrent);
        Assert.Equal(104857600, session.MemoryCurrent);
        Assert.Equal(2097152, session.BytesAll);
        Assert.Equal("10.1.2.3", session.ClientIp);
        Assert.Equal("44444444-4444-4444-4444-444444444444", session.ProcessUuid);
        Assert.Equal("soft", session.LicenseType);
        Assert.Equal(true, session.LicenseIssuedByServer);
        Assert.Equal("Серверная, 10 польз.", session.LicenseShortPresentation);
        Assert.Equal("Designer", session.Application); // raw preserved for OneCSessionTarget.Matches
        Assert.Equal("Конфигуратор", session.ApplicationDisplayName);

        Assert.Equal("Тонкий клиент", OneCSessionInfo.FormatApplicationName("1CV8C"));
        Assert.Equal("Толстый клиент", OneCSessionInfo.FormatApplicationName("1CV8"));
        Assert.Equal("Веб-клиент", OneCSessionInfo.FormatApplicationName("WebClient"));
        Assert.Equal("Фоновое задание", OneCSessionInfo.FormatApplicationName("BackgroundJob"));
        Assert.Equal("Консоль кластера", OneCSessionInfo.FormatApplicationName("SrvrConsole"));
        Assert.Equal("CustomApp", OneCSessionInfo.FormatApplicationName("CustomApp"));
    }

    [Fact]
    public void InfobaseOperations_ParsesLockFieldsAndValidatesOptions()
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["infobase"] = "33333333-3333-3333-3333-333333333333",
            ["name"] = "Trade",
            ["dbms"] = "PostgreSQL",
            ["db-server"] = "pg01",
            ["db-name"] = "trade_db",
            ["db-user"] = "postgres",
            ["date-offset"] = "2000",
            ["security-level"] = "2",
            ["license-distribution"] = "deny",
            ["sessions-deny"] = "on",
            ["scheduled-jobs-deny"] = "on",
            ["denied-from"] = "2026-12-17T22:00:00",
            ["denied-to"] = "2026-12-17T23:00:00",
            ["denied-message"] = "\"Обновление\"",
            ["permission-code"] = "upd123"
        };
        var info = OneCInfobaseSummaryInfo.FromProperties(props);
        Assert.True(info.HasDetailedInfo);
        Assert.Equal("PostgreSQL", info.DbmsText);
        Assert.Equal("2000", info.DateOffsetText);
        Assert.Equal("постоянно", info.SecurityLevelText);
        Assert.Equal("запрещены", info.LicenseDistributionText);
        Assert.Equal("upd123", info.PermissionCodeText);
        Assert.Equal("Обновление", info.DeniedMessageText);
        Assert.Contains("-", info.DeniedPeriodText);

        var creds = new OneCInfobaseCredentials("Admin", "super-secret-ib");
        Assert.DoesNotContain("super-secret-ib", creds.ToString());

        Assert.Throws<ArgumentException>(() => new OneCInfobaseDropOptions(DropDatabase: true, ClearDatabase: true).Validate());
        new OneCInfobaseDropOptions().Validate();
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions().Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DeniedFrom = "not-a-date" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions
        {
            DeniedFrom = "2026-12-17T23:00:00",
            DeniedTo = "2026-12-17T22:00:00"
        }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DeniedMessage = "line1\nline2" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { Description = "bad\0desc" }.Validate());

        Assert.Equal("2026-12-17T20:30:00", OneCInfobaseUpdateOptions.FormatOptionalDateTimeForRac("2026-12-17 20:30", "from"));
        Assert.Equal(string.Empty, OneCInfobaseUpdateOptions.FormatOptionalDateTimeForRac("0001-01-01T00:00:00", "from"));
        Assert.Equal(string.Empty, OneCInfobaseUpdateOptions.FormatOptionalDateTimeForRac("   ", "from"));

        var emptyDateInfo = OneCInfobaseSummaryInfo.FromProperties(new Dictionary<string, string>
        {
            ["infobase"] = "33333333-3333-3333-3333-333333333333",
            ["denied-from"] = "0001-01-01T00:00:00",
            ["denied-message"] = "\"\""
        });
        Assert.Null(emptyDateInfo.DeniedFromInput);
        Assert.Null(emptyDateInfo.DeniedMessage);
    }

    [Fact]
    public void ServiceRegistration_NormalizesBracketedIpv6AndRejectsInvalidBrackets()
    {
        var ras = new OneCServiceRegistrationRequest
        {
            ServiceKind = OneCServiceKind.AdministrationServer,
            ServiceName = OneCServiceNaming.BuildAdministrationServerName("8.3.27.2170", 1545),
            ExecutablePath = @"C:\Program Files\1cv8\8.3.27.2170\bin\ras.exe",
            RasPort = 1545,
            RasAgentHost = "[::1]",
            RasAgentPort = 2540
        };
        Assert.Empty(ras.Validate());
        Assert.EndsWith("[::1]:2540", ras.BuildCommandLine());
        Assert.DoesNotContain("[[", ras.BuildCommandLine());

        Assert.NotEmpty((ras with { RasAgentHost = "[localhost]" }).Validate());
        Assert.NotEmpty((ras with { RasAgentHost = "[[::1]]" }).Validate());
        Assert.NotEmpty((ras with { RasAgentHost = "[::1" }).Validate());
    }

    [Fact]
    public void SessionInfo_TreatsQuotedEmptyStringAsNullAndMergesFullNameBlock()
    {
        const string output = """
            session            : 22222222-2222-2222-2222-222222222222
            user-name          : "Admin"
            short-presentation : ""
            client-license     : "HASP4 ORGL8"

            full-name          : "1C:Enterprise 8.3 (x86-64)"
            """;
        var session = Assert.Single(OneCSessionInfo.ParseSessions(output));
        Assert.Equal("HASP4 ORGL8", session.LicenseShortPresentation);
        Assert.Equal("1C:Enterprise 8.3 (x86-64)", session.LicenseFullPresentation);
    }
}
