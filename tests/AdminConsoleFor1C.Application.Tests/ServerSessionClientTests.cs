using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class ServerSessionClientTests
{
    private const string Cluster = "11111111-1111-1111-1111-111111111111";
    private const string Session = "22222222-2222-2222-2222-222222222222";
    private const string Infobase = "33333333-3333-3333-3333-333333333333";
    private static OneCServerConnectionProfile Profile(string version = "8.3.27.2170") => new()
    { Name = "Server", Host = "server.test", PlatformVersion = version, PlatformDirectory = @"C:\1C\" + version, ClusterUser = "Admin" };
    private static string SessionOutput(string user = "Иван") => $"session : {Session}\ninfobase : {Infobase}\nuser-name : \"{user}\"\nhost : PC\napp-id : 1CV8C\nstarted-at : 2026-01-01T12:00:00\n";
    private static OneCSessionTarget Target(OneCServerConnectionProfile profile) => new(profile.Id, Cluster,
        OneCSessionInfo.FromProperties(OneCRacOutputParser.ParseObjects(SessionOutput())[0]));

    private static readonly string[] ClusterListCommand = ["cluster", "list"];
    private static readonly string[] AgentVersionCommand = ["agent", "version"];

    [Fact]
    public async Task KeepsConcurrentConnectionsOnTheirOwnPlatformAndClosesEachBridge()
    {
        var factory = new FakeFactory(args => args[0] == "cluster" ? $"cluster : {Cluster}\nname : \"Cluster\"\n"
            : args[0] == "infobase" ? $"infobase : {Infobase}\nname : \"База\"\n" : SessionOutput());
        var client = new RacServerSessionClient(factory);
        var profiles = new[] { Profile(), Profile("8.5.1.1343") };
        var snapshots = await Task.WhenAll(profiles.Select(profile => client.ReadAsync(profile, "test-only-password")));
        Assert.All(snapshots, snapshot => Assert.Single(Assert.Single(snapshot.Clusters).Sessions));
        Assert.Equal(profiles.Select(p => p.PlatformDirectory), factory.Opened.Select(p => p.PlatformDirectory));
        Assert.All(factory.Sessions, session => Assert.True(session.Disposed));
        Assert.All(factory.Sessions, session => Assert.Equal(ClusterListCommand, session.Commands[0]));
        Assert.All(factory.Sessions, session => Assert.DoesNotContain(session.Commands, args => args[0] == "agent"));
        Assert.All(factory.Sessions, session => Assert.Contains(session.Commands, args => args.Contains("--cluster-user=Admin")));
    }

    [Fact]
    public async Task TerminatesOnlyExplicitConfirmedSessionOnce()
    {
        var factory = new FakeFactory(args => args.Contains("info") ? SessionOutput() : "");
        var client = new RacServerSessionClient(factory);
        var profile = Profile();
        var results = await client.TerminateAsync(profile, "test-only", [Target(profile), Target(profile)], "Причина с пробелами");
        Assert.True(Assert.Single(results).Success);
        var commands = Assert.Single(factory.Sessions).Commands;
        Assert.Equal(2, commands.Count);
        Assert.Contains("info", commands[0]);
        Assert.Contains("terminate", commands[1]);
        Assert.Contains("--session=" + Session, commands[1]);
        Assert.Contains("--cluster=" + Cluster, commands[1]);
        Assert.Contains("--error-message=Причина с пробелами", commands[1]);
    }

    [Theory]
    [InlineData("version : 8.5.1.1343")]
    [InlineData("unrecognized")]
    [InlineData("")]
    public async Task RejectsDifferentOrUnknownAgentVersionBeforeReadingSessions(string version)
    {
        var factory = new FakeFactory(_ => throw new InvalidOperationException("Session data must not be requested."), _ => version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RacServerSessionClient(factory)
            .ReadAsync(Profile() with { RasMode = OneCRasConnectionMode.RemoteServer }, null));
        var session = Assert.Single(factory.Sessions);
        Assert.Equal(AgentVersionCommand, Assert.Single(session.Commands));
        Assert.True(session.Disposed);
    }

    [Theory]
    [InlineData("version : 8.5.1.1343")]
    [InlineData("unrecognized")]
    [InlineData("")]
    public async Task RejectsDifferentOrUnknownAgentVersionBeforeTerminatingSessions(string version)
    {
        var factory = new FakeFactory(_ => throw new InvalidOperationException("Session commands must not be sent."), _ => version);
        var profile = Profile() with { RasMode = OneCRasConnectionMode.RemoteServer };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RacServerSessionClient(factory)
            .TerminateAsync(profile, null, [Target(profile)], "Stop"));
        var session = Assert.Single(factory.Sessions);
        Assert.Equal(AgentVersionCommand, Assert.Single(session.Commands));
        Assert.True(session.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentVersionFailureRedactsPasswordAndClosesBridge(bool terminate)
    {
        const string secret = "version-check-test-secret";
        var factory = new FakeFactory(_ => "", _ => throw new InvalidOperationException("Agent version failed: " + secret));
        var profile = Profile() with { RasMode = OneCRasConnectionMode.RemoteServer };
        var client = new RacServerSessionClient(factory);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (terminate) await client.TerminateAsync(profile, secret, [Target(profile)], "Stop");
            else await client.ReadAsync(profile, secret);
        });
        Assert.Contains("Agent version failed", error.Message);
        Assert.DoesNotContain(secret, error.ToString());
        Assert.Single(Assert.Single(factory.Sessions).Commands);
        Assert.True(factory.Sessions[0].Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentVersionCancellationStopsBeforeSessionCommandsAndClosesBridge(bool terminate)
    {
        var factory = new FakeFactory(_ => "", _ => throw new OperationCanceledException());
        var profile = Profile() with { RasMode = OneCRasConnectionMode.RemoteServer };
        var client = new RacServerSessionClient(factory);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            if (terminate) await client.TerminateAsync(profile, null, [Target(profile)], "Stop");
            else await client.ReadAsync(profile, null);
        });
        Assert.Single(Assert.Single(factory.Sessions).Commands);
        Assert.True(factory.Sessions[0].Disposed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Другой пользователь")]
    public async Task DoesNotTerminateMissingOrChangedSession(string currentUser)
    {
        var factory = new FakeFactory(_ => currentUser == "" ? "" : SessionOutput(currentUser));
        var profile = Profile();
        var result = await new RacServerSessionClient(factory).TerminateAsync(profile, null, [Target(profile)], "Stop");
        Assert.False(Assert.Single(result).Success);
        Assert.DoesNotContain(Assert.Single(factory.Sessions).Commands, args => args.Contains("terminate"));
    }

    [Fact]
    public async Task RejectsTargetsFromAnotherConnectionBeforeOpeningBridge()
    {
        var factory = new FakeFactory(_ => "");
        await Assert.ThrowsAsync<ArgumentException>(() => new RacServerSessionClient(factory)
            .TerminateAsync(Profile(), null, [Target(Profile())], "Stop"));
        Assert.Empty(factory.Opened);
    }

    [Fact]
    public async Task TerminateDeduplicatesAndMatchesUuidsIgnoringCase()
    {
        const string lowerSession = "22222222-2222-2222-2222-abcdefabcdef";
        const string lowerInfobase = "33333333-3333-3333-3333-abcdefabcdef";
        const string lowerCluster = "11111111-1111-1111-1111-abcdefabcdef";
        var factory = new FakeFactory(args => args.Contains("info")
            ? $"session : {lowerSession.ToUpperInvariant()}\ninfobase : {lowerInfobase.ToUpperInvariant()}\nuser-name : \"Иван\"\nhost : PC\napp-id : 1CV8C\nstarted-at : 2026-01-01T12:00:00\n"
            : "");
        var profile = Profile();
        var session = new OneCSessionInfo
        {
            Uuid = lowerSession, InfobaseUuid = lowerInfobase, UserName = "Иван",
            Host = "PC", Application = "1CV8C", StartedAt = "2026-01-01T12:00:00"
        };
        var duplicateUpper = new OneCSessionTarget(profile.Id, lowerCluster.ToUpperInvariant(), session with { Uuid = lowerSession.ToUpperInvariant() });

        var results = await new RacServerSessionClient(factory).TerminateAsync(profile, null, [new(profile.Id, lowerCluster, session), duplicateUpper], "Stop");

        Assert.True(Assert.Single(results).Success);
        Assert.Single(Assert.Single(factory.Sessions).Commands, c => c.Contains("terminate"));
    }

    [Fact]
    public async Task TerminateFailsOnlySessionWithoutInfobaseUuidAndProcessesRest()
    {
        var factory = new FakeFactory(args => args.Contains("info") ? SessionOutput() : "");
        var profile = Profile();
        var valid = Target(profile);
        var missingInfobase = new OneCSessionTarget(profile.Id, Cluster, new OneCSessionInfo
        {
            Uuid = "44444444-4444-4444-4444-444444444444",
            InfobaseUuid = null,
            UserName = "Фоновый"
        });

        var results = await new RacServerSessionClient(factory).TerminateAsync(profile, null, [missingInfobase, valid], "Stop");

        Assert.Equal(2, results.Count);
        Assert.False(results[0].Success);
        Assert.Equal(missingInfobase.Session.Uuid, results[0].SessionUuid);
        Assert.True(results[1].Success);
        Assert.Equal(valid.Session.Uuid, results[1].SessionUuid);
    }

    [Fact]
    public async Task TerminateDoesNotOpenBridgeWhenAllTargetsLackInfobaseUuid()
    {
        var factory = new FakeFactory(_ => "");
        var profile = Profile();
        var missingInfobase = new OneCSessionTarget(profile.Id, Cluster, new OneCSessionInfo
        {
            Uuid = "44444444-4444-4444-4444-444444444444",
            InfobaseUuid = null
        });

        var results = await new RacServerSessionClient(factory).TerminateAsync(profile, null, [missingInfobase], "Stop");

        Assert.False(Assert.Single(results).Success);
        Assert.Empty(factory.Opened);
    }

    [Fact]
    public async Task AuthenticationFailureIsVisibleAndRedactsPassword()
    {
        const string secret = "test-only-secret";
        var factory = new FakeFactory(args => args[0] == "cluster" ? $"cluster : {Cluster}\n"
            : throw new InvalidOperationException("Authentication failed: " + secret));
        var result = await new RacServerSessionClient(factory).ReadAsync(Profile(), secret);
        var cluster = Assert.Single(result.Clusters);
        Assert.Empty(cluster.Sessions);
        Assert.Contains("Authentication failed", cluster.DetailsMessage);
        Assert.DoesNotContain(secret, cluster.DetailsMessage);
        Assert.True(Assert.Single(factory.Sessions).Disposed);
    }

    [Fact]
    public async Task ConnectionStoreRoundTripsProfilesAndRejectsCorruptFile()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "connections-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new JsonOneCServerConnectionStore(path);
            var profile = Profile();
            await store.SaveAsync([profile]);
            Assert.Equal(profile, Assert.Single(await store.LoadAsync()));
            Assert.DoesNotContain("password", await File.ReadAllTextAsync(path), StringComparison.OrdinalIgnoreCase);
            await File.WriteAllTextAsync(path, "corrupt data");
            await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => store.LoadAsync());
            Assert.Equal("corrupt data", await File.ReadAllTextAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ConnectionStoreSkipsSingleBrokenOrDuplicateProfileAndBacksUpOnSave()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "connections-resilience-" + Guid.NewGuid().ToString("N") + ".json");
        var backupPath = path + ".bak";
        try
        {
            var valid = Profile();
            var rawJson = System.Text.Json.JsonSerializer.Serialize(new object?[]
            {
                valid,
                null,
                new { Id = Guid.NewGuid(), Name = "Broken", Host = "bad host with spaces", AgentPort = 99999 },
                new { NotAProfile = true },
                valid // duplicate Id
            });
            await File.WriteAllTextAsync(path, rawJson);

            var warnings = new List<string>();
            var store = new JsonOneCServerConnectionStore(path, warnings.Add);
            var loaded = await store.LoadAsync();

            Assert.Equal(valid, Assert.Single(loaded));
            Assert.Equal(4, warnings.Count);
            Assert.Equal(4, store.LastLoadWarnings.Count);
            Assert.Equal(rawJson, await File.ReadAllTextAsync(path));

            await store.SaveAsync(loaded);
            Assert.True(File.Exists(backupPath));
            Assert.Equal(rawJson, await File.ReadAllTextAsync(backupPath));
            Assert.Equal(valid, Assert.Single(await store.LoadAsync()));
            Assert.Empty(store.LastLoadWarnings);

            await File.WriteAllTextAsync(path, "{}");
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(backupPath)) File.Delete(backupPath);
        }
    }

    [Fact]
    public async Task AllowsPatchMismatchOnSessionReadWithWarningButRejectsOnTerminate()
    {
        var factory = new FakeFactory(
            args => args[0] == "cluster" ? $"cluster : {Cluster}\nname : C\n" : args[0] == "infobase" ? "" : SessionOutput(),
            _ => "version : 8.3.27.2214");
        var profile = Profile("8.3.27.2170") with { RasMode = OneCRasConnectionMode.RemoteServer };
        var client = new RacServerSessionClient(factory);

        var snapshot = await client.ReadAsync(profile, null);
        Assert.Single(Assert.Single(snapshot.Clusters).Sessions);
        Assert.NotNull(snapshot.Warning);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.TerminateAsync(profile, null, [Target(profile)], "Stop"));
    }

    [Fact]
    public async Task ConnectionStoreRoundTripsRemoteRasProfileAndLegacyJsonWithoutPassword()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "connections-ras-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new JsonOneCServerConnectionStore(path);
            var remote = Profile() with { RasMode = OneCRasConnectionMode.RemoteServer, RasPort = 1545, InfobaseUser = "ibadmin" };
            await store.SaveAsync([remote]);
            var raw = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("password", raw, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("RemoteServer", raw, StringComparison.Ordinal);
            var loaded = Assert.Single(await store.LoadAsync());
            Assert.Equal(remote, loaded);

            // Legacy JSON without RasMode/RasPort/InfobaseUser still loads as LocalManaged/1545.
            var legacy = $"[{{\"Id\":\"{Guid.NewGuid():D}\",\"Name\":\"Old\",\"Host\":\"old.test\",\"AgentPort\":1540,\"PlatformDirectory\":\"C:\\\\1C\",\"PlatformVersion\":\"8.3.27.2170\",\"ClusterUser\":\"\"}}]";
            await File.WriteAllTextAsync(path, legacy);
            var legacyLoaded = Assert.Single(await store.LoadAsync());
            Assert.Equal(OneCRasConnectionMode.LocalManaged, legacyLoaded.RasMode);
            Assert.Equal(1545, legacyLoaded.RasPort);
            Assert.Equal(string.Empty, legacyLoaded.InfobaseUser);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private sealed class FakeFactory(Func<IReadOnlyList<string>, string> response,
        Func<OneCServerConnectionProfile, string>? versionResponse = null) : IOneCRasSessionFactory
    {
        public List<OneCServerConnectionProfile> Opened { get; } = [];
        public List<FakeSession> Sessions { get; } = [];
        public Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken token)
        {
            Opened.Add(profile);
            var session = new FakeSession(args => args.Count == 2 && args[0] == "agent" && args[1] == "version"
                ? versionResponse?.Invoke(profile) ?? $"version : {profile.PlatformVersion}\n" : response(args));
            Sessions.Add(session);
            return Task.FromResult<IOneCRasSession>(session);
        }
    }
    private sealed class FakeSession(Func<IReadOnlyList<string>, string> response) : IOneCRasSession
    {
        public List<IReadOnlyList<string>> Commands { get; } = [];
        public bool Disposed { get; private set; }
        public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken token)
        { Commands.Add(arguments); return Task.FromResult(response(arguments)); }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
