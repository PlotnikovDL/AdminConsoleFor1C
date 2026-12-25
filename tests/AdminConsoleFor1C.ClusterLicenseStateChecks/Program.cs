using System.Collections.Specialized;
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
await RunAsync("Licenses default tab is Available with correlated developer and HASP rows", LicensesAvailableTabCorrelationAsync);
await RunAsync("ShowOccupiedForSelected switches tab, filters by pool and clears cleanly", LicensesShowOccupiedFiltersByPoolAsync);
await RunAsync("Available tab filters preserve scoped summary and selection across refresh", LicensesAvailableFiltersAndSelectionAsync);
await RunAsync("Local inventory warnings surface and cancel keeps honest available empty state", LicensesLocalWarningsAndCancelAsync);
await RunAsync("Available tab refresh and errors respect active source filter and HASP combined tooltip is honest", LicensesAvailableScopeRefreshAndHaspTooltipAsync);
await RunAsync("Licenses details panes stay closed on selection and follow per-tab toggle state", LicensesDetailsPaneToggleBehaviorAsync);
await RunAsync("ClusterProcessRow exposes accents for unused and non-running processes", ClusterProcessRowTonesAsync);
await RunAsync("Clusters refresh and RemoveConnectionByIdAsync avoid Reset flicker and keep topology visible", ClustersRefreshNoResetAndRemoveByIdAsync);

Console.WriteLine($"Total: {passed + failed}; passed: {passed}; failed: {failed}");
if (failed > 0) Environment.Exit(1);

Task ClusterProcessRowTonesAsync()
{
    var runningUsed = new ClusterProcessRow(new OneCWorkingProcessInfo { Uuid = "1", TurnedOn = true, Running = true, Use = "used" });
    var runningUnused = new ClusterProcessRow(new OneCWorkingProcessInfo { Uuid = "2", TurnedOn = true, Running = true, Use = "unused" });
    var stopped = new ClusterProcessRow(new OneCWorkingProcessInfo { Uuid = "3", TurnedOn = true, Running = false, Use = "not-used" });
    var disabled = new ClusterProcessRow(new OneCWorkingProcessInfo { Uuid = "4", TurnedOn = false, Running = true, Use = "used" });

    if (runningUsed.StateTone != TableCellTone.Default || runningUsed.UseTone != TableCellTone.Default)
        throw new InvalidOperationException("Running/used process should have default tones");
    if (runningUnused.UseTone != TableCellTone.Attention || runningUnused.StateTone != TableCellTone.Default)
        throw new InvalidOperationException("Unused process should have Attention UseTone");
    if (stopped.StateTone != TableCellTone.Critical || stopped.UseTone != TableCellTone.Attention)
        throw new InvalidOperationException("Stopped/not-used process should have Critical/Attention tones");
    if (disabled.StateTone != TableCellTone.Critical)
        throw new InvalidOperationException("Turned-off process should have Critical StateTone");
    return Task.CompletedTask;
}

