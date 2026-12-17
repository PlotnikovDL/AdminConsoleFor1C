using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Services;

const string Cluster1 = "11111111-1111-1111-1111-111111111111";
const string Cluster2 = "22222222-2222-2222-2222-222222222222";
const string Session1 = "66666666-6666-6666-6666-666666666666";
const string Process1 = "44444444-4444-4444-4444-444444444444";

var passed = 0;
var failed = 0;

await RunAsync("CancelRefresh clears IsLoadingTopology and sets cancelled empty state", CancelRefreshClearsTopologyLoadingAsync);
await RunAsync("TryCancelTopologyLoad cancels standalone topology load and preserves cached topology", TryCancelStandaloneTopologyLoadAsync);
await RunAsync("Second server finishing does not overwrite failed topology empty text", SecondServerPreservesTopologyErrorEmptyTextAsync);
await RunAsync("Switching cluster cancels stale topology load and ignores late response", SwitchingClusterIgnoresStaleTopologyAsync);
await RunAsync("Clusters progressive load, partial failure, search and stopped service", ClustersProgressiveAndPartialFailureAsync);
await RunAsync("Licenses SelectScope resets category and type filters and applies deferred cluster", LicensesSelectScopeResetsFiltersAndDefersClusterAsync);
await RunAsync("Licenses summary stays scoped, duplicates get distinct keys, selection persists", LicensesSummaryDuplicatesAndSelectionAsync);
await RunAsync("Licenses cancel before first response keeps honest empty state", LicensesCancelBeforeFirstResponseAsync);
await RunAsync("OccupiedLicenseRow formats process local license accurately", OccupiedLicenseRowProcessLocalAsync);

Console.WriteLine($"Total: {passed + failed}; passed: {passed}; failed: {failed}");
if (failed > 0) Environment.Exit(1);

async Task RunAsync(string name, Func<Task> scenario)
{
    try
    {
        await scenario();
        passed++;
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {ex.Message}");
    }
}

async Task CancelRefreshClearsTopologyLoadingAsync()
{
    var s1 = Profile("srv-a.example");
    var s2 = Profile("srv-b.example");
    var s2Gate = new TaskCompletionSource<OneCServerClustersSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
    var topoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var topoGate = new TaskCompletionSource<OneCClusterTopology>(TaskCreationOptions.RunContinuationsAsynchronously);

    var (vm, client) = CreateClusters([s1, s2]);
    client.ReadClustersOverride = (p, ct) => p.Id == s1.Id
        ? Task.FromResult(new OneCServerClustersSnapshot([Cluster(Cluster1, "A")], DateTimeOffset.Now))
        : s2Gate.Task.WaitAsync(ct);
    client.ReadTopologyOverride = (_, uuid, ct) =>
    {
        topoStarted.TrySetResult();
        return topoGate.Task.WaitAsync(ct);
    };

    var refreshTask = vm.ActivateAsync();
    await topoStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await WaitUntilAsync(() => vm.IsLoadingTopology && vm.CanCancel);

    vm.CancelRefreshCommand.Execute(null);
    await refreshTask.WaitAsync(TimeSpan.FromSeconds(5));
    await Task.Delay(50);

    Require(!vm.IsLoadingTopology, "IsLoadingTopology stayed true after CancelRefresh");
    Require(!vm.CanCancel, "CanCancel must be false after CancelRefresh finishes");
    Require(vm.ServersEmptyText.Contains("отмен", StringComparison.OrdinalIgnoreCase),
        $"Expected cancelled empty text, got '{vm.ServersEmptyText}'");
}

