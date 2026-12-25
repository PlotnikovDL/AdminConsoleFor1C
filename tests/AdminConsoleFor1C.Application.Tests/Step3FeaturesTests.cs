using System.Net;
using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Settings;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class Step3FeaturesTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "AdminConsoleFor1C-Step3Tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void SettingsStoreReturnsDefaultsWhenMissingAndDoesNotCreateFile()
    {
        var path = Path.Combine(tempDir, "settings.json");
        var warnings = new List<string>();
        var store = new JsonAppSettingsStore(path, warnings.Add);

        var loaded = store.Load();

        Assert.False(File.Exists(path));
        Assert.Empty(warnings);
        Assert.Null(store.LastLoadWarning);
        Assert.True(loaded.ValueEquals(new AppSettings()));
    }

    [Fact]
    public void SettingsStoreRoundTripsAtomicallyWithoutBomOrTempFiles()
    {
        var path = Path.Combine(tempDir, "nested", "settings.json");
        var store = new JsonAppSettingsStore(path);
        var saved = new AppSettings
        {
            Theme = AppThemePreference.Dark,
            DataAutoRefreshIntervalSeconds = 30,
            ProcessesAutoRefreshIntervalSeconds = 10,
            RasStartupTimeoutSeconds = 12,
            RacCommandTimeoutSeconds = 45,
            RacCreateInfobaseTimeoutSeconds = 300,
            RasPoolIdleTtlMinutes = 7,
            AdditionalPlatformDirectories = [@"D:\1cv8", @"E:\Custom\bin"],
            LastSectionTag = "sessions",
            WindowPlacement = new WindowPlacementSettings { X = 120, Y = 80, Width = 1440, Height = 900, IsMaximized = true }
        };

        var changeEvents = 0;
        store.SettingsChanged += (_, _) => changeEvents++;
        store.Save(saved);
        store.Save(saved); // No-op should not re-emit event.

        Assert.Equal(1, changeEvents);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));

        var reloaded = new JsonAppSettingsStore(path).Load();
        Assert.True(saved.ValueEquals(reloaded));
    }

    [Theory]
    [InlineData("{ not valid json")]
    [InlineData("[1, 2, 3]")]
    public void SettingsStoreRecoversFromCorruptJsonAndBacksUpBeforeOverwrite(string corruptContent)
    {
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, "settings.json");
        File.WriteAllText(path, corruptContent, new UTF8Encoding(false));

        var warnings = new List<string>();
        var store = new JsonAppSettingsStore(path, warnings.Add);

        var loaded = store.Load();
        Assert.True(loaded.ValueEquals(new AppSettings()));
        Assert.NotEmpty(warnings);
        Assert.NotNull(store.LastLoadWarning);
        Assert.False(File.Exists(path + ".corrupt.bak"));

        store.Update(s => s with { LastSectionTag = "settings" });
        Assert.True(File.Exists(path + ".corrupt.bak"));
        Assert.Equal(corruptContent, File.ReadAllText(path + ".corrupt.bak"));
        // Warning must survive automatic navigation persistence until explicitly dismissed by the user.
        Assert.NotNull(store.LastLoadWarning);

        store.Update(s => s with { Theme = AppThemePreference.Light });
        Assert.NotNull(store.LastLoadWarning);
        store.ClearLoadWarning();
        Assert.Null(store.LastLoadWarning);
        Assert.Equal(AppThemePreference.Light, new JsonAppSettingsStore(path).Load().Theme);
    }

    [Fact]
    public void SettingsStorePreservesValidFieldsWhenSomeFieldsAreInvalid()
    {
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, "settings.json");
        File.WriteAllText(path, """
            {
              "theme": "Neon",
              "dataAutoRefreshIntervalSeconds": 45,
              "racCommandTimeoutSeconds": "fast",
              "additionalPlatformDirectories": ["D:\\1cv8", 123],
              "lastSectionTag": "processes"
            }
            """, new UTF8Encoding(false));

        var store = new JsonAppSettingsStore(path);
        var loaded = store.Load();

        Assert.NotNull(store.LastLoadWarning);
        Assert.Equal(AppThemePreference.System, loaded.Theme);
        Assert.Equal(45, loaded.DataAutoRefreshIntervalSeconds);
        Assert.Equal(AppSettings.DefaultRacCommandTimeoutSeconds, loaded.RacCommandTimeoutSeconds);
        Assert.Equal([@"D:\1cv8"], loaded.AdditionalPlatformDirectories);
        Assert.Equal("processes", loaded.LastSectionTag);
    }

    [Fact]
    public void SettingsStoreHandlesEmptyFileGracefully()
    {
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, "settings.json");
        File.WriteAllText(path, "   \r\n  ", new UTF8Encoding(false));

        var store = new JsonAppSettingsStore(path);
        var loaded = store.Load();

        Assert.True(loaded.ValueEquals(new AppSettings()));
        Assert.NotNull(store.LastLoadWarning);
    }

    [Fact]
    public async Task ToolInventoryScansAdditionalRootVersionAndBinDirectories()
    {
        var rootStyle = Path.Combine(tempDir, "root", "8.3.27.1000", "bin");
        var versionStyleRoot = Path.Combine(tempDir, "ver");
        var versionStyleBin = Path.Combine(versionStyleRoot, "bin");
        var directBin = Path.Combine(tempDir, "direct");
        Directory.CreateDirectory(rootStyle);
        Directory.CreateDirectory(versionStyleBin);
        Directory.CreateDirectory(directBin);

        var racRoot = Path.Combine(rootStyle, "rac.exe");
        var rasVer = Path.Combine(versionStyleBin, "ras.exe");
        var ragentDirect = Path.Combine(directBin, "ragent.exe");
        File.WriteAllBytes(racRoot, []);
        File.WriteAllBytes(rasVer, []);
        File.WriteAllBytes(ragentDirect, []);

        var inventory = new WindowsOneCAdministrationToolInventory(() =>
        [
            Path.Combine(tempDir, "root"),
            versionStyleRoot,
            directBin,
            Path.Combine(tempDir, "missing-folder")
        ]);

        var tools = await inventory.GetToolsAsync([]);
        var paths = tools.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains(racRoot, paths);
        Assert.Contains(rasVer, paths);
        Assert.Contains(ragentDirect, paths);
    }

    [Fact]
    public async Task PooledRasSessionFactoryUpdatesIdleTtlAndEvictsExpired()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var inner = new StubRasFactory();
        await using var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(10), clock, Timeout.InfiniteTimeSpan);

        var profile = new OneCServerConnectionProfile
        {
            Name = "Local", Host = "localhost", AgentPort = 1540,
            PlatformDirectory = @"C:\1C\bin", PlatformVersion = "8.3.27.2214"
        };

        await using (await pool.OpenAsync(profile, CancellationToken.None)) { }
        Assert.Equal(1, pool.ActivePoolCount);

        clock.Advance(TimeSpan.FromMinutes(5));
        await pool.EvictExpiredAsync();
        Assert.Equal(1, pool.ActivePoolCount);

        Assert.Throws<ArgumentOutOfRangeException>(() => pool.UpdateIdleTtl(TimeSpan.Zero));

        pool.UpdateIdleTtl(TimeSpan.FromMinutes(2));
        Assert.Equal(TimeSpan.FromMinutes(2), pool.IdleTtl);
        await pool.EvictExpiredAsync();
        Assert.Equal(0, pool.ActivePoolCount);
        Assert.True(inner.DisposedCount == 1);
    }

    [Fact]
    public async Task GitHubReleaseCheckerReportsUpdateAvailableAndSendsUserAgent()
    {
        string? capturedUserAgent = null;
        var handler = new StubHttpHandler(req =>
        {
            capturedUserAgent = req.Headers.UserAgent.ToString();
            return JsonResponse(HttpStatusCode.OK, """
                {
                  "tag_name": "v1.4.0",
                  "name": "Release 1.4.0",
                  "html_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.4.0",
                  "published_at": "2026-12-18T08:00:00Z"
                }
                """);
        });
        using var client = new HttpClient(handler);
        var checker = new GitHubReleaseChecker(client, userAgentVersion: "1.2.0");

        var result = await checker.CheckLatestAsync(new Version(1, 2, 0, 0));

        Assert.Equal(GitHubReleaseCheckStatus.UpdateAvailable, result.Status);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("v1.4.0", result.LatestRelease!.TagName);
        Assert.Equal("https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.4.0", result.LatestRelease.ReleaseUrl);
        Assert.Contains("AdminConsoleFor1C/1.2.0", capturedUserAgent);
    }

    [Fact]
    public async Task GitHubReleaseCheckerReportsUpToDateAndHandlesErrors()
    {
        using var sameClient = new HttpClient(new StubHttpHandler(_ => JsonResponse(HttpStatusCode.OK, """
            { "tag_name": "v1.2.0", "html_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.2.0" }
            """)));
        var same = await new GitHubReleaseChecker(sameClient).CheckLatestAsync(new Version(1, 2, 0, 0));
        Assert.Equal(GitHubReleaseCheckStatus.UpToDate, same.Status);
        Assert.False(same.IsUpdateAvailable);

        using var notFoundClient = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var notFound = await new GitHubReleaseChecker(notFoundClient).CheckLatestAsync(new Version(1, 2, 0));
        Assert.Equal(GitHubReleaseCheckStatus.NotFound, notFound.Status);

        using var rateLimitClient = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var limited = await new GitHubReleaseChecker(rateLimitClient).CheckLatestAsync(new Version(1, 2, 0));
        Assert.Equal(GitHubReleaseCheckStatus.Error, limited.Status);

        using var evilUrlClient = new HttpClient(new StubHttpHandler(_ => JsonResponse(HttpStatusCode.OK, """
            { "tag_name": "v9.9.9", "html_url": "https://evil.example/payload.exe" }
            """)));
        var evil = await new GitHubReleaseChecker(evilUrlClient).CheckLatestAsync(new Version(1, 2, 0));
        Assert.Equal(GitHubReleaseCheckStatus.Error, evil.Status);
        Assert.Null(evil.LatestRelease);

        using var traversalUrlClient = new HttpClient(new StubHttpHandler(_ => JsonResponse(HttpStatusCode.OK, """
            { "tag_name": "v9.9.9", "html_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/../../evil/repo" }
            """)));
        var traversal = await new GitHubReleaseChecker(traversalUrlClient).CheckLatestAsync(new Version(1, 2, 0));
        Assert.Equal(GitHubReleaseCheckStatus.Error, traversal.Status);
        Assert.Null(traversal.LatestRelease);

        using var brokenJsonClient = new HttpClient(new StubHttpHandler(_ => JsonResponse(HttpStatusCode.OK, "{broken")));
        var broken = await new GitHubReleaseChecker(brokenJsonClient).CheckLatestAsync(new Version(1, 2, 0));
        Assert.Equal(GitHubReleaseCheckStatus.Error, broken.Status);

        var unknownCurrent = await new GitHubReleaseChecker(sameClient).CheckLatestAsync(null);
        Assert.Equal(GitHubReleaseCheckStatus.UpToDate, unknownCurrent.Status);
        Assert.DoesNotContain("актуальная", unknownCurrent.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(unknownCurrent.LatestRelease);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GitHubReleaseChecker(sameClient).CheckLatestAsync(new Version(1, 2, 0), cts.Token));
    }

    [Theory]
    [InlineData("SRV-ADMIN-01:6540", "localhost", 6540, OneCRasConnectionMode.LocalManaged, 1545, "SRV-ADMIN-01:6540", false)]
    [InlineData("localhost:1540", "127.0.0.1", 1540, OneCRasConnectionMode.LocalManaged, 1545, "SRV-ADMIN-01:1540", false)]
    [InlineData("srv-1c:1540", "srv-1c", 1540, OneCRasConnectionMode.LocalManaged, 1545, "srv-1c:1540", false)]
    [InlineData("Прод УТ", "srv-1c", 1540, OneCRasConnectionMode.LocalManaged, 1545, "Прод УТ (srv-1c:1540)", true)]
    [InlineData("Linux RAS", "linux", 1540, OneCRasConnectionMode.RemoteServer, 1545, "Linux RAS (linux:1545)", true)]
    [InlineData("linux:1545", "linux", 1540, OneCRasConnectionMode.RemoteServer, 1545, "linux:1545", false)]
    [InlineData("linux:1540", "linux", 1540, OneCRasConnectionMode.RemoteServer, 1545, "linux:1540 (linux:1545)", true)]
    [InlineData("   ", "srv-1c", 1540, OneCRasConnectionMode.LocalManaged, 1545, "srv-1c:1540", true)]
    public void ServerCellTextOmitsDuplicateEndpointAddress(
        string name, string host, int agentPort, OneCRasConnectionMode mode, int rasPort, string expectedText, bool expectedDistinct)
    {
        var profile = new OneCServerConnectionProfile
        {
            Name = name,
            Host = host,
            AgentPort = agentPort,
            RasMode = mode,
            RasPort = rasPort,
            PlatformDirectory = @"C:\1C\bin",
            PlatformVersion = "8.3.27.2214"
        };

        var display = ServerConnectionPresentation.DisplayName(profile, "SRV-ADMIN-01");
        Assert.Equal(expectedDistinct, ServerConnectionPresentation.HasDistinctEndpointAddress(display, profile, "SRV-ADMIN-01"));
        Assert.Equal(expectedText, ServerConnectionPresentation.FormatServerCellText(profile, "SRV-ADMIN-01"));
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }

    private sealed class TestTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan delta) => now += delta;
    }

    private sealed class StubRasFactory : IOneCRasSessionFactory
    {
        public int DisposedCount { get; private set; }
        public Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken)
            => Task.FromResult<IOneCRasSession>(new StubSession(this));

        private sealed class StubSession(StubRasFactory owner) : IOneCRasSession, IOneCRasSessionHealth
        {
            public bool IsAlive { get; private set; } = true;
            public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
                => Task.FromResult(string.Empty);
            public ValueTask DisposeAsync()
            {
                if (IsAlive) { IsAlive = false; owner.DisposedCount++; }
                return ValueTask.CompletedTask;
            }
        }
    }
}