async Task ClustersRefreshNoResetAndRemoveByIdAsync()
{
    var okServer = Profile("srv-ok.example");
    var badServer = Profile("srv-down.example");
    var (vm, client) = CreateClusters([okServer, badServer]);
    client.ReadClustersOverride = (p, _) => p.Id == okServer.Id
        ? Task.FromResult(new OneCServerClustersSnapshot([Cluster(Cluster1, "Local")], DateTimeOffset.Now))
        : Task.FromException<OneCServerClustersSnapshot>(new InvalidOperationException("Connect timeout"));
    client.ReadTopologyOverride = (_, uuid, _) => Task.FromResult(new OneCClusterTopology(
        uuid,
        Cluster(uuid, "Local"),
        [new OneCClusterServerInfo { Uuid = "33333333-3333-3333-3333-333333333333", Name = "Srv-1", AgentHost = "srv-ok", AgentPort = 1540 }],
        [new OneCClusterManagerInfo { Uuid = "44444444-4444-4444-4444-444444444444", Host = "srv-ok", Port = 1541 }],
        [new OneCWorkingProcessInfo { Uuid = Process1, Host = "srv-ok", Port = 1560, TurnedOn = true, Running = true }],
        DateTimeOffset.Now));

    await vm.ActivateAsync();
    await WaitUntilAsync(() => vm.HasLoadedTopology && !vm.IsLoadingTopology);
    Require(vm.Clusters.Count == 1 && vm.SelectedServers.Count == 1 && vm.HasConnectionError,
        "Expected 1 connected cluster with topology and 1 failing server");

    var initialClusterRow = vm.Clusters[0];
    var initialServerRow = vm.SelectedServers[0];
    var clusterEvents = new List<NotifyCollectionChangedAction>();
    var topologyEvents = new List<NotifyCollectionChangedAction>();
    vm.Clusters.CollectionChanged += (_, e) => clusterEvents.Add(e.Action);
    vm.SelectedServers.CollectionChanged += (_, e) => topologyEvents.Add(e.Action);

    // Refresh again with identical server data: zero Reset or Replace events on clusters and topology.
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    await WaitUntilAsync(() => !vm.IsLoadingTopology);
    Require(clusterEvents.Count == 0 && ReferenceEquals(initialClusterRow, vm.Clusters[0]),
        $"Unchanged clusters refresh emitted events: [{string.Join(", ", clusterEvents)}]");
    Require(topologyEvents.Count == 0 && ReferenceEquals(initialServerRow, vm.SelectedServers[0]),
        $"Unchanged topology refresh emitted events: [{string.Join(", ", topologyEvents)}]");

    // Remove the failing unselected server directly while ConnectionFilter is All.
    Require(vm.ConnectionFilter?.Id is null, "ConnectionFilter should be All");
    await vm.RemoveConnectionByIdAsync(badServer.Id);
    Require(!vm.HasConnectionError && vm.Connections.Count == 1,
        "Removing failing server by ID should clear error without needing to select it in filter");
    Require(clusterEvents.Count == 0 && ReferenceEquals(initialClusterRow, vm.Clusters[0]),
        "Removing another server must not reset surviving cluster rows");
}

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
    await WaitUntilAsync(() => !vm.IsLoadingTopology && !vm.CanCancel);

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
    await PauseAsync(50);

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

async Task LicensesAvailableTabCorrelationAsync()
{
    var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    var localProfile = Profile("localhost");
    var remoteProfile = Profile("srv-linux.example");
    Require(OneCSoftwareLicenseParser.TryParse(
        @"C:\ProgramData\1C\licenses\dev-demo.lic",
        """
        Регистрационный номер: DEV-101
        Тип лицензии: для разработчиков
        Наименование продукта: 1С:Предприятие 8.3. Версия для разработчиков
        Срок действия: 10.06.2026 12:00:00 (UTC)
        Количество пользователей: 2
        """,
        out var devLic), "Test .lic must parse");

    var localInv = new FakeLocalLicenseInventory
    {
        ReadOverride = _ => Task.FromResult(new OneCLocalLicenseInventorySnapshot(
            [devLic!],
            OneCHaspServiceState.Running,
            true,
            null,
            [new OneCHaspDeviceInfo { HaspId = "88001", VendorId = "71393", Model = "Sentinel HL Pro", IsLocal = true }],
            [new OneCHaspFeatureInfo { HaspId = "88001", FeatureId = "0", VendorId = "71393", CountMode = "Station", LoginLimit = -1, LoginCount = 0, IsPerpetual = true, IsLocal = true }],
            [],
            [],
            now))
    };

    var (vm, client) = CreateLicenses([localProfile, remoteProfile], localInventory: localInv, machineName: "DEMO-PC", clock: () => now);
    Require(vm.SelectedTab == OneCLicenseTab.Available, "Default tab must be Available");

    client.ReadOverride = (p, _) =>
    {
        if (p.Id == localProfile.Id)
        {
            return Task.FromResult(new OneCServerLicensesSnapshot(
                [new OneCClusterLicensesSnapshot(
                    Cluster(Cluster1, "Local"),
                    [new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Process, ProcessUuid = Process1, LicenseType = "soft", LicenseFile = "file://C:/ProgramData/1C/licenses/DEV-DEMO.LIC" }],
                    [new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, SessionUuid = Session1, UserName = "u1", LicenseType = "soft", LicenseFile = "file://C:/ProgramData/1C/licenses/dev-demo.lic" }])],
                now));
        }
        return Task.FromResult(new OneCServerLicensesSnapshot(
            [new OneCClusterLicensesSnapshot(
                Cluster(Cluster2, "Linux"),
                [],
                [new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, SessionUuid = Session1, UserName = "u2", LicenseType = "soft", LicenseFile = "file:///var/1C/licenses/prod-10.lic", MaxUsersAll = 10, Series = "REM-10" }])],
            now));
    };

    await vm.ActivateAsync();
    Require(vm.AvailableLicenses.Count == 3, $"Expected 3 pools, got {vm.AvailableLicenses.Count}");

    var devRow = vm.AvailableLicenses.Single(r => r.SeriesText == "DEV-101");
    Require(devRow.TotalText == "2", $"Expected TotalText 2, got '{devRow.TotalText}'");
    Require(devRow.OccupiedText == "1 кл. (+1 серв.)", $"Expected '1 кл. (+1 серв.)', got '{devRow.OccupiedText}'");
    Require(devRow.RemainingText == "1", $"Expected RemainingText 1, got '{devRow.RemainingText}'");
    Require(devRow.ExpirationState == OneCLicenseExpirationState.ExpiringSoon, "Developer license must be ExpiringSoon");

    var haspRow = vm.AvailableLicenses.Single(r => r.SeriesText == "88001");
    Require(haspRow.TotalText == "1 ПК" && haspRow.RemainingText == "1 ПК", $"Expected 1 ПК, got '{haspRow.TotalText}' / '{haspRow.RemainingText}'");
    Require(haspRow.HaspVendorText == "1С (71393)", $"Expected '1С (71393)', got '{haspRow.HaspVendorText}'");
    Require(haspRow.ExpirationStatusText == "Бессрочная", $"Expected 'Бессрочная', got '{haspRow.ExpirationStatusText}'");

    var remoteRow = vm.AvailableLicenses.Single(r => r.SeriesText == "REM-10");
    Require(remoteRow.TotalText == "10" && remoteRow.OccupiedText == "1" && remoteRow.RemainingText == "9", "Remote pool counts mismatch");
    Require(vm.AvailableSummary.TotalSeatsText == "12 (+1 ПК)", $"Unexpected summary total '{vm.AvailableSummary.TotalSeatsText}'");
    Require(vm.AvailableSummary.RemainingSeatsText == "10 (+1 ПК)", $"Unexpected summary remaining '{vm.AvailableSummary.RemainingSeatsText}'");
}