async Task TryCancelStandaloneTopologyLoadAsync()
{
    var s1 = Profile("srv-a.example");
    var topoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var topoGate = new TaskCompletionSource<OneCClusterTopology>(TaskCreationOptions.RunContinuationsAsynchronously);
    var allowComplete = false;

    var (vm, client) = CreateClusters([s1]);
    client.ReadClustersOverride = (_, _) => Task.FromResult(
        new OneCServerClustersSnapshot([Cluster(Cluster1, "A")], DateTimeOffset.Now));
    client.ReadTopologyOverride = (_, uuid, ct) =>
    {
        if (allowComplete)
            return Task.FromResult(new OneCClusterTopology(uuid, null,
                [new OneCClusterServerInfo { Uuid = "33333333-3333-3333-3333-333333333333", Name = "Srv-A" }],
                [], [], DateTimeOffset.Now));
        topoStarted.TrySetResult();
        return topoGate.Task.WaitAsync(ct);
    };

    await vm.ActivateAsync();
    await topoStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await WaitUntilAsync(() => vm.IsLoadingTopology && !vm.CanCancel);

    Require(vm.TryCancelTopologyLoad(), "TryCancelTopologyLoad must return true while loading");
    Require(!vm.IsLoadingTopology, "IsLoadingTopology must become false immediately on cancel");
    Require(vm.ServersEmptyText.Contains("отмен", StringComparison.OrdinalIgnoreCase),
        $"Expected cancelled empty text, got '{vm.ServersEmptyText}'");
    Require(!vm.TryCancelTopologyLoad(), "Second TryCancelTopologyLoad must return false");

    // Reload successfully to verify cancellation flag clears on subsequent load.
    allowComplete = true;
    await vm.LoadSelectedTopologyAsync(forceRefresh: true);
    Require(vm.HasLoadedTopology && vm.SelectedServers.Count == 1, "Subsequent topology reload must succeed");
}

async Task SecondServerPreservesTopologyErrorEmptyTextAsync()
{
    var s1 = Profile("srv-a.example");
    var s2 = Profile("srv-b.example");
    var s2Gate = new TaskCompletionSource<OneCServerClustersSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

    var (vm, client) = CreateClusters([s1, s2]);
    client.ReadClustersOverride = (p, ct) => p.Id == s1.Id
        ? Task.FromResult(new OneCServerClustersSnapshot([Cluster(Cluster1, "A")], DateTimeOffset.Now))
        : s2Gate.Task.WaitAsync(ct);
    client.ReadTopologyOverride = (_, _, _) => Task.FromException<OneCClusterTopology>(
        new InvalidOperationException("Access denied"));

    var refreshTask = vm.ActivateAsync();
    await WaitUntilAsync(() => vm.HasTopologyError && !vm.IsLoadingTopology);

    var errorEmptyText = vm.ServersEmptyText;
    Require(errorEmptyText.Contains("Не удалось", StringComparison.OrdinalIgnoreCase),
        $"Expected failure empty text, got '{errorEmptyText}'");

    s2Gate.SetResult(new OneCServerClustersSnapshot([Cluster(Cluster2, "B", 2541)], DateTimeOffset.Now));
    await refreshTask.WaitAsync(TimeSpan.FromSeconds(5));

    Require(vm.HasTopologyError, "TopologyError must remain visible for selected cluster");
    Require(vm.ServersEmptyText.Contains("Не удалось", StringComparison.OrdinalIgnoreCase),
        $"Second server completion clobbered error empty text to '{vm.ServersEmptyText}'");
}

async Task SwitchingClusterIgnoresStaleTopologyAsync()
{
    var s1 = Profile("srv-a.example");
    var c1Gate = new TaskCompletionSource<OneCClusterTopology>(TaskCreationOptions.RunContinuationsAsynchronously);
    var c1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    var (vm, client) = CreateClusters([s1]);
    client.ReadClustersOverride = (_, _) => Task.FromResult(new OneCServerClustersSnapshot(
        [Cluster(Cluster1, "A", 1541), Cluster(Cluster2, "B", 2541)], DateTimeOffset.Now));
    client.ReadTopologyOverride = (_, uuid, _) =>
    {
        if (uuid.Equals(Cluster1, StringComparison.OrdinalIgnoreCase))
        {
            c1Started.TrySetResult();
            // Intentionally ignore cancellation token to simulate late response arriving after switch.
            return c1Gate.Task;
        }
        return Task.FromResult(new OneCClusterTopology(
            Cluster2, null,
            [new OneCClusterServerInfo { Uuid = "33333333-3333-3333-3333-333333333333", Name = "Srv-B" }],
            [], [], DateTimeOffset.Now));
    };

    await vm.ActivateAsync();
    await c1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

    vm.SelectedCluster = vm.Clusters.Single(r => r.Cluster.Uuid == Cluster2);
    await WaitUntilAsync(() => vm.HasLoadedTopology && vm.SelectedServers.Count == 1);

    c1Gate.SetResult(new OneCClusterTopology(
        Cluster1, null,
        [new OneCClusterServerInfo { Uuid = "99999999-9999-9999-9999-999999999999", Name = "Stale-A" }],
        [], [], DateTimeOffset.Now));
    await Task.Delay(50);

    Require(vm.SelectedServers.Count == 1 && vm.SelectedServers[0].NameText == "Srv-B",
        "Late response from previous cluster must not overwrite current selection");
}

