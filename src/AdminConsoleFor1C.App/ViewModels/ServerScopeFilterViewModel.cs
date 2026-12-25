using System.Collections.ObjectModel;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Collections;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AdminConsoleFor1C.App.ViewModels;

// Shared server -> cluster -> infobase -> search filter state for Infobases and Sessions pages.
public sealed partial class ServerScopeFilterViewModel : ObservableObject
{
    private readonly string allServersDescription;
    private readonly string machineName;
    private IReadOnlyList<ServerConnectionItemViewModel> latestConnections = [];
    private Func<ServerConnectionItemViewModel, IReadOnlyList<OneCClusterInfo>?> latestClustersProvider = static _ => null;
    private bool latestIncludeOrphanSessionInfobases;
    private Func<Guid?, string?, bool, bool> latestIsUnavailable = static (_, _, _) => false;
    private bool synchronizingSelection;
    private Guid? singleClusterSelectionServerId;
    private Guid? pendingServerId;
    private string? pendingClusterUuid;
    private string? pendingInfobaseUuid;
    private bool hasPendingScope;

    public ServerScopeFilterViewModel(
        string allServersDescription,
        string searchPlaceholder,
        string? machineName = null)
    {
        this.allServersDescription = allServersDescription;
        this.machineName = machineName ?? Environment.MachineName;
        SearchPlaceholder = searchPlaceholder;
        var all = CreateAllServersFilter();
        ConnectionFilters.Add(all);
        ConnectionFilter = all;
    }

    public string SearchPlaceholder { get; }
    public ObservableCollection<ServerConnectionFilter> ConnectionFilters { get; } = [];
    public ObservableCollection<ServerClusterFilter> Clusters { get; } = [ServerClusterFilter.All];
    public ObservableCollection<ServerInfobaseFilter> InfobaseFilters { get; } = [ServerInfobaseFilter.All];

    [ObservableProperty] public partial ServerConnectionFilter? ConnectionFilter { get; set; }
    [ObservableProperty] public partial ServerConnectionItemViewModel? SelectedConnection { get; set; }
    [ObservableProperty] public partial ServerClusterFilter? SelectedCluster { get; set; } = ServerClusterFilter.All;
    [ObservableProperty] public partial ServerInfobaseFilter? InfobaseFilter { get; set; } = ServerInfobaseFilter.All;
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanEditScope { get; set; }

    public Guid? RefreshServerId => (hasPendingScope ? pendingServerId : null)
        ?? ConnectionFilter?.Id ?? SelectedCluster?.ServerId ?? InfobaseFilter?.ServerId;

    public event EventHandler? ScopeChanged;
    public event EventHandler? ConnectionChanged;

    public void SelectServer(Guid? id)
    {
        ClearPendingScope();
        ConnectionFilter = ConnectionFilters.FirstOrDefault(f => f.Id == id) ?? ConnectionFilters[0];
    }