async Task LicensesShowOccupiedFiltersByPoolAsync()
{
    var localProfile = Profile("localhost");
    var localInv = new FakeLocalLicenseInventory
    {
        ReadOverride = _ => Task.FromResult(new OneCLocalLicenseInventorySnapshot(
            [],
            OneCHaspServiceState.Running,
            true,
            null,
            [new OneCHaspDeviceInfo { HaspId = "99001", VendorId = "71393", Model = "Sentinel HL Pro", IsLocal = true }],
            [new OneCHaspFeatureInfo { HaspId = "99001", FeatureId = "0", VendorId = "71393", CountMode = "Station", LoginLimit = -1, LoginCount = 0, IsPerpetual = true, IsLocal = true }],
            [],
            [],
            DateTimeOffset.Now))
    };

    var (vm, client) = CreateLicenses([localProfile], localInventory: localInv, machineName: "DEMO-PC");
    client.ReadOverride = (_, _) => Task.FromResult(new OneCServerLicensesSnapshot(
        [new OneCClusterLicensesSnapshot(
            Cluster(Cluster1, "Local"),
            [],
            [
                // HASP matched by Net=false even though rac Series ("ORGL8") differs from HaspId ("99001").
                new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, SessionUuid = Session1, UserName = "hasp-user", LicenseType = "HASP", Net = false, Series = "ORGL8" },
                new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, SessionUuid = "77777777-7777-7777-7777-777777777777", UserName = "soft-user", LicenseType = "soft", Series = "SOFT-1" }
            ])],
        DateTimeOffset.Now));

    await vm.ActivateAsync();
    var haspRow = vm.AvailableLicenses.Single(r => r.SeriesText == "99001");
    vm.SelectedAvailableLicense = haspRow;
    Require(vm.ShowOccupiedForSelectedCommand.CanExecute(null), "ShowOccupiedForSelectedCommand must be enabled");

    vm.ShowOccupiedForSelectedCommand.Execute(null);
    Require(vm.SelectedTab == OneCLicenseTab.Occupied, "Command must switch to Occupied tab");
    Require(vm.HasActivePoolFilter, "ActivePoolFilter must be set");
    Require(vm.Licenses.Count == 1 && vm.Licenses[0].UserNameText == "hasp-user",
        $"Expected only hasp-user in filtered Occupied tab, got {vm.Licenses.Count}");

    vm.ClearPoolFilterCommand.Execute(null);
    Require(!vm.HasActivePoolFilter && vm.Licenses.Count == 2, "Clearing pool filter must restore all occupied licenses");
}

