using System.Globalization;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Services;

var passed = 0;
var remote = Profile("server.example");
await ProfileLoadAndUnifiedRefreshAsync();
await FailureRetryAsync();
await StoppedServiceAndRecoveryAsync();
await RemovedSelectedServiceAsync();
await PartialEmptySnapshotAsync();
await DuplicateBaseOwnersAsync();
await LiteralAllBaseNameAsync();
await FilterSelectionRefreshAsync();
await UnregisteredSessionBasesAsync();
await FirstActivationReadsAllAsync();
await ScopedReturnRemembersFiltersAsync();
await FailedScopeRecoveryAsync();
await PartialPendingBaseRecoveryAsync();
await CoalescedActivationAsync();
await SharedPendingLoadAsync();
await ActivationWaitsForSaveAsync();
await ClusterOwnerAndReverseSelectionAsync();
await DelayedSingleClusterSelectionAsync();
await MultiClusterAndSingletonSelectionAsync();
await DirectConnectionSelectionAsync();
await ProgressiveLoadingSearchAndCancelAsync();
await CacheHydrationRespectsIncludesSessionsAsync();
await PatchWarningExposedSeparatelyAsync();
await CancelBeforeFirstSessionDoesNotReportEmptyAsync();
await PatchWarningBlocksTerminateAndSearchTrimsAsync();
SessionRowFormatsIdleAndRealRacFields();
SessionRowFormatsSignedMemoryDatesAndRphostEdgeCases();
await QuickFiltersAndDetailsSessionRefreshAsync();
Console.WriteLine($"PASS: {passed} state scenarios; no real service or session operations.");

async Task ProfileLoadAndUnifiedRefreshAsync()
{
    var (vm, client, inventory) = Create([remote]);
    await vm.LoadAsync();
    Require(client.ReadCalls == 0 && vm.Connections.All(c => !c.IsMonitoring && !c.IsConnected), "Load must not connect");
    Require(vm.EmptyStateText.Contains("Обновить"), "Profile-only load must offer the single refresh action");
    await vm.RefreshAllCommand.ExecuteAsync(null);
    vm.SelectedConnection = vm.Connections[0];
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(client.ReadCalls == 2 && vm.Connections[0].IsConnected, "Manual refresh must read even a previously unread profile");
    Require(inventory.ReadCalls == 3, "Each refresh must read the service catalog");
    Pass("Load remains profile-only; unified manual refresh performs the first read");
}

async Task FailureRetryAsync()
{
    var (vm, client, _) = Create([remote]);
    await vm.LoadAsync();
    vm.SelectedConnection = vm.Connections[0];
    var item = vm.SelectedConnection;
    await vm.ConnectSelectedCommand.ExecuteAsync(null);
    var staleRows = vm.Sessions.ToArray();
    Require(item.IsMonitoring && item.IsConnected && item.Snapshot is not null && staleRows.Length == 1, "Explicit connect must start monitoring and expose a successful snapshot");
    client.NextRead = () => throw new InvalidOperationException("RAS unavailable");
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(item.IsMonitoring && !item.IsConnected && item.Snapshot is null && vm.Sessions.Count == 0, "Failed read must remove stale sessions while keeping retries");
    Require(vm.EmptyStateText.Contains("Не удалось") && !vm.EmptyStateText.Contains("Сеансы не найдены"), "Error must not masquerade as an empty session list");
    await vm.TerminateAsync(staleRows, "ignored by fake client");
    Require(client.TerminateCalls == 0, "Rows from a failed snapshot must not be submitted for termination");
    client.NextRead = () => FullSnapshot();
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(client.ReadCalls == 3 && item.IsConnected && item.IsMonitoring && vm.Sessions.Count == 1, "Next automatic refresh must retry a failed monitored server");
    Pass("Failure removes snapshot; retry recovers; stale rows cannot terminate");

}

async Task StoppedServiceAndRecoveryAsync()
{
    var service = Service("Running");
    var (vm, client, inventory) = Create([], [service]);
    await vm.LoadAsync();
    vm.SelectedConnection = vm.Connections.Single();
    var item = vm.SelectedConnection;
    await vm.ConnectSelectedCommand.ExecuteAsync(null);
    Require(client.ReadCalls == 1 && item.IsConnected, "Running local service can be read");
    inventory.Services = [service with { State = "Stopped" }];
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(inventory.ReadCalls == 3 && client.ReadCalls == 1, "Refresh must detect newly stopped local service without a network read");
    Require(item.IsMonitoring && !item.IsConnected && item.Snapshot is null && item.Error!.Contains("«Службы»"), "Stopped local service must clear stale data and explain how to start it");
    inventory.Services = [service];
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(client.ReadCalls == 2 && item.IsConnected && item.IsMonitoring, "Monitoring must resume after the service starts");
    Pass("Catalog refresh detects stopped service without client read and recovers after start");
}

async Task RemovedSelectedServiceAsync()
{
    var (vm, client, inventory) = Create([remote], [Service("Running")]);
    await vm.LoadAsync();
    await vm.ConnectAllCommand.ExecuteAsync(null);
    var discovered = vm.Connections.Single(c => c.IsDiscovered);
    vm.SelectedConnection = discovered;
    var readsBefore = client.ReadCalls;
    inventory.Services = [];
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.Connections.All(c => c.Profile.Id != discovered.Profile.Id), "Removed discovered service must leave the catalog");
    Require(vm.SelectedConnection is null && vm.ConnectionFilter?.Id is null, "Removed selected service must reset selection to All servers");
    Require(client.ReadCalls == readsBefore, "Refresh of a removed selection must not redirect to another server");
    Require(vm.Sessions.Count == 1 && vm.Sessions[0].Profile.Id == remote.Id, "Removed server rows must disappear while other valid snapshots remain");
    Pass("Removed selected discovered service resets selection without reading another server");
}

async Task PartialEmptySnapshotAsync()
{
    var (vm, client, _) = Create([remote]);
    client.NextRead = () => new([new OneCClusterInfo { Uuid = "cluster-1", Name = "Cluster", DetailsMessage = "Session list unavailable" }], DateTimeOffset.Now);
    await vm.LoadAsync();
    vm.SelectedConnection = vm.Connections.Single();
    await vm.ConnectSelectedCommand.ExecuteAsync(null);
    var item = vm.SelectedConnection;
    Require(item.IsConnected && item.IsMonitoring && item.Snapshot is not null && !string.IsNullOrEmpty(item.Error), "Partial response is a connected snapshot with an explicit error");
    Require(vm.Sessions.Count == 0 && vm.EmptyStateText.Contains("неполные") && !vm.EmptyStateText.Contains("Сеансы не найдены"), "Partial zero-session reply must not claim there are no sessions");
    Require(vm.Status.Contains("с ошибками: 1") && item.Status.Contains("Частичные данные"), "Partial response must remain visible in server and page status");
    vm.ConnectionFilter = vm.ConnectionFilters[0];
    Require(vm.EmptyStateText.Contains("неполные"), "All-server scope must also explain the partial reply");
    Pass("Partial snapshot with zero sessions keeps honest connection and empty-state status");
}

async Task DuplicateBaseOwnersAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    client.ReadProfile = _ => new([
        Cluster("shared-cluster", "Same cluster", [Base("same-base", "Accounting")], [Session("first-session", "same-base")]),
        Cluster("other-cluster", "Same cluster", [Base("same-base", "Accounting")], [Session("second-session", "same-base")])
    ], DateTimeOffset.Now);
    await vm.LoadAsync();
    await vm.ConnectAllCommand.ExecuteAsync(null);
    Require(vm.Clusters.Count == 5 && vm.InfobaseFilters.Count == 5 && vm.Sessions.Count == 4, "Same names and UUIDs in different owners must remain four separate choices");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => b.ServerId == second.Id && b.ClusterUuid == "other-cluster");
    Require(vm.Sessions.Count == 1 && vm.Sessions[0].Profile.Id == second.Id && vm.Sessions[0].ClusterUuid == "other-cluster", "Base filter must match server + cluster + base, not its name or UUID alone");
    vm.SelectedCluster = vm.Clusters.Single(c => c.ServerId == remote.Id && c.ClusterUuid == "other-cluster");
    Require(vm.InfobaseFilter!.IsAll && vm.Sessions.Count == 1 && vm.Sessions[0].Profile.Id == remote.Id,
        "Switching to another cluster owner must reset an unavailable base choice");
    Require(vm.InfobaseFilters.Count == 2, "Base options must follow the selected composite cluster");
    Pass("Same base/cluster names and UUIDs stay distinct across servers and clusters");
}

async Task LiteralAllBaseNameAsync()
{
    var (vm, client, _) = Create([remote]);
    client.NextRead = () => new([
        Cluster("cluster", "Cluster", [Base("literal-all", "Все базы"), Base("other", "Other")],
            [Session("literal-session", "literal-all"), Session("other-session", "other")])
    ], DateTimeOffset.Now);
    await vm.LoadAsync();
    await vm.ConnectAllCommand.ExecuteAsync(null);
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => !b.IsAll && b.Name == "Все базы");
    Require(vm.Sessions.Count == 1 && vm.Sessions[0].Session.InfobaseUuid == "literal-all", "A real base named All bases must remain selectable");
    vm.InfobaseFilter = ServerInfobaseFilter.All;
    Require(vm.Sessions.Count == 2, "The explicit All sentinel must include every base");
    Pass("Real base named 'Все базы' is distinct from the All sentinel");
}

async Task FilterSelectionRefreshAsync()
{
    var (vm, client, _) = Create([remote]);
    client.NextRead = () => new([
        Cluster("CLUSTER-1", "Old name", [Base("BASE-1", "Old base")], [Session("session-one", "BASE-1")]),
        Cluster("cluster-2", "Second", [Base("base-2", "Other")], [Session("session-two", "base-2")])
    ], DateTimeOffset.Now);
    await vm.LoadAsync();
    await vm.ConnectAllCommand.ExecuteAsync(null);
    vm.SelectedCluster = vm.Clusters.Single(c => c.ClusterUuid == "CLUSTER-1");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => b.InfobaseUuid == "BASE-1");
    client.NextRead = () => new([
        Cluster("cluster-1", "Renamed", [Base("base-1", "Renamed base")], [Session("session-one", "base-1")]),
        Cluster("cluster-2", "Second", [Base("base-2", "Other")], [Session("session-two", "base-2")])
    ], DateTimeOffset.Now);
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(vm.SelectedCluster!.ServerId == remote.Id && vm.SelectedCluster.Name == "Renamed"
        && vm.InfobaseFilter!.InfobaseUuid == "base-1" && vm.InfobaseFilter.Name == "Renamed base" && vm.Sessions.Count == 1,
        "Refresh must preserve composite selection across name and UUID casing changes");
    client.NextRead = () => new([Cluster("cluster-2", "Second", [Base("base-2", "Other")], [Session("session-two", "base-2")])], DateTimeOffset.Now);
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(vm.SelectedCluster!.IsAll && vm.InfobaseFilter!.IsAll && vm.Sessions.Count == 1,
        "Disappearing cluster and base choices must reset to explicit All sentinels");
    Pass("Composite filter selection survives rename/refresh and resets when stale");
}

async Task UnregisteredSessionBasesAsync()
{
    var (vm, client, _) = Create([remote]);
    client.NextRead = () => new([
        Cluster("cluster", "Cluster", [Base("registered", "Registered")],
            [Session("registered-session", "registered"), Session("orphan-one", "orphan"), Session("orphan-two", "ORPHAN"), Session("unknown", null)])
    ], DateTimeOffset.Now);
    await vm.LoadAsync();
    await vm.ConnectAllCommand.ExecuteAsync(null);
    Require(vm.InfobaseFilters.Count == 4, "Registration, orphan base and unknown base must each have one choice plus All");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => b.InfobaseUuid == "orphan");
    Require(vm.Sessions.Count == 2, "Orphan base choice must match its sessions even without a registration");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => !b.IsAll && b.InfobaseUuid is null);
    Require(vm.Sessions.Count == 1 && vm.Sessions[0].Session.Uuid == "unknown", "Unknown base choice must remain distinct from All");
    Pass("Unregistered and unknown session bases remain selectable without name grouping");
}

async Task FirstActivationReadsAllAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second], [Service("Running")]);
    await vm.ActivateAsync();
    Require(vm.IsLoaded && client.ReadCalls == 3 && vm.Sessions.Count == 3, "First entry must load profiles and read all saved/discovered servers");
    Require(vm.ConnectionFilter?.Id is null && vm.SelectedCluster!.IsAll && vm.InfobaseFilter!.IsAll && vm.SearchText.Length == 0,
        "New ViewModel must begin in the All scope");
    var reads = client.ReadCalls;
    await vm.LoadAsync();
    Require(client.ReadCalls == reads && !vm.IsBusy, "Shared-owner Load must not trigger session reads");
    Pass("First activation automatically reads All; shared-owner Load stays profile-only");
}

async Task ScopedReturnRemembersFiltersAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    client.ReadProfile = _ => ScopeSnapshot();
    await vm.ActivateAsync();
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == second.Id);
    vm.SelectedCluster = vm.Clusters.Single(c => c.ClusterUuid == "cluster-2");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => b.InfobaseUuid == "base-2");
    vm.SearchText = "Test user";
    vm.IsAutoRefreshEnabled = true;
    var reads = client.ReadCalls;
    await vm.ActivateAsync();
    Require(client.ReadCalls == reads + 1 && client.ReadProfiles[^1] == second.Id && vm.Sessions.Count == 1,
        "Returning with a saved server must refresh that server only");
    Require(vm.ConnectionFilter?.Id == second.Id && vm.SelectedCluster!.ClusterUuid == "cluster-2"
        && vm.InfobaseFilter!.InfobaseUuid == "base-2" && vm.SearchText == "Test user" && vm.IsAutoRefreshEnabled,
        "Server/cluster/base/search/auto state must survive a return");
    Pass("Returning refreshes the selected server and preserves every saved filter");

    vm.ConnectionFilter = vm.ConnectionFilters[0];
    reads = client.ReadCalls;
    await vm.ActivateAsync();
    Require(client.ReadCalls == reads + 1 && client.ReadProfiles[^1] == second.Id && vm.ConnectionFilter?.Id is null
        && vm.SelectedCluster!.ServerId == second.Id && vm.Sessions.Count == 1,
        "All-server selection with a specific cluster must refresh that cluster's owner only");
    Pass("Specific cluster determines refresh owner while server filter stays All");

    vm.SelectedCluster = ServerClusterFilter.All;
    reads = client.ReadCalls;
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(client.ReadCalls == reads + 1 && client.ReadProfiles[^1] == second.Id && vm.SelectedCluster.IsAll
        && vm.InfobaseFilter!.ServerId == second.Id && vm.Sessions.Count == 1,
        "Specific base must determine refresh owner when server and cluster filters are All");
    Pass("Specific base determines refresh owner while server and cluster filters stay All");
}

async Task FailedScopeRecoveryAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    client.ReadProfile = _ => ScopeSnapshot();
    await vm.ActivateAsync();
    vm.SelectedCluster = vm.Clusters.Single(c => c.ServerId == remote.Id && c.ClusterUuid == "cluster-2");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => b.InfobaseUuid == "base-2");
    vm.SearchText = "Test user";
    vm.IsAutoRefreshEnabled = true;
    client.ReadProfile = _ => throw new InvalidOperationException("Target unavailable");
    var reads = client.ReadCalls;
    await vm.ActivateAsync();
    Require(client.ReadCalls == reads + 1 && client.ReadProfiles[^1] == remote.Id && vm.Sessions.Count == 0,
        "Failed scoped read must not expose another server's cached rows");
    Require(vm.ConnectionFilter?.Id == remote.Id && vm.SelectedCluster!.ServerId == remote.Id && vm.SelectedCluster.ClusterUuid == "cluster-2"
        && vm.InfobaseFilter!.InfobaseUuid == "base-2" && vm.Clusters.Contains(vm.SelectedCluster) && vm.InfobaseFilters.Contains(vm.InfobaseFilter)
        && vm.SearchText == "Test user" && vm.IsAutoRefreshEnabled,
        "A failed read must retain typed pending options and remembered filters");
    Require(vm.EmptyStateText.Contains("Не удалось"), "Pending options must keep honest error state");
    client.ReadProfile = _ => ScopeSnapshot("Renamed cluster", "Renamed base");
    await vm.ActivateAsync();
    Require(client.ReadCalls == reads + 2 && client.ReadProfiles[^1] == remote.Id && vm.Sessions.Count == 1
        && vm.SelectedCluster!.Name == "Renamed cluster" && vm.InfobaseFilter!.Name == "Renamed base",
        "Recovery must retry the pending owner and restore the same composite filter");
    Pass("Failed scoped entry retains pending filters and recovers without widening reads or rows");
}

async Task PartialPendingBaseRecoveryAsync()
{
    var (vm, client, _) = Create([remote]);
    client.NextRead = () => ScopeSnapshot();
    await vm.ActivateAsync();
    vm.SelectedCluster = vm.Clusters.Single(c => c.ClusterUuid == "cluster-2");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => b.InfobaseUuid == "base-2");
    client.NextRead = () => new([new OneCClusterInfo { Uuid = "cluster-2", Name = "Cluster 2", DetailsMessage = "Infobase list unavailable" }], DateTimeOffset.Now);
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.Connections[0].IsConnected && vm.SelectedCluster!.ClusterUuid == "cluster-2" && vm.InfobaseFilter!.InfobaseUuid == "base-2"
        && vm.InfobaseFilters.Contains(vm.InfobaseFilter) && vm.Sessions.Count == 0 && vm.EmptyStateText.Contains("неполные"),
        "Partial unavailable registration list must retain the pending selected base without rows");
    client.NextRead = () => ScopeSnapshot();
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.InfobaseFilter!.InfobaseUuid == "base-2" && vm.Sessions.Count == 1, "Partial pending base must recover in its original scope");
    Pass("Partial base-list failure retains a pending base and restores it on retry");
}

async Task CoalescedActivationAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    await vm.ActivateAsync();
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == remote.Id);
    var waitingRead = new TaskCompletionSource<OneCServerSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
    var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var pendingReads = 0;
    client.ReadAsyncProfile = _ =>
    {
        if (Interlocked.Increment(ref pendingReads) != 1) return Task.FromResult(FullSnapshot());
        readStarted.SetResult();
        return waitingRead.Task;
    };
    var reads = client.ReadCalls;
    var first = vm.ActivateAsync();
    await readStarted.Task;
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == second.Id);
    var repeated = Enumerable.Range(0, 8).Select(_ => vm.ActivateAsync()).ToArray();
    Require(repeated.All(t => ReferenceEquals(t, first)), "Pending activation calls must share one task");
    await vm.LoadAsync();
    var idle = vm.WaitForIdleAsync();
    Require(vm.IsBusy && !vm.CanEdit && !idle.IsCompleted && !first.IsCompleted && client.ReadCalls == reads + 1,
        "Cached profile loads and idle waits must not clear another operation's busy state");
    waitingRead.SetResult(FullSnapshot());
    await Task.WhenAll(repeated.Append(first));
    await idle;
    Require(pendingReads == 2 && client.ReadCalls == reads + 2 && client.ReadProfiles[^1] == second.Id
        && vm.ConnectionFilter?.Id == second.Id && !vm.IsBusy,
        "Many pending entries must coalesce to one latest-scope retry");
    Pass("Pending entries share one task and queue one latest-scope refresh without clearing busy");
}

