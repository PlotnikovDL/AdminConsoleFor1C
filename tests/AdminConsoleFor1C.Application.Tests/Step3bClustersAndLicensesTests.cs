using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class Step3bClustersAndLicensesTests
{
    private const string ClusterGuid = "11111111-1111-1111-1111-111111111111";
    private const string ServerGuid = "22222222-2222-2222-2222-222222222222";
    private const string ManagerGuid = "33333333-3333-3333-3333-333333333333";
    private const string ProcessGuid = "44444444-4444-4444-4444-444444444444";
    private const string SessionGuid = "66666666-6666-6666-6666-666666666666";
    private const string InfobaseGuid = "88888888-8888-8888-8888-888888888888";

    private static OneCServerConnectionProfile CreateProfile(string name = "srv-demo-01", string version = "8.5.1.1529", string clusterUser = "cluster-admin")
        => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Host = "198.51.100.1",
            AgentPort = 1540,
            PlatformDirectory = @"C:\1C\bin",
            PlatformVersion = version,
            ClusterUser = clusterUser
        };

    [Fact]
    public async Task RacClusterClientReadsClustersWithPatchMismatchWarningAndRedactsErrors()
    {
        var profile = CreateProfile(version: "8.5.1.1529") with { RasMode = OneCRasConnectionMode.RemoteServer };
        var factory = new FakeRasFactory(args => string.Join(' ', args) switch
        {
            "agent version" => "8.5.1.1530",
            "cluster list" => $"""
                cluster : {ClusterGuid}
                host    : srv-demo-01
                port    : 1541
                name    : "Демо кластер"
                """,
            _ => throw new InvalidOperationException("Unexpected command: " + string.Join(' ', args))
        });

        var client = new RacClusterClient(factory);
        var snapshot = await client.ReadClustersAsync(profile, "secret-pass");

        var cluster = Assert.Single(snapshot.Clusters);
        Assert.Equal("Демо кластер", cluster.NameText);
        Assert.NotNull(snapshot.Warning);
        Assert.Contains("8.5.1.1530", snapshot.Warning);

        var failingFactory = new FakeRasFactory(_ => throw new InvalidOperationException("Auth failed for secret-pass"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RacClusterClient(failingFactory).ReadClustersAsync(profile, "secret-pass"));
        Assert.DoesNotContain("secret-pass", ex.Message);
    }

    [Fact]
    public async Task RacClusterClientOmitsAuthForClusterInfoAndIsolatesPartialFailures()
    {
        var profile = CreateProfile(clusterUser: "admin");
        var recordedArgs = new List<string>();
        var factory = new FakeRasFactory(args =>
        {
            var joined = string.Join(' ', args);
            recordedArgs.Add(joined);
            if (joined == "agent version") return "8.5.1.1529";
            if (joined.StartsWith("cluster info ", StringComparison.Ordinal))
            {
                return $"""
                    cluster : {ClusterGuid}
                    host    : srv-demo-01
                    port    : 1541
                    name    : "Демо"
                    expiration-timeout : 120
                    """;
            }
            if (joined.StartsWith("server list ", StringComparison.Ordinal))
                return $"server : {ServerGuid}\nname : \"srv-demo-01\"\nusing : main";
            if (joined.StartsWith("manager list ", StringComparison.Ordinal))
                return $"manager : {ManagerGuid}\nhost : srv-demo-01\nport : 1541\npid : 100";
            if (joined.StartsWith("process list ", StringComparison.Ordinal))
                throw new InvalidOperationException("process failed with super-secret-pwd");
            return string.Empty;
        });

        var client = new RacClusterClient(factory);
        var topology = await client.ReadClusterTopologyAsync(profile, ClusterGuid, "super-secret-pwd");

        var infoCmd = Assert.Single(recordedArgs, static a => a.StartsWith("cluster info ", StringComparison.Ordinal));
        Assert.DoesNotContain("--cluster-user", infoCmd);
        Assert.DoesNotContain("--cluster-pwd", infoCmd);

        Assert.Contains(recordedArgs, static a => a.StartsWith("server list ", StringComparison.Ordinal) && a.Contains("--cluster-user=admin"));
        Assert.Contains(recordedArgs, static a => a.StartsWith("manager list ", StringComparison.Ordinal) && a.Contains("--cluster-user=admin"));
        Assert.Contains(recordedArgs, static a => a.StartsWith("process list ", StringComparison.Ordinal) && a.Contains("--cluster-user=admin"));

        Assert.NotNull(topology.ClusterInfo);
        Assert.Equal(120, topology.ClusterInfo!.ExpirationTimeout);
        Assert.Single(topology.Servers);
        Assert.Single(topology.Managers);
        Assert.Empty(topology.Processes);
        Assert.NotNull(topology.DetailsMessage);
        Assert.Contains("Рабочие процессы", topology.DetailsMessage);
        Assert.DoesNotContain("super-secret-pwd", topology.DetailsMessage);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ReadClusterTopologyAsync(profile, "invalid-uuid", "pwd"));

        // Braced/uppercase GUIDs must be canonicalized to lowercase dashed format for rac.exe.
        recordedArgs.Clear();
        var canonical = await client.ReadClusterTopologyAsync(profile, "{" + ClusterGuid.ToUpperInvariant() + "}", "super-secret-pwd");
        Assert.Equal(ClusterGuid, canonical.ClusterUuid);
        Assert.Contains(recordedArgs, static a => a == $"cluster info --cluster={ClusterGuid}");
    }

    [Fact]
    public async Task RacLicenseClientEnrichesSessionLicensesAndSkipsEnrichmentOnIdleClusters()
    {
        var profile = CreateProfile(clusterUser: string.Empty);
        var idleCluster = "99999999-9999-9999-9999-999999999999";
        var recorded = new List<string>();
        var factory = new FakeRasFactory(args =>
        {
            var joined = string.Join(' ', args);
            recorded.Add(joined);
            return joined switch
            {
                "agent version" => "8.5.1.1529",
                "cluster list" => $"""
                    cluster : {ClusterGuid}
                    host    : srv-demo-01
                    port    : 1541
                    name    : "Активный"

                    cluster : {idleCluster}
                    host    : srv-demo-01
                    port    : 2541
                    name    : "Пустой"
                    """,
                var s when s == $"process list --licenses --cluster={ClusterGuid}" => $"""
                    process : {ProcessGuid}
                    host    : srv-demo-01
                    port    : 1560
                    pid     : 1234
                    license-type : soft
                    issued-by-server : yes
                    series : "SRV-01"
                    """,
                var s when s == $"session list --licenses --cluster={ClusterGuid}" => $"""
                    session : {SessionGuid}
                    user-name : demo-user
                    host : ws-01
                    app-id : 1CV8C
                    license-type : HASP
                    issued-by-server : yes
                    series : "CLI-01"
                    """,
                var s when s == $"session list --cluster={ClusterGuid}" => $"""
                    session : {SessionGuid}
                    session-id : 42
                    infobase : {InfobaseGuid}
                    client-ip : 198.51.100.42
                    """,
                var s when s == $"infobase summary list --cluster={ClusterGuid}" => $"""
                    infobase : {InfobaseGuid}
                    name : "DemoBase"
                    """,
                _ => string.Empty
            };
        });

        var client = new RacLicenseClient(factory);
        var snapshot = await client.ReadAsync(profile, null);

        Assert.Equal(2, snapshot.Clusters.Count);
        var active = snapshot.Clusters[0];
        Assert.Single(active.ProcessLicenses);
        var sessionLic = Assert.Single(active.SessionLicenses);
        Assert.Equal("DemoBase", sessionLic.InfobaseName);
        Assert.Equal("42", sessionLic.SessionId);
        Assert.Equal("198.51.100.42", sessionLic.ClientIp);
        Assert.Null(active.DetailsMessage);

        var idle = snapshot.Clusters[1];
        Assert.Empty(idle.ProcessLicenses);
        Assert.Empty(idle.SessionLicenses);
        Assert.DoesNotContain(recorded, c => c == $"session list --cluster={idleCluster}");
        Assert.DoesNotContain(recorded, c => c == $"infobase summary list --cluster={idleCluster}");
    }

    [Fact]
    public async Task RacLicenseClientIsolatesProcessLicenseFailureAndRedactsPassword()
    {
        var profile = CreateProfile(clusterUser: "admin");
        var factory = new FakeRasFactory(args =>
        {
            var joined = string.Join(' ', args);
            if (joined == "agent version") return "8.5.1.1529";
            if (joined == "cluster list")
                return $"cluster : {ClusterGuid}\nhost : srv-demo-01\nport : 1541\nname : \"Демо\"";
            if (joined.StartsWith("process list --licenses ", StringComparison.Ordinal))
                throw new InvalidOperationException("denied pwd-secret-99");
            if (joined.StartsWith("session list --licenses ", StringComparison.Ordinal))
                return $"session : {SessionGuid}\nuser-name : u1\nlicense-type : soft\nseries : \"S1\"";
            return string.Empty;
        });

        var snapshot = await new RacLicenseClient(factory).ReadAsync(profile, "pwd-secret-99");
        var cluster = Assert.Single(snapshot.Clusters);
        Assert.Empty(cluster.ProcessLicenses);
        Assert.Single(cluster.SessionLicenses);
        Assert.NotNull(cluster.DetailsMessage);
        Assert.Contains("Серверные лицензии", cluster.DetailsMessage);
        Assert.DoesNotContain("pwd-secret-99", cluster.DetailsMessage);
    }

    [Theory]
    [InlineData(OneCRasConnectionMode.LocalManaged, "8.3.15.1869")]
    [InlineData(OneCRasConnectionMode.LocalManaged, "8.5.1.1529")]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.3.15.1869")]
    public async Task ClusterAndLicenseClientsSkipAgentVersionInLocalManagedAndBelow8316(OneCRasConnectionMode mode, string version)
    {
        var profile = CreateProfile(version: version, clusterUser: string.Empty) with { RasMode = mode };
        var recorded = new List<string>();
        var factory = new FakeRasFactory(args =>
        {
            var joined = string.Join(' ', args);
            recorded.Add(joined);
            if (args[0] == "agent")
                throw new InvalidOperationException("agent version must not be called.");
            return joined == "cluster list"
                ? $"cluster : {ClusterGuid}\nhost : srv-demo-01\nport : 1541\nname : \"Демо\""
                : string.Empty;
        });

        await new RacClusterClient(factory).ReadClustersAsync(profile, null);
        await new RacClusterClient(factory).ReadClusterTopologyAsync(profile, ClusterGuid, null);
        await new RacLicenseClient(factory).ReadAsync(profile, null);

        Assert.NotEmpty(recorded);
        Assert.DoesNotContain(recorded, static c => c.StartsWith("agent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InventoryReadersStreamProgressivelyRedactPasswordsAndHonorCancellation()
    {
        var fast = CreateProfile("fast");
        var failing = CreateProfile("failing");
        var slow = CreateProfile("slow");
        var releaseSlow = new TaskCompletionSource();

        var licenseReader = new OneCLicenseInventoryReader(new StubLicenseClient(async (profile, pwd, ct) =>
        {
            if (profile.Id == failing.Id)
                throw new InvalidOperationException($"Boom with {pwd}");
            if (profile.Id == slow.Id)
                await releaseSlow.Task.WaitAsync(ct);
            return new OneCServerLicensesSnapshot([], DateTimeOffset.Now);
        }));

        using var cts = new CancellationTokenSource();
        var received = new List<OneCLicenseServerInventory>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in licenseReader.ReadEachAsync(
                [slow, fast, failing],
                id => id == failing.Id ? "hidden-secret" : null,
                cts.Token))
            {
                received.Add(item);
                if (received.Count == 2)
                    cts.Cancel();
            }
        });

        Assert.Equal(2, received.Count);
        Assert.Contains(received, r => r.Profile.Id == fast.Id && r.Error is null && r.Snapshot is not null);
        var failedItem = Assert.Single(received, r => r.Profile.Id == failing.Id);
        Assert.NotNull(failedItem.Error);
        Assert.DoesNotContain("hidden-secret", failedItem.Error);

        var clusterReader = new OneCClusterInventoryReader(new StubClusterClient());
        var empty = new List<OneCClusterServerInventory>();
        await foreach (var item in clusterReader.ReadEachAsync([], static _ => null))
            empty.Add(item);
        Assert.Empty(empty);
    }

    private sealed class FakeRasFactory(Func<IReadOnlyList<string>, string> handler) : IOneCRasSessionFactory
    {
        public Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken)
            => Task.FromResult<IOneCRasSession>(new FakeSession(handler));

        private sealed class FakeSession(Func<IReadOnlyList<string>, string> handler) : IOneCRasSession
        {
            public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(handler(arguments));
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class StubLicenseClient(Func<OneCServerConnectionProfile, string?, CancellationToken, Task<OneCServerLicensesSnapshot>> fn) : IOneCLicenseClient
    {
        public Task<OneCServerLicensesSnapshot> ReadAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
            => fn(profile, password, cancellationToken);
    }

    private sealed class StubClusterClient : IOneCClusterClient
    {
        public Task<OneCServerClustersSnapshot> ReadClustersAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult(new OneCServerClustersSnapshot([], DateTimeOffset.Now));

        public Task<OneCClusterTopology> ReadClusterTopologyAsync(OneCServerConnectionProfile profile, string clusterUuid, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult(new OneCClusterTopology(clusterUuid, null, [], [], [], DateTimeOffset.Now));
    }
}