async Task ClustersProgressiveAndPartialFailureAsync()
{
    var s1 = Profile("srv-a.example");
    var s2 = Profile("srv-b.example");
    var stopped = new OneCServiceInfo
    {
        Name = "StoppedAgent", DisplayName = "Stopped Agent", Kind = OneCServiceKind.ServerAgent,
        State = "Stopped", Status = "OK", ExecutablePath = @"C:\1C\bin\ragent.exe",
        Version = "8.5.1.1529", AgentPort = 1540
    };
    var (vm, client) = CreateClusters([s1, s2], [stopped]);
    var queried = new List<Guid>();
    client.ReadClustersOverride = (p, _) =>
    {
        queried.Add(p.Id);
        if (p.Id == s2.Id) return Task.FromException<OneCServerClustersSnapshot>(new InvalidOperationException("offline"));
        return Task.FromResult(new OneCServerClustersSnapshot([Cluster(Cluster1, "Prod")], DateTimeOffset.Now));
    };
    client.ReadTopologyOverride = (_, uuid, _) => Task.FromResult(new OneCClusterTopology(uuid, null, [], [], [], DateTimeOffset.Now));

    await vm.ActivateAsync();
    Require(queried.Count == 2 && !queried.Contains(vm.Connections.Single(c => c.IsDiscovered).Profile.Id),
        "Stopped discovered service must not be queried");
    Require(vm.Clusters.Count == 1 && vm.Clusters[0].NameText == "Prod", "Healthy cluster must be displayed");
    Require(vm.HasConnectionError && vm.ConnectionErrorSeverity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning,
        "Partial failure must produce warning severity");

    vm.SearchText = "  prod  ";
    Require(vm.Clusters.Count == 1, "Search must trim whitespace and match case-insensitively");
    vm.SearchText = "nope";
    Require(vm.Clusters.Count == 0 && vm.SelectedCluster is null, "Non-matching search clears selection");
    vm.SearchText = string.Empty;
    Require(vm.Clusters.Count == 1 && vm.SelectedCluster is not null, "Clearing search re-selects after emptying");
}

async Task LicensesSelectScopeResetsFiltersAndDefersClusterAsync()
{
    var s1 = Profile("srv-a.example");
    var s2 = Profile("srv-b.example");
    var (vm, client) = CreateLicenses([s1, s2]);
    await vm.LoadAsync();

    // User previously narrowed category/type/search on Licenses page.
    vm.SelectedCategory = vm.CategoryOptions.Single(o => o.Value == OneCLicenseCategoryFilter.Server);
    vm.SelectedType = vm.TypeOptions.Single(o => o.Value == OneCLicenseTypeFilter.Hasp);
    vm.Scope.SearchText = "old-query";

    client.ReadOverride = (p, _) =>
    {
        if (p.Id == s2.Id)
        {
            return Task.FromResult(new OneCServerLicensesSnapshot(
                [
                    new OneCClusterLicensesSnapshot(Cluster(Cluster1, "C1"), [], [ClientLic("soft", "S1")]),
                    new OneCClusterLicensesSnapshot(Cluster(Cluster2, "C2", 2541), [], [ClientLic("soft", "S2")])
                ],
                DateTimeOffset.Now));
        }
        return Task.FromResult(new OneCServerLicensesSnapshot([], DateTimeOffset.Now));
    };

    // Navigate from Clusters -> "Лицензии кластера" for s2 / Cluster2.
    vm.SelectScope(s2.Id, Cluster2);
    await vm.ActivateAsync();

    Require(vm.SelectedCategory?.Value == OneCLicenseCategoryFilter.All,
        $"SelectScope must reset category filter, got {vm.SelectedCategory?.Value}");
    Require(vm.SelectedType?.Value == OneCLicenseTypeFilter.All,
        $"SelectScope must reset type filter, got {vm.SelectedType?.Value}");
    Require(vm.Scope.SearchText == string.Empty, "SelectScope must clear search text");
    Require(vm.Scope.SelectedCluster?.ClusterUuid?.Equals(Cluster2, StringComparison.OrdinalIgnoreCase) == true,
        "Deferred cluster must be selected after snapshot arrives");
    Require(vm.Licenses.Count == 1 && vm.Licenses[0].SeriesText == "S2",
        $"Expected 1 license S2 for Cluster2, got {vm.Licenses.Count}");
}