async Task SharedPendingLoadAsync()
{
    var second = Profile("second.example");
    var profilesReady = new TaskCompletionSource<IReadOnlyList<OneCServerConnectionProfile>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var store = new FakeStore([remote, second]) { PendingLoad = profilesReady.Task };
    var client = new FakeClient();
    var registry = new ServerConnectionRegistry(store, new(new FakeInventory(), Environment.MachineName));
    var vm = new SessionsPageViewModel(client, registry);
    var firstLoad = vm.LoadAsync();
    var entry = vm.ActivateAsync();
    var repeatLoad = vm.LoadAsync();
    var repeatEntry = vm.ActivateAsync();
    Require(ReferenceEquals(firstLoad, repeatLoad) && ReferenceEquals(entry, repeatEntry) && vm.IsBusy && !vm.IsLoaded,
        "Shared profile loads and first pending entries must coalesce");
    profilesReady.SetResult([remote, second]);
    await Task.WhenAll(firstLoad, repeatLoad, entry, repeatEntry);
    Require(store.LoadCalls == 1 && vm.Connections.Count == 2 && client.ReadCalls == 2 && !vm.IsBusy,
        "A concurrent owner load and page entry must load once and read All once");
    Pass("Shared pending profile load and first activation coalesce without duplicate profiles or reads");
}

async Task ActivationWaitsForSaveAsync()
{
    var saveReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var store = new FakeStore([remote]) { PendingSave = saveReady.Task };
    var client = new FakeClient();
    var registry = new ServerConnectionRegistry(store, new(new FakeInventory(), Environment.MachineName));
    var vm = new SessionsPageViewModel(client, registry);
    await vm.LoadAsync();
    var save = vm.SaveConnectionAsync(remote with { Name = "Saved alias" }, null);
    var entry = vm.ActivateAsync();
    var repeated = Enumerable.Range(0, 4).Select(_ => vm.ActivateAsync()).ToArray();
    Require(vm.IsBusy && !entry.IsCompleted && client.ReadCalls == 0, "Activation must wait behind an active save without clearing its busy state");
    saveReady.SetResult();
    await Task.WhenAll(repeated.Append(entry).Append(save));
    Require(store.SaveCalls == 1 && client.ReadCalls == 1 && vm.Connections.Single().Name == "Saved alias" && !vm.IsBusy,
        "Entries queued before a read starts must coalesce to one refresh of the final saved profile");
    Pass("Activation waits for save and coalesces requests already queued before reading starts");
}

async Task ClusterOwnerAndReverseSelectionAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    client.ReadProfile = _ => new([
        Cluster("shared-cluster", "Same cluster", [Base("same-base", "Same base")], [Session("same-session", "same-base")]),
        Cluster("other-cluster", "Same cluster", [Base("other-base", "Same base")], [Session("other-session", "other-base")])
    ], DateTimeOffset.Now);
    await vm.ActivateAsync();
    var firstChoice = vm.Clusters.Single(c => c.ServerId == remote.Id && c.ClusterUuid == "shared-cluster");
    var secondChoice = vm.Clusters.Single(c => c.ServerId == second.Id && c.ClusterUuid == "shared-cluster");
    var reads = client.ReadCalls;
    vm.SelectedCluster = secondChoice;
    Require(vm.ConnectionFilter?.Id == second.Id && vm.SelectedConnection?.Profile.Id == second.Id
        && vm.Sessions.Count == 1 && vm.Sessions[0].Profile.Id == second.Id,
        "Choosing a concrete cluster must select its owner even when another owner has the same UUID and name");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => !b.IsAll);
    vm.ConnectionFilter = vm.ConnectionFilters[0];
    vm.SelectedCluster = firstChoice;
    Require(vm.ConnectionFilter?.Id == remote.Id && vm.SelectedConnection?.Profile.Id == remote.Id
        && vm.InfobaseFilter!.IsAll && vm.Sessions.Count == 1 && vm.Sessions[0].Profile.Id == remote.Id,
        "Reverse selection must select the other owner and clear an incompatible base without mixing identical UUIDs");

    var selectionNotifications = 0;
    vm.PropertyChanged += (_, change) =>
    {
        if (change.PropertyName is nameof(vm.ConnectionFilter) or nameof(vm.SelectedConnection)
            or nameof(vm.SelectedCluster) or nameof(vm.InfobaseFilter)) selectionNotifications++;
    };
    const int repetitions = 40;
    for (var index = 0; index < repetitions; index++)
    {
        vm.ConnectionFilter = vm.ConnectionFilters[0];
        vm.SelectedCluster = secondChoice;
        Require(vm.ConnectionFilter?.Id == second.Id && vm.Sessions.Single().Profile.Id == second.Id,
            "Repeated second-owner selection must finish in the requested scope");
        vm.ConnectionFilter = vm.ConnectionFilters[0];
        vm.SelectedCluster = firstChoice;
        Require(vm.ConnectionFilter?.Id == remote.Id && vm.Sessions.Single().Profile.Id == remote.Id,
            "Repeated first-owner selection must finish in the requested scope");
    }
    vm.ConnectionFilter = vm.ConnectionFilters[0];
    vm.SelectedCluster = ServerClusterFilter.All;
    vm.InfobaseFilter = ServerInfobaseFilter.All;
    Require(vm.ConnectionFilter?.Id is null && vm.SelectedConnection is null && vm.Sessions.Count == 4,
        "Returning to all explicit sentinels must restore all cached rows");
    Require(selectionNotifications < repetitions * 24 && client.ReadCalls == reads,
        "Selection synchronization must remain bounded and must not launch reads");
    Pass("Concrete cluster selects its owner; reverse and repeated equal-UUID owner switches finish without recursive reads");
}

async Task DelayedSingleClusterSelectionAsync()
{
    var (vm, client, _) = Create([remote]);
    await vm.LoadAsync();
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == remote.Id);
    Require(vm.SelectedConnection?.Profile.Id == remote.Id && vm.SelectedCluster!.IsAll && client.ReadCalls == 0,
        "Selecting an unread server must wait for a confirmed cluster snapshot");
    client.NextRead = () => throw new InvalidOperationException("First read unavailable");
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.ConnectionFilter?.Id == remote.Id && vm.SelectedCluster!.IsAll && !vm.SelectedConnection!.IsConnected,
        "A failed first read must not invent a cluster or lose the selected server");
    client.NextRead = () => FullSnapshot();
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.SelectedCluster!.ServerId == remote.Id && vm.SelectedCluster.ClusterUuid == "cluster-1" && vm.Sessions.Count == 1,
        "The first successful singleton snapshot must complete the original explicit server selection");
    vm.SelectedCluster = ServerClusterFilter.All;
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    await vm.ActivateAsync();
    Require(vm.ConnectionFilter?.Id == remote.Id && vm.SelectedCluster!.IsAll && vm.Sessions.Count == 1,
        "Manual and activation refreshes must keep an explicitly selected All clusters choice");
    var reads = client.ReadCalls;
    vm.ConnectionFilter = vm.ConnectionFilters[0];
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == remote.Id);
    Require(vm.SelectedCluster!.ServerId == remote.Id && vm.SelectedCluster.ClusterUuid == "cluster-1" && client.ReadCalls == reads,
        "A new explicit selection of an already confirmed singleton server must select its sole cluster immediately");
    Pass("Unread singleton server selects its cluster on recovery; explicit All survives manual and activation refreshes");
}

async Task MultiClusterAndSingletonSelectionAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    var firstSnapshot = ScopeSnapshot();
    client.ReadProfile = profile => profile.Id == remote.Id ? firstSnapshot : new([
        Cluster("single-cluster", "Single cluster", [Base("single-base", "Single base")], [Session("single-session", "single-base")])
    ], DateTimeOffset.Now);
    await vm.ActivateAsync();
    var reads = client.ReadCalls;
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == remote.Id);
    Require(vm.SelectedCluster!.IsAll && vm.Sessions.Count == 2,
        "An explicit multi-cluster server choice must not select an arbitrary first cluster");
    vm.SelectedCluster = vm.Clusters.Single(c => c.ClusterUuid == "cluster-2");
    vm.InfobaseFilter = vm.InfobaseFilters.Single(b => b.InfobaseUuid == "base-2");
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == second.Id);
    Require(vm.SelectedCluster!.ServerId == second.Id && vm.SelectedCluster.ClusterUuid == "single-cluster"
        && vm.InfobaseFilter!.IsAll && vm.Sessions.Single().Profile.Id == second.Id,
        "Choosing another singleton server must select its sole cluster and reset an incompatible old base");
    vm.ConnectionFilter = vm.ConnectionFilters.Single(c => c.Id == remote.Id);
    Require(vm.SelectedCluster!.IsAll && vm.InfobaseFilter!.IsAll && vm.Sessions.Count == 2 && client.ReadCalls == reads,
        "Returning to a multi-cluster owner must restore All when the previous cluster belongs elsewhere");
    firstSnapshot = new([Cluster("cluster-1", "Cluster 1", [Base("base-1", "Base 1")], [Session("session-one", "base-1")])], DateTimeOffset.Now);
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(vm.SelectedCluster!.IsAll && vm.Sessions.Count == 1,
        "Ordinary refresh must preserve All when a previously multi-cluster server becomes a singleton");
    Pass("Multi-cluster selection stays All; singleton owner switch selects its cluster and resets incompatible base");
}

async Task DirectConnectionSelectionAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    await vm.LoadAsync();
    vm.SelectedConnection = vm.Connections.Single(c => c.Profile.Id == remote.Id);
    Require(vm.ConnectionFilter?.Id == remote.Id && vm.SelectedCluster!.IsAll,
        "Direct connection selection must synchronize the server filter while its snapshot is unknown");
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(client.ReadCalls == 1 && client.ReadProfiles[^1] == remote.Id && vm.SelectedCluster!.ServerId == remote.Id,
        "Direct unread selection must read only its owner and select that owner's sole cluster");
    vm.SelectedCluster = ServerClusterFilter.All;
    vm.SelectedConnection = vm.Connections.Single(c => c.Profile.Id == second.Id);
    await vm.RefreshScopeCommand.ExecuteAsync(null);
    Require(client.ReadCalls == 2 && client.ReadProfiles[^1] == second.Id && vm.SelectedCluster!.ServerId == second.Id,
        "Direct switching to another unread singleton must synchronize both owner and cluster");
    vm.SelectedConnection = vm.Connections.Single(c => c.Profile.Id == remote.Id);
    Require(vm.ConnectionFilter?.Id == remote.Id && vm.SelectedCluster!.ServerId == remote.Id
        && vm.Sessions.Single().Profile.Id == remote.Id && client.ReadCalls == 2,
        "The direct already-read selection path must choose the correct sole cluster without another read");
    Pass("Direct SelectedConnection path synchronizes owner and selects both unread and cached sole clusters");
}

async Task ProgressiveLoadingSearchAndCancelAsync()
{
    var second = Profile("second.example");
    var (vm, client, _) = Create([remote, second]);
    await vm.LoadAsync();
    var slow = new TaskCompletionSource<OneCServerSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
    var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    vm.Sessions.CollectionChanged += (_, _) =>
    {
        if (vm.Sessions.Count == 2) firstReady.TrySetResult();
    };
    client.ReadAsyncWithToken = (profile, token) =>
    {
        if (profile.Id == remote.Id)
            return Task.FromResult(new OneCServerSessionSnapshot([
                Cluster("c1", "C1", [Base("b1", "B1")], [
                    new OneCSessionInfo { Uuid = "s1", InfobaseUuid = "b1", UserName = "Alice" },
                    new OneCSessionInfo { Uuid = "s2", InfobaseUuid = "b1", UserName = "Bob" }
                ])
            ], DateTimeOffset.Now));
        token.Register(() => slow.TrySetCanceled(token));
        return slow.Task;
    };
    var refresh = vm.RefreshAllCommand.ExecuteAsync(null);
    try
    {
        await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(vm.IsBusy && vm.CanCancel, "Refresh should be busy and cancelable while second server is pending");
        vm.SearchText = "Ali";
        Require(vm.Sessions.Count == 1 && vm.Sessions[0].UserName == "Alice", "Search must filter sessions while refreshing");
        vm.CancelRefreshCommand.Execute(null);
    }
    finally
    {
        slow.TrySetCanceled();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
    }
    Require(!vm.IsBusy && !vm.CanCancel && vm.Message!.Contains("отменено", StringComparison.OrdinalIgnoreCase), "Cancel did not complete cleanly");
    vm.SearchText = "";
    Require(vm.Sessions.Count == 2 && !vm.HasConnectionError, "Already loaded sessions were lost or marked as error on cancel");
    Pass("Progressive session loading, live search and cancel keep already loaded results");
}

async Task CacheHydrationRespectsIncludesSessionsAsync()
{
    var cache = new OneCClusterSnapshotCache();
    cache.Set(remote, [Cluster("c1", "C1", [Base("b1", "B1")], [])], DateTimeOffset.Now, includesSessions: false);
    var client = new FakeClient();
    var registry = new ServerConnectionRegistry(new FakeStore([remote]), new(new FakeInventory(), Environment.MachineName), NullOneCCredentialStore.Instance, cache);
    var vm = new SessionsPageViewModel(client, registry, cache);
    var pending = new TaskCompletionSource<OneCServerSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
    client.ReadAsyncProfile = _ => pending.Task;
    var act = vm.ActivateAsync();
    try
    {
        Require(vm.Connections.Single().Snapshot is null && !vm.Connections.Single().IsConnected, "Sessions must not hydrate fake empty sessions from infobase-only cache");
    }
    finally
    {
        pending.TrySetResult(FullSnapshot());
        await act.WaitAsync(TimeSpan.FromSeconds(5));
    }
    Require(cache.TryGet(remote, requireSessions: true, out var stored) && stored is not null && stored.IncludesSessions, "Sessions refresh did not populate full snapshot cache");
    Pass("Snapshot cache prevents fake empty sessions and stores full session snapshots");
}