    public void SelectScope(Guid? serverId, string? clusterUuid = null, string? infobaseUuid = null)
    {
        pendingServerId = serverId;
        pendingClusterUuid = string.IsNullOrWhiteSpace(clusterUuid) ? null : clusterUuid.Trim();
        pendingInfobaseUuid = string.IsNullOrWhiteSpace(infobaseUuid) ? null : infobaseUuid.Trim();
        hasPendingScope = true;

        var previousServerId = ConnectionFilter?.Id;
        synchronizingSelection = true;
        try
        {
            SearchText = string.Empty;
            if (pendingClusterUuid is null) SelectedCluster = ServerClusterFilter.All;
            if (pendingInfobaseUuid is null) InfobaseFilter = ServerInfobaseFilter.All;
            singleClusterSelectionServerId = pendingClusterUuid is null ? serverId : null;
            if (ApplyPendingServer())
            {
                RebuildClusterFiltersCore();
                RebuildInfobaseFiltersCore();
            }
        }
        finally { synchronizingSelection = false; }

        if (ConnectionFilter?.Id != previousServerId)
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        ScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearPendingScope()
    {
        hasPendingScope = false;
        pendingServerId = null;
        pendingClusterUuid = null;
        pendingInfobaseUuid = null;
    }

    private bool ApplyPendingServer()
    {
        if (!hasPendingScope) return false;
        if (pendingServerId is null)
        {
            ConnectionFilter = ConnectionFilters[0];
            SelectedConnection = null;
            if (pendingClusterUuid is null && pendingInfobaseUuid is null)
                ClearPendingScope();
            return true;
        }

        var match = ConnectionFilters.FirstOrDefault(f => f.Id == pendingServerId);
        if (match is null) return false;
        ConnectionFilter = match;
        SelectedConnection = latestConnections.FirstOrDefault(c => c.Profile.Id == match.Id);
        if (pendingClusterUuid is null && pendingInfobaseUuid is null)
            ClearPendingScope();
        return true;
    }

    public void SyncSelectedConnection(ServerConnectionItemViewModel? connection)
    {
        if (synchronizingSelection) return;
        ClearPendingScope();
        synchronizingSelection = true;
        try
        {
            singleClusterSelectionServerId = connection?.Profile.Id;
            ConnectionFilter = ConnectionFilters.FirstOrDefault(f => f.Id == connection?.Profile.Id) ?? ConnectionFilters[0];
            SelectedConnection = latestConnections.FirstOrDefault(c => c.Profile.Id == ConnectionFilter.Id);
            RebuildClusterFiltersCore();
            RebuildInfobaseFiltersCore();
        }
        finally { synchronizingSelection = false; }
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
        ScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Rebuild(
        IReadOnlyList<ServerConnectionItemViewModel> connections,
        Func<ServerConnectionItemViewModel, IReadOnlyList<OneCClusterInfo>?> clustersProvider,
        bool includeOrphanSessionInfobases,
        Func<Guid?, string?, bool, bool> isUnavailable)
    {
        latestConnections = connections;
        latestClustersProvider = clustersProvider;
        latestIncludeOrphanSessionInfobases = includeOrphanSessionInfobases;
        latestIsUnavailable = isUnavailable;

        var selectedId = ConnectionFilter?.Id;
        synchronizingSelection = true;
        try
        {
            var desiredConnections = new List<ServerConnectionFilter>(connections.Count + 1)
            {
                CreateAllServersFilter()
            };
            foreach (var connection in ServerConnectionPresentation.OrderForDisplay(connections,
                static c => c.Profile, static c => c.LocalService is not null || c.IsDiscovered, machineName))
            {
                desiredConnections.Add(new(connection.Profile.Id, connection.Name, connection, allServersDescription));
            }
            ObservableCollectionReconciler.SyncByKey(
                ConnectionFilters,
                desiredConnections,
                static f => f.Id?.ToString("N") ?? "all",
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.OrdinalIgnoreCase);

            ConnectionFilter = ConnectionFilters.FirstOrDefault(f => f.Id == selectedId) ?? ConnectionFilters[0];
            SelectedConnection = connections.FirstOrDefault(c => c.Profile.Id == ConnectionFilter.Id);
            ApplyPendingServer();
            RebuildClusterFiltersCore();
            RebuildInfobaseFiltersCore();
        }
        finally { synchronizingSelection = false; }
        ScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool MatchesCluster(Guid serverId, string? clusterUuid)
        => SelectedCluster is not { IsAll: false } cluster
            || (cluster.ServerId == serverId && UuidEquals(cluster.ClusterUuid, clusterUuid));

    public bool MatchesInfobase(Guid serverId, string? clusterUuid, string? infobaseUuid)
        => InfobaseFilter is not { IsAll: false } infobase
            || (infobase.ServerId == serverId
                && UuidEquals(infobase.ClusterUuid, clusterUuid)
                && UuidEquals(infobase.InfobaseUuid, infobaseUuid));

    public static bool UuidEquals(string? left, string? right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private ServerConnectionFilter CreateAllServersFilter()
        => new(null, "Все серверы", ScopeDescription: allServersDescription);

    private IEnumerable<(ServerConnectionItemViewModel Connection, OneCClusterInfo Cluster)> ScopedClusters()
    {
        var serverId = ConnectionFilter?.Id;
        foreach (var connection in latestConnections)
        {
            if (serverId is { } id && connection.Profile.Id != id) continue;
            var clusters = latestClustersProvider(connection);
            if (clusters is null) continue;
            foreach (var cluster in clusters)
                yield return (connection, cluster);
        }
    }

    private void RebuildClusterFiltersCore()
    {
        var selected = SelectedCluster;
        var desiredClusters = new List<ServerClusterFilter> { ServerClusterFilter.All };
        foreach (var choice in ScopedClusters()
            .Select(c => new ServerClusterFilter(c.Connection.Profile.Id, c.Cluster.Uuid, c.Cluster.NameText,
                ServerDataScopePresentation.ClusterDetails(c.Connection.Profile, c.Cluster), c.Cluster.AddressText))
            .DistinctBy(c => (c.ServerId, c.ClusterUuid?.ToUpperInvariant()))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Details, StringComparer.CurrentCultureIgnoreCase))
        {
            desiredClusters.Add(choice);
        }

        var hasSelectedMatch = selected is { IsAll: false }
            && desiredClusters.Any(c => c.ServerId == selected.ServerId && UuidEquals(c.ClusterUuid, selected.ClusterUuid));
        if (!hasSelectedMatch && selected is { IsAll: false } && latestIsUnavailable(selected.ServerId, selected.ClusterUuid, true))
            desiredClusters.Add(selected);

        ObservableCollectionReconciler.SyncByKey(
            Clusters,
            desiredClusters,
            static c => c.IsAll ? "all" : $"{c.ServerId:N}|{c.ClusterUuid?.ToUpperInvariant()}",
            EqualityComparer<ServerClusterFilter>.Default.Equals,
            StringComparer.Ordinal);

        var matching = selected is { IsAll: false }
            ? Clusters.FirstOrDefault(c => c.ServerId == selected.ServerId && UuidEquals(c.ClusterUuid, selected.ClusterUuid))
            : ServerClusterFilter.All;
        SelectedCluster = matching ?? ServerClusterFilter.All;

        if (hasPendingScope && pendingClusterUuid is not null)
        {
            var pendingCluster = Clusters.FirstOrDefault(c =>
                (pendingServerId is null || c.ServerId == pendingServerId)
                && UuidEquals(c.ClusterUuid, pendingClusterUuid));
            if (pendingCluster is not null)
            {
                SelectedCluster = pendingCluster;
                singleClusterSelectionServerId = null;
                pendingClusterUuid = null;
                if (pendingInfobaseUuid is null)
                    ClearPendingScope();
            }
        }

        if (singleClusterSelectionServerId is { } serverId
            && SelectedConnection is { IsConnected: true } server
            && server.Profile.Id == serverId
            && latestClustersProvider(server) is { } serverClusters)
        {
            if (serverClusters.Count == 1)
            {
                SelectedCluster = Clusters.FirstOrDefault(c =>
                    c.ServerId == serverId && UuidEquals(c.ClusterUuid, serverClusters[0].Uuid))
                    ?? ServerClusterFilter.All;
            }
            singleClusterSelectionServerId = null;
        }
    }

    private void RebuildInfobaseFiltersCore()
    {
        var selected = InfobaseFilter;
        var desiredInfobases = new List<ServerInfobaseFilter> { ServerInfobaseFilter.All };
        foreach (var choice in ScopedClusters()
            .Where(c => MatchesCluster(c.Connection.Profile.Id, c.Cluster.Uuid))
            .SelectMany(c =>
            {
                var details = ServerDataScopePresentation.InfobaseDetails(c.Connection.Profile, c.Cluster);
                var target = $"{c.Connection.Profile.EndpointAddress} · {c.Cluster.AddressText}";
                var registered = c.Cluster.Infobases.Select(b =>
                    new ServerInfobaseFilter(c.Connection.Profile.Id, c.Cluster.Uuid, b.Uuid, b.NameText, details, target));
                if (!latestIncludeOrphanSessionInfobases)
                    return registered;
                var orphans = c.Cluster.Sessions
                    .Where(s => !c.Cluster.Infobases.Any(b => UuidEquals(b.Uuid, s.InfobaseUuid)))
                    .Select(s => new ServerInfobaseFilter(c.Connection.Profile.Id, c.Cluster.Uuid, s.InfobaseUuid,
                        string.IsNullOrWhiteSpace(s.InfobaseUuid) ? "База не определена" : s.InfobaseText, details, target));
                return registered.Concat(orphans);
            })
            .DistinctBy(c => (c.ServerId, c.ClusterUuid?.ToUpperInvariant(), c.InfobaseUuid?.ToUpperInvariant()))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Details, StringComparer.CurrentCultureIgnoreCase))
        {
            desiredInfobases.Add(choice);
        }

        var hasSelectedMatch = selected is { IsAll: false }
            && desiredInfobases.Any(f => f.ServerId == selected.ServerId
                && UuidEquals(f.ClusterUuid, selected.ClusterUuid)
                && UuidEquals(f.InfobaseUuid, selected.InfobaseUuid));
        if (!hasSelectedMatch && selected is { IsAll: false }
            && MatchesCluster(selected.ServerId!.Value, selected.ClusterUuid)
            && latestIsUnavailable(selected.ServerId, selected.ClusterUuid, false))
        {
            desiredInfobases.Add(selected);
        }

        ObservableCollectionReconciler.SyncByKey(
            InfobaseFilters,
            desiredInfobases,
            static f => f.IsAll ? "all" : $"{f.ServerId:N}|{f.ClusterUuid?.ToUpperInvariant()}|{f.InfobaseUuid?.ToUpperInvariant()}",
            EqualityComparer<ServerInfobaseFilter>.Default.Equals,
            StringComparer.Ordinal);

        var matching = selected is { IsAll: false }
            ? InfobaseFilters.FirstOrDefault(f => f.ServerId == selected.ServerId
                && UuidEquals(f.ClusterUuid, selected.ClusterUuid)
                && UuidEquals(f.InfobaseUuid, selected.InfobaseUuid))
            : ServerInfobaseFilter.All;
        InfobaseFilter = matching ?? ServerInfobaseFilter.All;

        if (hasPendingScope && pendingInfobaseUuid is not null)
        {
            var pendingInfobase = InfobaseFilters.FirstOrDefault(f =>
                (pendingServerId is null || f.ServerId == pendingServerId)
                && (pendingClusterUuid is null || UuidEquals(f.ClusterUuid, pendingClusterUuid))
                && UuidEquals(f.InfobaseUuid, pendingInfobaseUuid));
            if (pendingInfobase is not null)
            {
                InfobaseFilter = pendingInfobase;
                ClearPendingScope();
            }
        }
    }

    partial void OnConnectionFilterChanged(ServerConnectionFilter? value)
    {
        if (synchronizingSelection) return;
        ClearPendingScope();
        synchronizingSelection = true;
        try
        {
            singleClusterSelectionServerId = value?.Id;
            SelectedConnection = latestConnections.FirstOrDefault(c => c.Profile.Id == value?.Id);
            RebuildClusterFiltersCore();
            RebuildInfobaseFiltersCore();
        }
        finally { synchronizingSelection = false; }
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
        ScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedClusterChanged(ServerClusterFilter? value)
    {
        if (synchronizingSelection) return;
        ClearPendingScope();
        var previousServerId = ConnectionFilter?.Id;
        synchronizingSelection = true;
        try
        {
            singleClusterSelectionServerId = null;
            if (value is { IsAll: false })
            {
                ConnectionFilter = ConnectionFilters.FirstOrDefault(f => f.Id == value.ServerId) ?? ConnectionFilters[0];
                SelectedConnection = latestConnections.FirstOrDefault(c => c.Profile.Id == ConnectionFilter.Id);
                RebuildClusterFiltersCore();
            }
            RebuildInfobaseFiltersCore();
        }
        finally { synchronizingSelection = false; }
        if (ConnectionFilter?.Id != previousServerId)
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        ScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnInfobaseFilterChanged(ServerInfobaseFilter? value)
    {
        if (!synchronizingSelection)
        {
            ClearPendingScope();
            ScopeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!synchronizingSelection) ScopeChanged?.Invoke(this, EventArgs.Empty);
    }
}