async Task LicensesSummaryDuplicatesAndSelectionAsync()
{
    var s1 = Profile("srv-a.example");
    var (vm, client) = CreateLicenses([s1]);
    var dup1 = ClientLic("soft", "DUP");
    var dup2 = ClientLic("soft", "DUP");
    var srv = new OneCOccupiedLicenseInfo
    {
        OwnerKind = OneCLicenseOwnerKind.Process,
        ProcessUuid = Process1,
        ProcessHost = "srv-a",
        ProcessPort = 1560,
        Pid = 100,
        LicenseType = "HASP",
        IssuedByServer = true,
        Series = "SRV-1"
    };
    client.ReadOverride = (_, _) => Task.FromResult(new OneCServerLicensesSnapshot(
        [new OneCClusterLicensesSnapshot(Cluster(Cluster1, "C1"), [srv], [dup1, dup2])],
        DateTimeOffset.Now));

    await vm.ActivateAsync();
    Require(vm.Licenses.Count == 3, "Expected 3 licenses");
    var dupKeys = vm.Licenses.Where(l => l.SeriesText == "DUP").Select(l => l.LicenseKey).ToArray();
    Require(dupKeys.Length == 2 && dupKeys[0] != dupKeys[1], "Duplicate licenses must get distinct keys");

    vm.SelectedLicense = vm.Licenses.Single(l => l.SeriesText == "SRV-1");
    vm.SelectedType = vm.TypeOptions.Single(o => o.Value == OneCLicenseTypeFilter.Hasp);
    Require(vm.Licenses.Count == 1 && vm.Summary.TotalCount == 3 && vm.Summary.SoftCount == 2 && vm.Summary.HaspCount == 1,
        "Summary must stay scoped to server+cluster regardless of type filter");

    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.SelectedLicense?.SeriesText == "SRV-1", "SelectedLicense must persist across refresh");

    vm.SelectedType = vm.TypeOptions.Single(o => o.Value == OneCLicenseTypeFilter.Soft);
    Require(vm.SelectedLicense is null, "SelectedLicense must clear when filtered out");
}

async Task LicensesCancelBeforeFirstResponseAsync()
{
    var s1 = Profile("srv-a.example");
    var gate = new TaskCompletionSource<OneCServerLicensesSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
    var (vm, client) = CreateLicenses([s1]);
    client.ReadOverride = (_, ct) => gate.Task.WaitAsync(ct);

    var task = vm.ActivateAsync();
    await WaitUntilAsync(() => vm.CanCancel);
    vm.CancelRefreshCommand.Execute(null);
    await task.WaitAsync(TimeSpan.FromSeconds(5));

    Require(!vm.EmptyStateText.Contains("нет занятых лицензий", StringComparison.OrdinalIgnoreCase),
        $"Cancel before first response must not claim empty licenses: '{vm.EmptyStateText}'");
}

Task OccupiedLicenseRowProcessLocalAsync()
{
    var row = new OccupiedLicenseRow(
        Profile("srv-a.example"),
        Cluster(Cluster1, "C1"),
        new OneCOccupiedLicenseInfo
        {
            OwnerKind = OneCLicenseOwnerKind.Process,
            ProcessUuid = Process1,
            LicenseType = "soft",
            IssuedByServer = false,
            Series = "LOC-1"
        },
        0);
    Require(!row.IssuedByText.Contains("Клиент", StringComparison.OrdinalIgnoreCase)
        && !row.IssuedByDetailText.Contains("клиент", StringComparison.OrdinalIgnoreCase),
        $"Process license with IssuedByServer=false must not say client: '{row.IssuedByText}' / '{row.IssuedByDetailText}'");
    return Task.CompletedTask;
}