async Task LicensesAvailableFiltersAndSelectionAsync()
{
    var localProfile = Profile("localhost");
    var remoteProfile = Profile("srv-b.example");
    Require(OneCSoftwareLicenseParser.TryParse(
        @"C:\ProgramData\1C\licenses\a.lic",
        "Регистрационный номер: LOC-A\nТип лицензии: клиентская\nНаименование продукта: Alpha\nКоличество пользователей: 5\n",
        out var softLic), "Test .lic must parse");

    var localInv = new FakeLocalLicenseInventory
    {
        ReadOverride = _ => Task.FromResult(OneCLocalLicenseInventorySnapshot.Empty with
        {
            SoftwareLicenses = [softLic!],
            HaspServiceState = OneCHaspServiceState.Disabled,
            HaspPnpDevices = [new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = "P1" }]
        })
    };

    var (vm, client) = CreateLicenses([localProfile, remoteProfile], localInventory: localInv, machineName: "DEMO-PC");
    client.ReadOverride = (p, _) => p.Id == remoteProfile.Id
        ? Task.FromResult(new OneCServerLicensesSnapshot(
            [new OneCClusterLicensesSnapshot(Cluster(Cluster1, "B"), [], [new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, SessionUuid = Session1, LicenseType = "soft", MaxUsersAll = 3, Series = "REM-B" }])],
            DateTimeOffset.Now))
        : Task.FromResult(new OneCServerLicensesSnapshot([], DateTimeOffset.Now));

    await vm.ActivateAsync();
    Require(vm.AvailableLicenses.Count == 3, "Expected 3 pools total");

    vm.SelectedAvailableLicense = vm.AvailableLicenses.Single(r => r.SeriesText == "LOC-A");
    vm.SelectedAvailableSource = vm.AvailableSourceOptions.Single(o => o.IsLocalOnly);
    Require(vm.AvailableLicenses.Count == 2 && vm.AvailableSummary.SoftPoolCount == 1 && vm.AvailableSummary.HaspPoolCount == 1,
        "Local source filter must scope both list and summary");

    vm.AvailableSelectedType = vm.TypeOptions.Single(o => o.Value == OneCLicenseTypeFilter.Soft);
    Require(vm.AvailableLicenses.Count == 1 && vm.AvailableSummary.HaspPoolCount == 1,
        "Type filter must not narrow scoped AvailableSummary");

    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.SelectedAvailableLicense?.SeriesText == "LOC-A", "SelectedAvailableLicense must persist across refresh");

    vm.ShowOccupiedForSelectedCommand.Execute(null);
    Require(vm.Licenses.Count == 0 && vm.EmptyStateText.Contains("выбранной лицензии", StringComparison.OrdinalIgnoreCase),
        $"Expected honest empty state for zero-occupied pool filter, got '{vm.EmptyStateText}'");
}

async Task LicensesLocalWarningsAndCancelAsync()
{
    var gate = new TaskCompletionSource<OneCLocalLicenseInventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
    var localInv = new FakeLocalLicenseInventory { ReadOverride = ct => gate.Task.WaitAsync(ct) };
    var (vm, _) = CreateLicenses([], localInventory: localInv);

    var task = vm.ActivateAsync();
    await WaitUntilAsync(() => vm.CanCancel);
    vm.CancelRefreshCommand.Execute(null);
    await task.WaitAsync(TimeSpan.FromSeconds(5));

    Require(vm.AvailableEmptyStateText.Contains("отмен", StringComparison.OrdinalIgnoreCase),
        $"Expected cancelled empty state, got '{vm.AvailableEmptyStateText}'");

    localInv.ReadOverride = _ => Task.FromResult(OneCLocalLicenseInventorySnapshot.Empty with
    {
        HaspServiceState = OneCHaspServiceState.Disabled,
        Warnings = ["Обнаружен USB-ключ HASP, но служба hasplms отключена."]
    });
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.HasLocalWarning && vm.LocalWarnings.Contains("отключена", StringComparison.OrdinalIgnoreCase),
        "Local warning must surface on ViewModel");
}

