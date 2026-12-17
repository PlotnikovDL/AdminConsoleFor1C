using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Core.Tests.Administration;

public sealed class ClusterAndLicenseModelsTests
{
    private const string ClusterGuid = "11111111-1111-1111-1111-111111111111";
    private const string ServerGuid = "22222222-2222-2222-2222-222222222222";
    private const string ManagerGuid = "33333333-3333-3333-3333-333333333333";
    private const string ProcessGuid = "44444444-4444-4444-4444-444444444444";
    private const string ProcessGuid2 = "55555555-5555-5555-5555-555555555555";
    private const string SessionGuid = "66666666-6666-6666-6666-666666666666";
    private const string SessionGuid2 = "77777777-7777-7777-7777-777777777777";
    private const string InfobaseGuid = "88888888-8888-8888-8888-888888888888";

    [Fact]
    public void ClusterInfoParsesAllRacFieldsAndUnescapesDoubledQuotes()
    {
        var output = $$""""
            cluster                                   : {{ClusterGuid}}
            host                                      : srv-app-01
            port                                      : 1541
            name                                      : "Кластер ""Тест"""
            expiration-timeout                        : 60
            lifetime-limit                            : 86400
            max-memory-size                           : 4194304
            max-memory-time-limit                     : 300
            security-level                            : 0
            session-fault-tolerance-level             : 1
            load-balancing-mode                       : performance
            errors-count-threshold                    : 5
            kill-problem-processes                    : 1
            kill-by-memory-with-dump                  : 0
            allow-access-right-audit-events-recording : 1
            ping-period                               : 1000
            ping-timeout                              : 5000
            restart-schedule                          :
            """";

        var obj = Assert.Single(OneCRacOutputParser.ParseObjects(output));
        var cluster = OneCClusterInfo.FromProperties(obj);

        Assert.Equal(ClusterGuid, cluster.Uuid);
        Assert.Equal("srv-app-01", cluster.Host);
        Assert.Equal(1541, cluster.Port);
        Assert.Equal("Кластер \"Тест\"", cluster.Name);
        Assert.Equal(60, cluster.ExpirationTimeout);
        Assert.Equal(86400, cluster.LifetimeLimit);
        Assert.Equal(4194304, cluster.MaxMemorySizeKb);
        Assert.Equal(300, cluster.MaxMemoryTimeLimit);
        Assert.Equal("0", cluster.SecurityLevelText);
        Assert.Equal("performance", cluster.LoadBalancingModeText);
        Assert.Equal(1, cluster.SessionFaultToleranceLevel);
        Assert.Equal(5, cluster.ErrorsCountThreshold);
        Assert.True(cluster.KillProblemProcesses);
        Assert.False(cluster.KillByMemoryWithDump);
        Assert.True(cluster.AllowAccessRightAuditEventsRecording);
        Assert.Equal(1000, cluster.PingPeriodMs);
        Assert.Equal(5000, cluster.PingTimeoutMs);
        Assert.Null(cluster.RestartSchedule);
    }

    [Fact]
    public void ClusterServerInfoParsesValidBlocksAndSkipsInvalidGuids()
    {
        var output = $$"""
            server                                    : not-a-guid
            name                                      : "Invalid"

            server                                    : {{ServerGuid}}
            agent-host                                : srv-app-01
            agent-port                                : 1540
            port-range                                : 1560:1591
            name                                      : "Центральный сервер"
            using                                     : main
            dedicate-managers                         : none
            infobases-limit                           : 8
            memory-limit                              : 2097152
            connections-limit                         : 256
            safe-working-processes-memory-limit       : 8589934592
            safe-call-memory-limit                    : 1073741824
            cluster-port                              : 1541
            critical-total-memory                     : 17179869184
            temporary-allowed-total-memory            : 12884901888
            temporary-allowed-total-memory-time-limit : 300
            service-principal-name                    :
            restart-schedule                          :
            """;

        var servers = OneCClusterServerInfo.ParseList(output);
        var server = Assert.Single(servers);

        Assert.Equal(ServerGuid, server.Uuid);
        Assert.Equal("srv-app-01:1540", server.AgentAddressText);
        Assert.Equal(1541, server.ClusterPort);
        Assert.Equal("1560:1591", server.PortRange);
        Assert.Equal("main", server.Using);
        Assert.Equal("none", server.DedicateManagers);
        Assert.Equal(8, server.InfobasesLimit);
        Assert.Equal(256, server.ConnectionsLimit);
        Assert.Equal(2097152, server.MemoryLimitKb);
        Assert.Equal(8589934592L, server.SafeWorkingProcessesMemoryLimitBytes);
        Assert.Equal(1073741824L, server.SafeCallMemoryLimitBytes);
        Assert.Equal(17179869184L, server.CriticalTotalMemoryBytes);
        Assert.Equal(12884901888L, server.TemporaryAllowedTotalMemoryBytes);
        Assert.Equal(300, server.TemporaryAllowedTotalMemoryTimeLimitSec);
        Assert.Null(server.ServicePrincipalName);
    }

    [Fact]
    public void ClusterManagerInfoParsesFieldsAndTreatsZeroPidAsNull()
    {
        var output = $$"""
            manager : {{ManagerGuid}}
            pid     : 12345
            using   : main
            host    : srv-app-01
            port    : 1541
            descr   : "Главный менеджер кластера"

            manager : 99999999-9999-9999-9999-999999999999
            pid     : 0
            using   : normal
            host    : srv-app-02
            port    : 1560
            descr   : ""
            """;

        var managers = OneCClusterManagerInfo.ParseList(output);
        Assert.Equal(2, managers.Count);
        Assert.Equal(12345, managers[0].Pid);
        Assert.Equal("srv-app-01:1541", managers[0].AddressText);
        Assert.Equal("Главный менеджер кластера", managers[0].Description);
        Assert.Null(managers[1].Pid);
        Assert.Null(managers[1].Description);
    }

    [Fact]
    public void WorkingProcessInfoHandles1CPerformanceTypoAndCorrectedSpelling()
    {
        var output = $$"""
            process              : {{ProcessGuid}}
            host                 : srv-app-01
            port                 : 1560
            pid                  : 41652
            turned-on            : yes
            running              : yes
            started-at           : 2026-12-17T10:27:16
            use                  : used
            available-perfomance : 454
            capacity             : 1000
            connections          : 9
            memory-size          : 5132728
            memory-excess-time   : 12
            selection-size       : 17745
            avg-call-time        : 0.276
            avg-db-call-time     : 0.031
            avg-lock-call-time   : 0.003
            avg-server-call-time : 0.242
            avg-threads          : 0.142
            reserve              : no

            process               : {{ProcessGuid2}}
            host                  : srv-app-01
            port                  : 1561
            pid                   : 41653
            turned-on             : no
            running               : no
            use                   : unused
            available-performance : 812
            capacity              : 1000
            connections           : 0
            memory-size           : 1024
            reserve               : yes
            """;

        var processes = OneCWorkingProcessInfo.ParseList(output);
        Assert.Equal(2, processes.Count);

        var first = processes[0];
        Assert.Equal(454, first.AvailablePerformance);
        Assert.Equal(5132728, first.MemorySizeKb);
        Assert.Equal(0.276, first.AvgCallTimeSec);
        Assert.Equal(0.142, first.AvgThreads);
        Assert.True(first.TurnedOn);
        Assert.True(first.Running);
        Assert.False(first.Reserve);

        var second = processes[1];
        Assert.Equal(812, second.AvailablePerformance);
        Assert.False(second.TurnedOn);
        Assert.False(second.Running);
        Assert.True(second.Reserve);
    }

    [Fact]
    public void ParseProcessLicensesHandlesCurrentLegacyAndContinuationFormats()
    {
        var output = $$"""
            process            : {{ProcessGuid}}
            host               : srv-app-01
            port               : 1560
            pid                : 34000
            full-name          : "file://C:/ProgramData/1C/licenses/demo-0001.lic"
            series             : "DEMO-0001"
            issued-by-server   : yes
            license-type       : soft
            net                : no
            max-users-all      : 4
            max-users-cur      : 4
            rmngr-address      : "srv-app-01"
            rmngr-port         : 1560
            rmngr-pid          : 34000
            short-presentation : "Серверная, программная"
            full-presentation  : "Серверная, программная, локальная, demo-0001.lic"

            series             : "DEMO-0002"
            license-type       : HASP
            issued-by-server   : yes
            net                : yes
            short-presentation : "Ключ HASP"

            process            : 00000000-0000-0000-0000-000000000000
            short-presentation : "Должен быть пропущен"

            series             : "ORPHAN-AFTER-EMPTY"
            license-type       : soft

            process            : {{ProcessGuid2}}
            pid                : 35000
            server             : srv-app-02
            port               : 1561

            process            : {{ProcessGuid2}}
            pid                : 35001
            server             : srv-app-02
            port               : 1562
            license            : "Legacy server license"
            license-file       : "C:\licenses\legacy.lic"
            """;

        var items = OneCOccupiedLicenseInfo.ParseProcessLicenses(output);
        Assert.Equal(3, items.Count);

        Assert.Equal(OneCLicenseOwnerKind.Process, items[0].OwnerKind);
        Assert.Equal(OneCLicenseKind.Soft, items[0].LicenseKind);
        Assert.Equal("file://C:/ProgramData/1C/licenses/demo-0001.lic", items[0].LicenseFile);
        Assert.Equal("DEMO-0001", items[0].Series);
        Assert.Equal(1560, items[0].RmngrPort);
        Assert.True(items[0].IssuedByServer);
        Assert.False(items[0].Net);

        // Continuation inherits process owner fields.
        Assert.Equal(ProcessGuid, items[1].ProcessUuid);
        Assert.Equal(34000, items[1].Pid);
        Assert.Equal("srv-app-01", items[1].ProcessHost);
        Assert.Equal(OneCLicenseKind.Hasp, items[1].LicenseKind);
        Assert.True(items[1].Net);

        // Legacy server/license/license-file infers Soft from .lic.
        Assert.Equal("srv-app-02", items[2].ProcessHost);
        Assert.Equal("Legacy server license", items[2].License);
        Assert.Equal(OneCLicenseKind.Soft, items[2].LicenseKind);
    }

    [Fact]
    public void ParseAndEnrichSessionLicensesHandlesZeroRmngrPortAndOrphanSessions()
    {
        var output = $$"""
            session            : {{SessionGuid}}
            user-name          : demo-user
            host               : ws-01
            app-id             : 1CV8C
            full-name          : "file://C:/ProgramData/1C/licenses/demo-client.lic"
            series             : "CLI-0001"
            issued-by-server   : no
            license-type       : soft
            net                : no
            max-users-all      : 4
            max-users-cur      : 4
            rmngr-address      :
            rmngr-port         : 0
            rmngr-pid          : 67716
            short-presentation : "Клиентская, программная"
            full-presentation  : "Клиентская, программная, локальная"

            session            : {{SessionGuid2}}
            user-name          : orphan-user
            host               : ws-02
            app-id             : Designer
            license-type       : HASP
            issued-by-server   : yes
            net                : yes
            short-presentation : "Сетевой HASP"
            """;

        var parsed = OneCOccupiedLicenseInfo.ParseSessionLicenses(output);
        Assert.Equal(2, parsed.Count);
        Assert.Null(parsed[0].RmngrPort);
        Assert.Null(parsed[0].RmngrAddress);
        Assert.Equal(67716, parsed[0].RmngrPid);

        var sessions = new[]
        {
            new OneCSessionInfo
            {
                Uuid = SessionGuid.ToUpperInvariant(),
                SessionId = "17",
                InfobaseUuid = InfobaseGuid,
                UserName = "demo-user",
                Host = "ws-01",
                Application = "1CV8C",
                ClientIp = "198.51.100.10"
            }
        };
        var infobases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [InfobaseGuid] = "DemoTrade"
        };

        var enriched = OneCOccupiedLicenseInfo.EnrichSessionLicenses(parsed, sessions, infobases);
        Assert.Equal("17", enriched[0].SessionId);
        Assert.Equal(InfobaseGuid, enriched[0].InfobaseUuid);
        Assert.Equal("DemoTrade", enriched[0].InfobaseName);
        Assert.Equal("198.51.100.10", enriched[0].ClientIp);

        Assert.Null(enriched[1].InfobaseName);
        Assert.Equal("orphan-user", enriched[1].UserName);
    }

    [Fact]
    public void LicenseSummaryAndFiltersCountAndMatchAccurately()
    {
        var items = new[]
        {
            new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, LicenseType = "soft", IssuedByServer = true },
            new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, LicenseType = "HASP", IssuedByServer = false },
            new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Process, LicenseType = "soft", IssuedByServer = true },
            new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Process, LicenseType = "custom", IssuedByServer = null }
        };

        var summary = OneCLicenseSummary.Compute(items);
        Assert.Equal(4, summary.TotalCount);
        Assert.Equal(2, summary.ClientCount);
        Assert.Equal(2, summary.ServerCount);
        Assert.Equal(2, summary.SoftCount);
        Assert.Equal(1, summary.HaspCount);
        Assert.Equal(2, summary.IssuedByServerCount);

        Assert.True(items[0].MatchesCategory(OneCLicenseCategoryFilter.Client));
        Assert.False(items[0].MatchesCategory(OneCLicenseCategoryFilter.Server));
        Assert.True(items[1].MatchesType(OneCLicenseTypeFilter.Hasp));
        Assert.False(items[1].MatchesType(OneCLicenseTypeFilter.Soft));
        Assert.False(items[3].MatchesType(OneCLicenseTypeFilter.Soft));
        Assert.False(items[3].MatchesType(OneCLicenseTypeFilter.Hasp));
        Assert.True(items[3].MatchesType(OneCLicenseTypeFilter.All));
    }

    [Fact]
    public void TopologyModelsRejectEmptyGuidsAndTreatNonPositivePortsAsNull()
    {
        const string empty = "00000000-0000-0000-0000-000000000000";

        var servers = OneCClusterServerInfo.ParseList($"""
            server : {empty}
            name : "Zero"

            server : {ServerGuid}
            agent-host : srv-01
            agent-port : 0
            cluster-port : -1
            """);
        var server = Assert.Single(servers);
        Assert.Null(server.AgentPort);
        Assert.Null(server.ClusterPort);
        Assert.Equal("-", server.AgentAddressText);

        var managers = OneCClusterManagerInfo.ParseList($"""
            manager : {empty}
            host : srv-01
            port : 1541

            manager : {ManagerGuid}
            host : srv-01
            port : 0
            """);
        var manager = Assert.Single(managers);
        Assert.Null(manager.Port);
        Assert.Equal("-", manager.AddressText);

        var processes = OneCWorkingProcessInfo.ParseList($"""
            process : {empty}
            host : srv-01
            port : 1560

            process : {ProcessGuid}
            host : srv-01
            port : 0
            """);
        var process = Assert.Single(processes);
        Assert.Null(process.Port);
        Assert.Equal("-", process.AddressText);

        var clusterObj = Assert.Single(OneCRacOutputParser.ParseObjects($"cluster : {ClusterGuid}\nhost : srv-01\nport : 0"));
        Assert.Null(OneCClusterInfo.FromProperties(clusterObj).Port);
    }

    [Fact]
    public void ParseLicensesPreservesOwnerMetadataWhenSameOwnerGuidRepeats()
    {
        var output = $$"""
            process            : {{ProcessGuid}}
            host               : srv-app-01
            port               : 1560
            pid                : 1234
            license-type       : soft
            series             : "S1"

            process            : {{ProcessGuid.ToUpperInvariant()}}
            license-type       : HASP
            series             : "S2"
            """;

        var items = OneCOccupiedLicenseInfo.ParseProcessLicenses(output);
        Assert.Equal(2, items.Count);
        Assert.Equal("srv-app-01", items[1].ProcessHost);
        Assert.Equal(1560, items[1].ProcessPort);
        Assert.Equal(1234, items[1].Pid);
        Assert.Equal(OneCLicenseKind.Hasp, items[1].LicenseKind);
    }
}