static void Require(bool condition, string failure)
{
    if (!condition) throw new InvalidOperationException(failure);
}

static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 5000)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    while (!predicate())
    {
        if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Condition timed out.");
        await Task.Delay(15);
    }
}

static OneCServerConnectionProfile Profile(string host) => new()
{
    Id = Guid.NewGuid(),
    Name = host,
    Host = host,
    PlatformDirectory = @"C:\1C\bin",
    PlatformVersion = "8.5.1.1529"
};

static OneCClusterInfo Cluster(string uuid, string name, int port = 1541) => new()
{
    Uuid = uuid,
    Name = name,
    Host = "srv.example",
    Port = port
};

static OneCOccupiedLicenseInfo ClientLic(string type, string series) => new()
{
    OwnerKind = OneCLicenseOwnerKind.Session,
    SessionUuid = Session1,
    UserName = "demo-user",
    LicenseType = type,
    IssuedByServer = true,
    Series = series
};

static (ClustersPageViewModel, FakeClusterClient) CreateClusters(
    IReadOnlyList<OneCServerConnectionProfile> profiles,
    IReadOnlyList<OneCServiceInfo>? services = null)
{
    var client = new FakeClusterClient();
    var registry = new ServerConnectionRegistry(
        new FakeStore(profiles),
        new LocalServerConnectionCatalog(new FakeInventory { Services = services ?? [] }, Environment.MachineName),
        NullOneCCredentialStore.Instance,
        new OneCClusterSnapshotCache());
    return (new ClustersPageViewModel(client, new OneCClusterInventoryReader(client), registry), client);
}

static (LicensesPageViewModel, FakeLicenseClient) CreateLicenses(
    IReadOnlyList<OneCServerConnectionProfile> profiles,
    IReadOnlyList<OneCServiceInfo>? services = null)
{
    var client = new FakeLicenseClient();
    var registry = new ServerConnectionRegistry(
        new FakeStore(profiles),
        new LocalServerConnectionCatalog(new FakeInventory { Services = services ?? [] }, Environment.MachineName),
        NullOneCCredentialStore.Instance,
        new OneCClusterSnapshotCache());
    return (new LicensesPageViewModel(new OneCLicenseInventoryReader(client), registry), client);
}

sealed class FakeClusterClient : IOneCClusterClient
{
    public Func<OneCServerConnectionProfile, CancellationToken, Task<OneCServerClustersSnapshot>>? ReadClustersOverride { get; set; }
    public Func<OneCServerConnectionProfile, string, CancellationToken, Task<OneCClusterTopology>>? ReadTopologyOverride { get; set; }

    public Task<OneCServerClustersSnapshot> ReadClustersAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
        => ReadClustersOverride?.Invoke(profile, cancellationToken)
            ?? Task.FromResult(new OneCServerClustersSnapshot([], DateTimeOffset.Now));

    public Task<OneCClusterTopology> ReadClusterTopologyAsync(OneCServerConnectionProfile profile, string clusterUuid, string? password, CancellationToken cancellationToken = default)
        => ReadTopologyOverride?.Invoke(profile, clusterUuid, cancellationToken)
            ?? Task.FromResult(new OneCClusterTopology(clusterUuid, null, [], [], [], DateTimeOffset.Now));
}

sealed class FakeLicenseClient : IOneCLicenseClient
{
    public Func<OneCServerConnectionProfile, CancellationToken, Task<OneCServerLicensesSnapshot>>? ReadOverride { get; set; }

    public Task<OneCServerLicensesSnapshot> ReadAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
        => ReadOverride?.Invoke(profile, cancellationToken)
            ?? Task.FromResult(new OneCServerLicensesSnapshot([], DateTimeOffset.Now));
}

sealed class FakeInventory : IOneCServiceInventory
{
    public IReadOnlyList<OneCServiceInfo> Services { get; set; } = [];
    public Task<IReadOnlyList<OneCServiceInfo>> GetServicesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Services);
}

sealed class FakeStore(IReadOnlyList<OneCServerConnectionProfile> profiles) : IOneCServerConnectionStore
{
    public Task<IReadOnlyList<OneCServerConnectionProfile>> LoadAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(profiles);
    public Task SaveAsync(IReadOnlyList<OneCServerConnectionProfile> value, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