async Task LicensesAvailableScopeRefreshAndHaspTooltipAsync()
{
    var localProfile = Profile("localhost");
    var remoteProfile = Profile("srv-fail.example");
    var netDev = new OneCHaspDeviceInfo { HaspId = "77001", VendorId = "71393", Model = "Sentinel HL Net", IsLocal = true };
    var netFeat = new OneCHaspFeatureInfo { HaspId = "77001", FeatureId = "0", VendorId = "71393", AccessMode = "Net", CountMode = "Station", LoginLimit = 10, LoginCount = 0, IsPerpetual = true, IsLocal = true };

    var failLocal = true;
    var localInv = new FakeLocalLicenseInventory
    {
        ReadOverride = _ => failLocal
            ? Task.FromException<OneCLocalLicenseInventorySnapshot>(new InvalidOperationException("boom"))
            : Task.FromResult(OneCLocalLicenseInventorySnapshot.Empty with
            {
                HaspServiceState = OneCHaspServiceState.Running,
                HaspAccReachable = true,
                HaspDevices = [netDev],
                HaspFeatures = [netFeat]
            })
    };

    var queried = new List<Guid>();
    var (vm, client) = CreateLicenses([localProfile, remoteProfile], localInventory: localInv, machineName: "DEMO-PC");
    client.ReadOverride = (p, _) =>
    {
        queried.Add(p.Id);
        if (p.Id == remoteProfile.Id)
            return Task.FromException<OneCServerLicensesSnapshot>(new InvalidOperationException("unreachable"));
        return Task.FromResult(new OneCServerLicensesSnapshot(
            [new OneCClusterLicensesSnapshot(
                Cluster(Cluster1, "Local"),
                [new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Process, ProcessUuid = Process1, LicenseType = "HASP", Net = true, MaxUsersAll = 10 }],
                [new OneCOccupiedLicenseInfo { OwnerKind = OneCLicenseOwnerKind.Session, SessionUuid = Session1, LicenseType = "HASP", Net = true, MaxUsersAll = 10 }])],
            DateTimeOffset.Now));
    };

    await vm.ActivateAsync();
    Require(vm.AvailableEmptyStateText.Contains("Не удалось", StringComparison.OrdinalIgnoreCase),
        $"Expected error empty state after initial local failure, got '{vm.AvailableEmptyStateText}'");

    // Simulate navigating from Clusters to remoteProfile (sets Scope to remoteProfile and switches to Occupied).
    failLocal = false;
    vm.SelectScope(remoteProfile.Id, null);
    Require(vm.HasConnectionError, "Occupied tab scoped to failing remote server must report error");

    // Switch back to Available with Local source filter: error banner hides remote error and RefreshScope queries ONLY local server.
    vm.SelectedTab = OneCLicenseTab.Available;
    vm.SelectedAvailableSource = vm.AvailableSourceOptions.Single(o => o.IsLocalOnly);
    Require(!vm.HasConnectionError, "Available tab filtered to Local must not show remote server error");

    queried.Clear();
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(queried.Count == 1 && queried[0] == localProfile.Id,
        $"Expected RefreshScope on Local to query only localProfile, got {queried.Count}");

    // Switch to All sources on Available tab: RefreshScope must query BOTH servers even though hidden Scope is remoteProfile.
    vm.SelectedAvailableSource = LicenseSourceOption.All;
    queried.Clear();
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(queried.Count == 2 && queried.Contains(localProfile.Id) && queried.Contains(remoteProfile.Id),
        $"Expected RefreshScope on All to query both servers, got {queried.Count}");

    // Combined local HASP pool subtracts both client and server (10 - 2 = 8); tooltip must NOT say only client seats count.
    var haspRow = vm.AvailableLicenses.Single(r => r.SeriesText == "77001");
    Require(haspRow.RemainingText == "8", $"Expected remaining 8, got '{haspRow.RemainingText}'");
    Require(!haspRow.OccupiedTooltip.Contains("только клиентские", StringComparison.OrdinalIgnoreCase),
        $"Combined HASP tooltip must not contradict remaining math: '{haspRow.OccupiedTooltip}'");

    // ShowOccupiedForPool should rebuild the list only once.
    var rebuilds = 0;
    vm.LicensesRebuilt += (_, _) => rebuilds++;
    vm.ShowOccupiedForPool(haspRow);
    Require(rebuilds == 1, $"Expected single rebuild on ShowOccupiedForPool, got {rebuilds}");
}