async Task PatchWarningExposedSeparatelyAsync()
{
    var (vm, client, _) = Create([remote]);
    client.NextRead = () => new([Cluster("c1", "C1", [], [Session("s1", "b1")])], DateTimeOffset.Now, "Различие патча");
    await vm.ActivateAsync();
    Require(vm.Sessions.Count == 1 && vm.HasConnectionWarning && !vm.HasConnectionError, "Patch warning must be shown without marking connection failed");
    Pass("Patch version warning is surfaced separately from errors");
}

async Task CancelBeforeFirstSessionDoesNotReportEmptyAsync()
{
    var (vm, client, _) = Create([remote]);
    await vm.LoadAsync();
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    client.ReadAsyncWithToken = (_, token) =>
    {
        started.TrySetResult();
        return new TaskCompletionSource<OneCServerSessionSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously).Task.WaitAsync(token);
    };
    var refresh = vm.RefreshAllCommand.ExecuteAsync(null);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    vm.CancelRefreshCommand.Execute(null);
    await refresh.WaitAsync(TimeSpan.FromSeconds(5));
    Require(!vm.EmptyStateText.Contains("Сеансы не найдены", StringComparison.OrdinalIgnoreCase),
        $"Cancelled initial read must not claim zero sessions, got: {vm.EmptyStateText}");
    Pass("Cancel before first session response does not report empty sessions");
}

async Task PatchWarningBlocksTerminateAndSearchTrimsAsync()
{
    var (vm, client, _) = Create([remote]);
    client.NextRead = () => new([Cluster("c1", "C1", [], [new OneCSessionInfo { Uuid = "s1", InfobaseUuid = "b1", UserName = "Alice" }])],
        DateTimeOffset.Now, "Различие патча");
    await vm.ActivateAsync();
    vm.SearchText = "  Alice  ";
    Require(vm.Sessions.Count == 1, "Sessions search must trim leading and trailing whitespace");
    Require(vm.HasPatchWarningFor(vm.Sessions), "HasPatchWarningFor must report true for server with patch warning");

    const string secret = "TopSecretTermPwd!";
    await vm.SaveConnectionAsync(remote, secret, rememberPassword: false);
    client.NextRead = () => new([Cluster("c1", "C1", [], [new OneCSessionInfo { Uuid = "s1", InfobaseUuid = "b1", UserName = "Alice" }])], DateTimeOffset.Now);
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(!vm.HasPatchWarningFor(vm.Sessions), "HasPatchWarningFor must be false without warning");
    client.TerminateOverride = _ => throw new InvalidOperationException($"terminate failed with {secret}");
    client.NextRead = () => throw new InvalidOperationException($"reread failed with {secret}");
    await vm.TerminateAsync(vm.Sessions.ToArray(), "Stop");
    Require(vm.Message is not null && !vm.Message.Contains(secret, StringComparison.Ordinal), "TerminateAsync leaked cluster password in Message");
    Require(!vm.SelectedConnectionError.Contains(secret, StringComparison.Ordinal), "ReadSingleConnectionAsync leaked cluster password in connection error");
    Pass("Patch warning blocks terminate helper, search trims whitespace, and errors redact password");
}

void SessionRowFormatsIdleAndRealRacFields()
{
    var row = new ServerSessionRow(remote, "cluster-1", "Cluster", "UT_DEMO", new OneCSessionInfo
    {
        Uuid = "3a604cae-b46f-43fc-b1ca-c74910e831ff",
        SessionId = "1",
        InfobaseUuid = "0bc6fd36-6ea2-4443-9307-f56e8ebfe2b3",
        ProcessUuid = "00000000-0000-0000-0000-000000000000",
        StartedAt = "0001-01-01T00:00:00",
        LastActiveAt = "2026-12-17T22:43:23",
        Hibernate = false,
        BlockedByDbms = 0,
        BlockedByLs = 0,
        DurationCurrent = 0,
        CpuTimeCurrent = 0,
        CpuTimeLast5Min = 9546,
        CpuTimeAll = 9546,
        MemoryCurrent = 0,
        BytesAll = 2692280,
        ClientIp = "fe80::1%12",
        LicenseType = "soft",
        LicenseIssuedByServer = false,
        LicenseFullPresentation = "Клиент, 100"
    });
    Require(row.SessionId == "1", $"Expected numeric SessionId, got {row.SessionId}");
    Require(row.RphostText == "-", $"Zero process GUID must render as dash, got {row.RphostText}");
    Require(row.RphostTooltip.Contains("rphost"), $"Expected explanatory rphost tooltip, got {row.RphostTooltip}");
    Require(row.StartedAt == "-", $"Year-1 timestamp must render as dash, got {row.StartedAt}");
    Require(row.StartedAtSort == DateTime.MinValue, "Year-1 timestamp must sort as MinValue");
    Require(row.LastActiveAt != "-" && row.LastActiveAt.Contains("2026"), $"Expected formatted LastActiveAt, got {row.LastActiveAt}");
    Require(row.HibernateText == "Нет", $"Expected Нет, got {row.HibernateText}");
    Require(row.CpuTimeText == "0 мс" && !row.CpuTimeTooltip.EndsWith("-"), $"Expected CPU total in tooltip, got {row.CpuTimeTooltip}");
    Require(row.LicenseTypeText == "Программная", $"Expected Программная, got {row.LicenseTypeText}");
    Require(row.ClientIpText == "fe80::1%12", $"Expected ClientIpText, got {row.ClientIpText}");
    Pass("ServerSessionRow formats idle zero-GUID process, year-1 timestamp, CPU total and license fields");
}

