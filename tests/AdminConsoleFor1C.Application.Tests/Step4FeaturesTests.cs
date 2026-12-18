using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Settings;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class Step4FeaturesTests : IDisposable
{
    private const string ClusterId = "11111111-1111-1111-1111-111111111111";
    private const string InfobaseId = "22222222-2222-2222-2222-222222222222";
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "AdminConsoleFor1C-Step4Tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    private static OneCServerConnectionProfile Profile(string version = "8.3.27.2214") => new()
    {
        Name = "Srv",
        Host = "srv.test",
        AgentPort = 1540,
        PlatformVersion = version,
        PlatformDirectory = @"C:\1cv8\" + version + @"\bin",
        ClusterUser = "Admin"
    };

    [Fact]
    public async Task UpdateAsyncSendsChangedDbFieldsAndOmitsDbPasswordWhenNull()
    {
        var factory = new FakeRasFactory(_ => "");
        var profile = Profile();
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);

        await new RacInfobaseClient(factory).UpdateAsync(
            profile,
            target,
            new OneCInfobaseUpdateOptions
            {
                Description = "Новое описание",
                Dbms = "PostgreSQL",
                DbServer = "pg.test",
                DbName = "erp_db",
                DbUser = "postgres",
                LicenseDistribution = "deny"
            },
            "cpwd",
            null,
            databasePassword: null);

        var cmd = Assert.Single(Assert.Single(factory.Sessions).Commands);
        Assert.Contains("--descr=Новое описание", cmd);
        Assert.Contains("--dbms=PostgreSQL", cmd);
        Assert.Contains("--db-server=pg.test", cmd);
        Assert.Contains("--db-name=erp_db", cmd);
        Assert.Contains("--db-user=postgres", cmd);
        Assert.Contains("--license-distribution=deny", cmd);
        Assert.DoesNotContain(cmd, static a => a.StartsWith("--db-pwd=", StringComparison.Ordinal));
        Assert.DoesNotContain(cmd, static a => a.StartsWith("--security-level=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpdateAsyncAllowsPasswordOnlyChangeAndRedactsAllSecrets()
    {
        var factory = new FakeRasFactory(_ => "");
        var profile = Profile();
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);
        var client = new RacInfobaseClient(factory);

        await client.UpdateAsync(
            profile,
            target,
            new OneCInfobaseUpdateOptions(),
            "cluster-sec",
            new OneCInfobaseCredentials("ibadmin", "ib-sec"),
            databasePassword: "");

        var cmd = Assert.Single(factory.Sessions[0].Commands);
        Assert.Contains("--db-pwd=", cmd);

        var failingFactory = new FakeRasFactory(_ => throw new InvalidOperationException("err cluster-sec ib-sec db-secret-xyz"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RacInfobaseClient(failingFactory).UpdateAsync(
                profile,
                target,
                new OneCInfobaseUpdateOptions { Description = "x" },
                "cluster-sec",
                new OneCInfobaseCredentials("ibadmin", "ib-sec"),
                databasePassword: "db-secret-xyz"));

        Assert.DoesNotContain("cluster-sec", ex.Message);
        Assert.DoesNotContain("ib-sec", ex.Message);
        Assert.DoesNotContain("db-secret-xyz", ex.Message);
    }

    [Fact]
    public async Task UpdateAsyncRejectsControlCharsInDatabasePasswordWithoutOpeningSessionOrLeaking()
    {
        var factory = new FakeRasFactory(_ => "");
        var profile = Profile();
        var target = new OneCInfobaseTarget(profile.Id, ClusterId, InfobaseId);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            new RacInfobaseClient(factory).UpdateAsync(
                profile,
                target,
                new OneCInfobaseUpdateOptions(),
                null,
                null,
                databasePassword: "top-secret\nline"));

        Assert.Empty(factory.Sessions);
        Assert.DoesNotContain("top-secret", ex.Message);
    }

    [Fact]
    public async Task CreateAsyncRejectsControlCharsInDatabasePasswordWithoutOpeningSessionOrLeaking()
    {
        var factory = new FakeRasFactory(_ => "");
        var profile = Profile();
        var cluster = new OneCClusterInfo { Uuid = ClusterId, Host = "srv.test", Port = 1541 };
        var options = new OneCEmptyInfobaseOptions
        {
            Name = "Migrated",
            Dbms = "PostgreSQL",
            DbServer = "pg.test",
            DbName = "migrated_db",
            CreateDatabase = false
        };

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            new RacInfobaseClient(factory).CreateAsync(
                profile,
                new OneCInfobaseCreationTarget(profile.Id, cluster),
                options,
                clusterPassword: null,
                databasePassword: "db-secret\r\nline"));

        Assert.Empty(factory.Sessions);
        Assert.DoesNotContain("db-secret", ex.Message);
    }

    [Fact]
    public async Task ClientResolverPrefersExactThenHighestFamilyAndHandlesNotFound()
    {
        var x64Exact = @"C:\Program Files\1cv8\8.3.27.2214\bin\1cv8c.exe";
        var x86Exact = @"C:\Program Files (x86)\1cv8\8.3.27.2214\bin\1cv8c.exe";
        var familyOld = @"C:\Program Files\1cv8\8.3.27.1859\bin\1cv8c.exe";
        var familyNew = @"C:\Program Files\1cv8\8.3.27.2342\bin\1cv8c.exe";
        var thickNew = @"C:\Program Files\1cv8\8.3.27.2342\bin\1cv8.exe";
        var otherRelease = @"C:\Program Files\1cv8\8.3.26.1540\bin\1cv8c.exe";

        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [x64Exact] = "8.3.27.2214",
            [x86Exact] = "8.3.27.2214",
            [familyOld] = "8.3.27.1859",
            [familyNew] = "8.3.27.2342",
            [thickNew] = "8.3.27.2342",
            [otherRelease] = "8.3.26.1540"
        };

        var inventory = new FakeToolInventory(
        [
            new OneCAdministrationToolInfo { Kind = OneCAdministrationToolKind.Rac, FilePath = @"C:\Program Files (x86)\1cv8\8.3.27.2214\bin\rac.exe", Version = "8.3.27.2214" },
            new OneCAdministrationToolInfo { Kind = OneCAdministrationToolKind.Rac, FilePath = @"C:\Program Files\1cv8\8.3.27.2214\bin\rac.exe", Version = "8.3.27.2214" },
            new OneCAdministrationToolInfo { Kind = OneCAdministrationToolKind.Rac, FilePath = @"C:\Program Files\1cv8\8.3.27.1859\bin\rac.exe", Version = "8.3.27.1859" },
            new OneCAdministrationToolInfo { Kind = OneCAdministrationToolKind.Rac, FilePath = @"C:\Program Files\1cv8\8.3.27.2342\bin\rac.exe", Version = "8.3.27.2342" },
            new OneCAdministrationToolInfo { Kind = OneCAdministrationToolKind.Rac, FilePath = @"C:\Program Files\1cv8\8.3.26.1540\bin\rac.exe", Version = "8.3.26.1540" }
        ]);

        var resolver = new OneCClientExecutableResolver(
            inventory,
            fileExists: versions.ContainsKey,
            versionResolver: p => versions.TryGetValue(p, out var v) ? v : null);

        // Prefers x64 exact over x86 exact when neither is the profile directory.
        var exact = await resolver.ResolveAsync(@"C:\Missing\bin", "8.3.27.2214", OneCClientLaunchMode.ThinClient);
        Assert.Equal(OneCClientMatchKind.Exact, exact.MatchKind);
        Assert.Equal(x64Exact, exact.ExecutablePath);

        // Prefers profile directory when exact version matches there.
        var fromProfile = await resolver.ResolveAsync(@"C:\Program Files (x86)\1cv8\8.3.27.2214\bin", "8.3.27.2214", OneCClientLaunchMode.ThinClient);
        Assert.Equal(x86Exact, fromProfile.ExecutablePath);

        // Prefers exact match from inventory over family match in profile directory.
        var exactOverFamily = await resolver.ResolveAsync(@"C:\Program Files\1cv8\8.3.27.1859\bin", "8.3.27.2214", OneCClientLaunchMode.ThinClient);
        Assert.Equal(OneCClientMatchKind.Exact, exactOverFamily.MatchKind);
        Assert.Equal(x64Exact, exactOverFamily.ExecutablePath);

        // Falls back to highest revision within major.minor.release when exact is missing.
        var family = await resolver.ResolveAsync(@"C:\Missing\bin", "8.3.27.9999", OneCClientLaunchMode.ThinClient);
        Assert.Equal(OneCClientMatchKind.ReleaseFamily, family.MatchKind);
        Assert.Equal(familyNew, family.ExecutablePath);
        Assert.Equal("8.3.27.2342", family.ResolvedVersion);

        // Picks 1cv8.exe for Designer and ThickClient.
        var designer = await resolver.ResolveAsync(@"C:\Missing\bin", "8.3.27.2214", OneCClientLaunchMode.Designer);
        Assert.Equal(OneCClientMatchKind.ReleaseFamily, designer.MatchKind);
        Assert.Equal(thickNew, designer.ExecutablePath);

        // Does not match a different major.minor.release.
        var missing = await resolver.ResolveAsync(@"C:\Missing\bin", "8.3.25.1000", OneCClientLaunchMode.ThinClient);
        Assert.Equal(OneCClientMatchKind.NotFound, missing.MatchKind);
        Assert.Null(missing.ExecutablePath);
        Assert.False(string.IsNullOrWhiteSpace(missing.Message));

        // Three-part target version picks the highest revision instead of the alphabetically first path.
        var threePart = await resolver.ResolveAsync(@"C:\Missing\bin", "8.3.27", OneCClientLaunchMode.ThinClient);
        Assert.Equal(OneCClientMatchKind.Exact, threePart.MatchKind);
        Assert.Equal(familyNew, threePart.ExecutablePath);
        Assert.Equal("8.3.27.2342", threePart.ResolvedVersion);

        // Non-empty unparseable target version returns NotFound instead of silently picking an unrelated build.
        var invalid = await resolver.ResolveAsync(@"C:\Missing\bin", "invalid", OneCClientLaunchMode.ThinClient);
        Assert.Equal(OneCClientMatchKind.NotFound, invalid.MatchKind);
        Assert.Null(invalid.ExecutablePath);
        Assert.False(string.IsNullOrWhiteSpace(invalid.Message));

        // Respects already-cancelled CancellationToken before probing directories.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            resolver.ResolveAsync(@"C:\Missing\bin", "8.3.27.2214", OneCClientLaunchMode.ThinClient, cts.Token));

        // Finds thin-client-only install supplied by extraDirectoriesProvider (no rac.exe required)
        // and runs filesystem probing off a dedicated non-thread-pool caller thread (like the UI thread).
        var thinOnly = @"D:\ThinOnly\8.5.1.1529\bin\1cv8c.exe";
        versions[thinOnly] = "8.5.1.1529";
        int? probeThreadId = null;
        var withExtra = new OneCClientExecutableResolver(
            new FakeToolInventory([]),
            fileExists: versions.ContainsKey,
            versionResolver: p => versions.TryGetValue(p, out var v) ? v : null,
            extraDirectoriesProvider: () =>
            {
                probeThreadId = Environment.CurrentManagedThreadId;
                return [@"D:\ThinOnly\8.5.1.1529\bin"];
            });
        int? callerThreadId = null;
        var launchedTask = new TaskCompletionSource<Task<OneCClientResolution>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerThread = new Thread(() =>
        {
            callerThreadId = Environment.CurrentManagedThreadId;
            launchedTask.SetResult(withExtra.ResolveAsync(null, "8.5.1.1529", OneCClientLaunchMode.ThinClient));
        }) { IsBackground = true };
        callerThread.Start();
        var thinFound = await await launchedTask.Task;
        callerThread.Join();
        Assert.Equal(OneCClientMatchKind.Exact, thinFound.MatchKind);
        Assert.Equal(thinOnly, thinFound.ExecutablePath);
        Assert.NotNull(probeThreadId);
        Assert.NotEqual(callerThreadId, probeThreadId);
    }

    [Fact]
    public void SettingsStoreRoundTripsAndSanitizesTableVisibleColumns()
    {
        var path = Path.Combine(tempDir, "settings.json");
        var store = new JsonAppSettingsStore(path);
        var saved = new AppSettings
        {
            TableVisibleColumns = new Dictionary<string, IReadOnlyList<string>>
            {
                ["sessions"] = ["user", "infobase", "cpu"],
                ["infobases"] = ["name", "platform"]
            }
        };
        store.Save(saved);

        var reloaded = new JsonAppSettingsStore(path).Load();
        Assert.True(saved.ValueEquals(reloaded));
        Assert.Equal(["cpu", "infobase", "user"], reloaded.TableVisibleColumns["sessions"]);

        // Corrupt entries are skipped with warning while valid entries are preserved.
        File.WriteAllText(path, """
            {
              "tableVisibleColumns": {
                "sessions": ["user", 42, ""],
                "broken": "not-an-array",
                "empty": []
              }
            }
            """, new UTF8Encoding(false));

        var partialStore = new JsonAppSettingsStore(path);
        var partial = partialStore.Load();
        Assert.NotNull(partialStore.LastLoadWarning);
        Assert.Single(partial.TableVisibleColumns);
        Assert.Equal(["user"], partial.TableVisibleColumns["sessions"]);
    }

    private sealed class FakeToolInventory(IReadOnlyList<OneCAdministrationToolInfo> tools) : IOneCAdministrationToolInventory
    {
        public Task<IReadOnlyList<OneCAdministrationToolInfo>> GetToolsAsync(
            IReadOnlyCollection<string> knownExecutablePaths,
            CancellationToken cancellationToken = default)
            => Task.FromResult(tools);
    }

    private sealed class FakeRasFactory(Func<IReadOnlyList<string>, string> response) : IOneCRasSessionFactory
    {
        public List<FakeRasSession> Sessions { get; } = [];
        public Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken)
        {
            var session = new FakeRasSession(response);
            Sessions.Add(session);
            return Task.FromResult<IOneCRasSession>(session);
        }
    }

    private sealed class FakeRasSession(Func<IReadOnlyList<string>, string> response) : IOneCRasSession
    {
        public List<IReadOnlyList<string>> Commands { get; } = [];
        public Task<string> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
        {
            Commands.Add(args);
            return Task.FromResult(response(args));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