async Task LicensesDetailsPaneToggleBehaviorAsync()
{
    var srv = Profile("lic-srv.example");
    var (vm, client) = CreateLicenses([srv]);
    client.ReadOverride = (_, _) => Task.FromResult(new OneCServerLicensesSnapshot(
        [new OneCClusterLicensesSnapshot(
            Cluster(Cluster1, "C1"),
            [],
            [ClientLic("SOFT", "SER-1"), ClientLic("SOFT", "SER-2")])],
        DateTimeOffset.Now));
    await vm.ActivateAsync();

    var availRow = vm.AvailableLicenses[0];
    vm.SelectedAvailableLicense = availRow;
    Require(!vm.ShowAvailableDetailsPane && !vm.IsActiveDetailsPaneOpen && vm.CanToggleDetailsPane,
        "Selecting an available license must not auto-open details pane");

    vm.IsActiveDetailsPaneOpen = true;
    Require(vm.ShowAvailableDetailsPane && vm.IsActiveDetailsPaneOpen,
        "Toggling active details pane on must open Available details pane");

    // Switching to Occupied tab reflects Occupied tab's own closed state until opened.
    vm.SelectedTab = OneCLicenseTab.Occupied;
    Require(!vm.IsActiveDetailsPaneOpen && !vm.CanToggleDetailsPane,
        "Occupied tab with no selection must report closed and disabled toggle");

    var occ1 = vm.Licenses[0];
    var occ2 = vm.Licenses[1];
    vm.SelectedLicense = occ1;
    Require(!vm.ShowOccupiedDetailsPane && vm.CanToggleDetailsPane,
        "Selecting an occupied license must not auto-open details pane");

    vm.OpenOccupiedDetails(occ1);
    Require(vm.ShowOccupiedDetailsPane && vm.IsActiveDetailsPaneOpen,
        "OpenOccupiedDetails must open occupied details pane");

    // Switching row while open keeps pane open on the new row.
    vm.SelectedLicense = occ2;
    Require(vm.ShowOccupiedDetailsPane && vm.SelectedLicense?.LicenseKey == occ2.LicenseKey,
        "Switching occupied row while open must keep pane open");

    // Closing pane preserves selection.
    vm.IsOccupiedDetailsPaneOpen = false;
    Require(!vm.ShowOccupiedDetailsPane && vm.SelectedLicense?.LicenseKey == occ2.LicenseKey,
        "Closing occupied details pane must preserve selection");

    // Clearing selection while open closes pane.
    vm.IsActiveDetailsPaneOpen = true;
    vm.SelectedLicense = null;
    Require(!vm.IsOccupiedDetailsPaneOpen && !vm.ShowOccupiedDetailsPane,
        "Clearing selection must close occupied details pane");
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
        await PauseAsync(15);
    }
}

static async Task PauseAsync(int milliseconds)
{
    using var gate = new SemaphoreSlim(0, 1);
    _ = await gate.WaitAsync(milliseconds);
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
    IReadOnlyList<OneCServiceInfo>? services = null,
    IOneCLocalLicenseInventory? localInventory = null,
    string? machineName = null,
    Func<DateTimeOffset>? clock = null)
{
    var client = new FakeLicenseClient();
    var registry = new ServerConnectionRegistry(
        new FakeStore(profiles),
        new LocalServerConnectionCatalog(new FakeInventory { Services = services ?? [] }, machineName ?? Environment.MachineName),
        NullOneCCredentialStore.Instance,
        new OneCClusterSnapshotCache());
    return (new LicensesPageViewModel(new OneCLicenseInventoryReader(client), registry, localInventory, machineName, clock), client);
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

sealed class FakeLocalLicenseInventory : IOneCLocalLicenseInventory
{
    public Func<CancellationToken, Task<OneCLocalLicenseInventorySnapshot>>? ReadOverride { get; set; }

    public Task<OneCLocalLicenseInventorySnapshot> ReadAsync(CancellationToken cancellationToken = default)
        => ReadOverride?.Invoke(cancellationToken) ?? Task.FromResult(OneCLocalLicenseInventorySnapshot.Empty);
}