void SessionRowFormatsSignedMemoryDatesAndRphostEdgeCases()
{
    var previousCulture = CultureInfo.CurrentCulture;
    try
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");

        // Signed memory deltas (real 1C rac returns negative memory-last-5min when memory was freed).
        Require(ServerSessionRow.FormatSignedBytes(-9371608) == "-8,9 МБ",
            $"Expected -8,9 МБ, got {ServerSessionRow.FormatSignedBytes(-9371608)}");
        Require(ServerSessionRow.FormatSignedBytes(0) == "0 Б", "Expected 0 Б");
        Require(ServerSessionRow.FormatSignedBytes(null) == "-", "Expected dash for null signed bytes");
        Require(ServerSessionRow.FormatSignedBytes(long.MinValue).StartsWith("-", StringComparison.Ordinal),
            "long.MinValue must not overflow");
        Require(ServerSessionRow.FormatBytes(-1) == "-", "Unsigned FormatBytes must keep dash for negative");

        var nullMem = new ServerSessionRow(remote, "c", "C", "B", new OneCSessionInfo { Uuid = "1" });
        var negMem = new ServerSessionRow(remote, "c", "C", "B", new OneCSessionInfo
        {
            Uuid = "2",
            MemoryCurrent = -2048,
            MemoryLast5Min = -9371608,
            MemoryTotal = 636459824
        });
        var zeroMem = new ServerSessionRow(remote, "c", "C", "B", new OneCSessionInfo { Uuid = "3", MemoryCurrent = 0 });
        Require(nullMem.MemoryValue < negMem.MemoryValue && negMem.MemoryValue < zeroMem.MemoryValue,
            $"Expected null < -2048 < 0 sort order, got {nullMem.MemoryValue}, {negMem.MemoryValue}, {zeroMem.MemoryValue}");
        Require(negMem.MemoryText == "-2 КБ", $"Expected -2 КБ, got {negMem.MemoryText}");
        Require(negMem.MemoryTooltip.Contains("5 мин: -8,9 МБ", StringComparison.Ordinal),
            $"Expected signed 5-min memory in tooltip, got {negMem.MemoryTooltip}");

        // Date parsing: invariant year-1, whitespace, and ru-RU dd.MM.yyyy must not be swapped by InvariantCulture.
        var dates = new ServerSessionRow(remote, "c", "C", "B", new OneCSessionInfo
        {
            Uuid = "4",
            StartedAt = "01/15/0001",
            LastActiveAt = "   "
        });
        Require(dates.StartedAt == "-", $"Expected dash for invariant year-1 date under ru-RU, got {dates.StartedAt}");
        Require(dates.StartedAtSort == DateTime.MinValue, "Expected MinValue sort for invariant year-1 date");
        Require(dates.LastActiveAt == "-", $"Expected dash for whitespace date, got '{dates.LastActiveAt}'");

        var ruDate = new ServerSessionRow(remote, "c", "C", "B", new OneCSessionInfo
        {
            Uuid = "5",
            StartedAt = "01.02.2026 10:20:30"
        });
        Require(ruDate.StartedAtSort == new DateTime(2026, 2, 1, 10, 20, 30),
            $"Expected 2026-02-01 under ru-RU, got {ruDate.StartedAtSort:O}");

        // RphostTooltip when ProcessPresentation is populated without active UUID, and whitespace-padded UUID.
        var presOnly = new ServerSessionRow(remote, "c", "C", "B", new OneCSessionInfo
        {
            Uuid = "6",
            ProcessPresentation = "app01:1560 (PID 9001)",
            ProcessUuid = "00000000-0000-0000-0000-000000000000"
        });
        Require(presOnly.RphostText == "app01:1560 (PID 9001)", $"Unexpected RphostText: {presOnly.RphostText}");
        Require(presOnly.RphostTooltip == "app01:1560 (PID 9001)",
            $"Expected presentation tooltip without idle fallback, got {presOnly.RphostTooltip}");

        var paddedUuid = new ServerSessionRow(remote, "c", "C", "B", new OneCSessionInfo
        {
            Uuid = "7",
            ProcessUuid = "  be74c5cf-cc2b-43b6-a045-f9355217aef7  "
        });
        Require(paddedUuid.RphostText == "be74c5cf…", $"Expected trimmed short UUID, got {paddedUuid.RphostText}");
        Require(paddedUuid.RphostTooltip == "be74c5cf-cc2b-43b6-a045-f9355217aef7",
            $"Expected trimmed tooltip UUID, got '{paddedUuid.RphostTooltip}'");
    }
    finally
    {
        CultureInfo.CurrentCulture = previousCulture;
    }

    Pass("ServerSessionRow handles signed memory deltas, locale/whitespace dates, and rphost tooltip edge cases");
}

async Task QuickFiltersAndDetailsSessionRefreshAsync()
{
    var (vm, client, _) = Create([remote]);
    var sThin = new OneCSessionInfo { Uuid = "11111111-1111-1111-1111-111111111111", InfobaseUuid = "base-1", UserName = "Alice", Application = "1CV8C", Hibernate = true };
    var sDes = new OneCSessionInfo { Uuid = "22222222-2222-2222-2222-222222222222", InfobaseUuid = "base-1", UserName = "Dev", Application = "Designer", BlockedByDbms = 12, MemoryCurrent = 1024 };
    var sBg = new OneCSessionInfo { Uuid = "33333333-3333-3333-3333-333333333333", InfobaseUuid = "base-1", UserName = "DefUser", Application = "BackgroundJob", BlockedByLs = 5 };
    client.NextRead = () => new([Cluster("c1", "C1", [Base("base-1", "B1")], [sThin, sDes, sBg])], DateTimeOffset.Now);

    await vm.LoadAsync();
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(vm.DesignerCount == 1 && vm.BackgroundJobCount == 1 && vm.BlockedCount == 2 && vm.HibernateCount == 1,
        $"Unexpected counts: D={vm.DesignerCount} B={vm.BackgroundJobCount} L={vm.BlockedCount} H={vm.HibernateCount}");

    // Designer OR BackgroundJob returns both.
    vm.FilterDesignerOnly = true;
    vm.FilterBackgroundJobsOnly = true;
    Require(vm.Sessions.Count == 2 && vm.HasActiveQuickFilters, $"Expected 2 rows for Designer OR BackgroundJob, got {vm.Sessions.Count}");

    // Adding Hibernate AND narrows to 0 and updates EmptyStateText.
    vm.FilterHibernateOnly = true;
    Require(vm.Sessions.Count == 0 && vm.EmptyStateText.Contains("быстрых фильтров"), $"Unexpected empty state: {vm.EmptyStateText}");

    // Clear resets all filters and restores counts/rows.
    vm.ClearQuickFiltersCommand.Execute(null);
    Require(!vm.HasActiveQuickFilters && vm.Sessions.Count == 3, "ClearQuickFilters must restore all 3 rows");

    // Blocked filter keeps Designer + BackgroundJob.
    vm.FilterBlockedOnly = true;
    Require(vm.Sessions.Count == 2, $"Expected 2 blocked sessions, got {vm.Sessions.Count}");
    vm.ClearQuickFilters();

    // DetailsSession stays closed on PrimarySelectedSession alone, opens via IsDetailsPaneOpen, refreshes in place and clears when gone.
    var desRow = vm.Sessions.Single(r => r.IsDesigner);
    Require(desRow.ApplicationTone == TableCellTone.Accent && desRow.BlockedByDbmsTone == TableCellTone.Critical, "Unexpected designer/blocked tones");
    Require(desRow.BuildSummaryText().Contains("Dev"), "Summary text missing user");
    vm.PrimarySelectedSession = desRow;
    Require(!vm.HasDetailsSession && !vm.IsDetailsPaneOpen && vm.CanToggleDetailsPane, "Selecting a session must enable Details toggle without opening pane");
    vm.IsDetailsPaneOpen = true;
    Require(vm.DetailsSession?.SessionKey == desRow.SessionKey && vm.HasDetailsSession && vm.IsDetailsPaneOpen, "Toggling IsDetailsPaneOpen on must open details for PrimarySelectedSession");
    vm.IsDetailsPaneOpen = false;
    Require(vm.DetailsSession is null && !vm.HasDetailsSession && vm.PrimarySelectedSession?.SessionKey == desRow.SessionKey, "Closing pane must keep PrimarySelectedSession");

    vm.DetailsSession = desRow;
    var sDesUpdated = sDes with { MemoryCurrent = 4096 };
    client.NextRead = () => new([Cluster("c1", "C1", [Base("base-1", "B1")], [sThin, sDesUpdated])], DateTimeOffset.Now);
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(vm.DetailsSession is { } refreshed && refreshed.Session.MemoryCurrent == 4096, "DetailsSession must update on refresh");

    client.NextRead = () => new([Cluster("c1", "C1", [Base("base-1", "B1")], [sThin])], DateTimeOffset.Now);
    await vm.RefreshAllCommand.ExecuteAsync(null);
    Require(vm.DetailsSession is null && !vm.HasDetailsSession, "DetailsSession must clear when session ends");

    Pass("SessionsPageViewModel quick filters (OR types, AND statuses), counts, and DetailsSession lifecycle work");
}

OneCServerSessionSnapshot ScopeSnapshot(string clusterName = "Cluster 2", string baseName = "Base 2") => new([
    Cluster("cluster-1", "Cluster 1", [Base("base-1", "Base 1")], [Session("session-one", "base-1")]),
    Cluster("cluster-2", clusterName, [Base("base-2", baseName)], [Session("session-two", "base-2")])
], DateTimeOffset.Now);

OneCClusterInfo Cluster(string uuid, string name, IReadOnlyList<OneCInfobaseSummaryInfo> bases, IReadOnlyList<OneCSessionInfo> sessions)
    => new() { Uuid = uuid, Name = name, Host = "cluster.example", Port = uuid == "other-cluster" ? 2541 : 1541, Infobases = bases, Sessions = sessions };
OneCInfobaseSummaryInfo Base(string uuid, string name) => new() { Uuid = uuid, Name = name };
OneCSessionInfo Session(string uuid, string? baseUuid) => new() { Uuid = uuid, InfobaseUuid = baseUuid, UserName = "Test user" };

(SessionsPageViewModel, FakeClient, FakeInventory) Create(IReadOnlyList<OneCServerConnectionProfile> profiles, IReadOnlyList<OneCServiceInfo>? services = null)
{
    var client = new FakeClient();
    var inventory = new FakeInventory { Services = services ?? [] };
    var cache = new OneCClusterSnapshotCache();
    var registry = new ServerConnectionRegistry(new FakeStore(profiles), new(inventory, Environment.MachineName), NullOneCCredentialStore.Instance, cache);
    return (new(client, registry, cache), client, inventory);
}

OneCServerConnectionProfile Profile(string host) => new()
{
    Name = host, Host = host, PlatformDirectory = @"C:\platform\bin", PlatformVersion = "8.3.27.2170"
};

OneCServiceInfo Service(string state) => new()
{
    Name = "TestAgent", DisplayName = "Test Agent", Kind = OneCServiceKind.ServerAgent,
    State = state, Status = "OK", ExecutablePath = @"C:\platform\bin\ragent.exe",
    Version = "8.3.27.2170", AgentPort = 1540
};

static OneCServerSessionSnapshot FullSnapshot() => new(
    [new OneCClusterInfo { Uuid = "cluster-1", Name = "Cluster", Sessions = [new OneCSessionInfo { Uuid = "session-1", UserName = "Test user" }] }], DateTimeOffset.Now);
void Require(bool condition, string failure) { if (!condition) throw new InvalidOperationException(failure); }
void Pass(string scenario) { passed++; Console.WriteLine("PASS " + scenario); }

sealed class FakeClient : IOneCServerSessionClient
{
    public int ReadCalls { get; private set; }
    public List<Guid> ReadProfiles { get; } = [];
    public int TerminateCalls { get; private set; }
    public Func<OneCServerSessionSnapshot> NextRead { get; set; } = () => new(
        [new OneCClusterInfo { Uuid = "cluster-1", Name = "Cluster", Sessions = [new OneCSessionInfo { Uuid = "session-1", UserName = "Test user" }] }], DateTimeOffset.Now);
    public Func<OneCServerConnectionProfile, OneCServerSessionSnapshot>? ReadProfile { get; set; }
    public Func<OneCServerConnectionProfile, Task<OneCServerSessionSnapshot>>? ReadAsyncProfile { get; set; }
    public Func<OneCServerConnectionProfile, CancellationToken, Task<OneCServerSessionSnapshot>>? ReadAsyncWithToken { get; set; }
    public Func<IReadOnlyList<OneCSessionTarget>, Task<IReadOnlyList<OneCSessionTerminationResult>>>? TerminateOverride { get; set; }
    public Task<OneCServerSessionSnapshot> ReadAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
    {
        ReadCalls++;
        ReadProfiles.Add(profile.Id);
        if (ReadAsyncWithToken is not null) return ReadAsyncWithToken(profile, cancellationToken);
        if (ReadAsyncProfile is not null) return ReadAsyncProfile(profile);
        return Task.FromResult(ReadProfile is null ? NextRead() : ReadProfile(profile));
    }
    public Task<IReadOnlyList<OneCSessionTerminationResult>> TerminateAsync(OneCServerConnectionProfile profile, string? password,
        IReadOnlyList<OneCSessionTarget> targets, string message, CancellationToken cancellationToken = default)
    {
        TerminateCalls++;
        if (TerminateOverride is not null) return TerminateOverride(targets);
        throw new InvalidOperationException("Termination must not run in the stale-row scenario");
    }
}

sealed class FakeInventory : IOneCServiceInventory
{
    public IReadOnlyList<OneCServiceInfo> Services { get; set; } = [];
    public int ReadCalls { get; private set; }
    public Task<IReadOnlyList<OneCServiceInfo>> GetServicesAsync(CancellationToken cancellationToken = default)
    {
        ReadCalls++;
        return Task.FromResult(Services);
    }
}

sealed class FakeStore(IReadOnlyList<OneCServerConnectionProfile> profiles) : IOneCServerConnectionStore
{
    public int LoadCalls { get; private set; }
    public int SaveCalls { get; private set; }
    public Task<IReadOnlyList<OneCServerConnectionProfile>>? PendingLoad { get; set; }
    public Task? PendingSave { get; set; }
    public Task<IReadOnlyList<OneCServerConnectionProfile>> LoadAsync(CancellationToken cancellationToken = default)
    {
        LoadCalls++;
        return PendingLoad ?? Task.FromResult(profiles);
    }
    public Task SaveAsync(IReadOnlyList<OneCServerConnectionProfile> value, CancellationToken cancellationToken = default)
    {
        SaveCalls++;
        return PendingSave ?? Task.CompletedTask;
    }
}
