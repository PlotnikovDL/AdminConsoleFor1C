using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Collections;
using AdminConsoleFor1C.Core.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class ClustersPageViewModel : ObservableObject, IDisposable
{
    private readonly IOneCClusterClient client;
    private readonly OneCClusterInventoryReader reader;
    private readonly ServerConnectionRegistry registry;
    private readonly Dictionary<Guid, OneCClusterServerInventory> snapshots = [];
    private readonly Dictionary<(Guid ConnectionId, string ClusterUuid), OneCClusterTopology> topologies = [];
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private Task? loadTask;
    private Task? activationTask;
    private CancellationTokenSource? refreshCts;
    private CancellationTokenSource? topologyCts;
    private bool activationRequested;
    private bool isOperationBusy;
    private bool synchronizingFilters;
    private bool restoringSelection;
    private bool hasAutoSelected;
    private bool topologyCancelled;
    private int disposed;
    private int pendingTotal;
    private int pendingCompleted;

    public ClustersPageViewModel(
        IOneCClusterClient client,
        OneCClusterInventoryReader reader,
        ServerConnectionRegistry registry)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.reader = reader ?? throw new ArgumentNullException(nameof(reader));
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));

        var all = CreateAllServersFilter();
        ConnectionFilters.Add(all);
        ConnectionFilter = all;

        this.registry.PropertyChanged += Registry_PropertyChanged;
        this.registry.ConnectionsChanged += Registry_ConnectionsChanged;
        if (this.registry.Entries.Count > 0)
            SynchronizeConnections();
    }

    public event EventHandler? ClustersRebuilding;
    public event EventHandler? ClustersRebuilt;

    public ServerConnectionRegistry Registry => registry;

    public ObservableCollection<ServerConnectionItemViewModel> Connections { get; } = [];
    public ObservableCollection<ServerConnectionFilter> ConnectionFilters { get; } = [];
    public ObservableCollection<ClusterRow> Clusters { get; } = [];
    public ObservableCollection<ClusterServerRow> SelectedServers { get; } = [];
    public ObservableCollection<ClusterManagerRow> SelectedManagers { get; } = [];
    public ObservableCollection<ClusterProcessRow> SelectedProcesses { get; } = [];

    [ObservableProperty] public partial ServerConnectionFilter? ConnectionFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManageSelected))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    public partial ServerConnectionItemViewModel? SelectedServer { get; set; }

    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsAutoRefreshEnabled { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; set; }
    [ObservableProperty] public partial InfoBarSeverity MessageSeverity { get; set; } = InfoBarSeverity.Informational;
    [ObservableProperty] public partial string Status { get; set; } = "Загрузка кластеров…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedCluster))]
    [NotifyPropertyChangedFor(nameof(SelectedClusterTitle))]
    [NotifyPropertyChangedFor(nameof(SelectedClusterSubtitle))]
    public partial ClusterRow? SelectedCluster { get; set; }

    [ObservableProperty] public partial ClusterParametersPresentation? SelectedParameters { get; set; }
    [ObservableProperty] public partial bool IsLoadingTopology { get; set; }
    [ObservableProperty] public partial bool HasLoadedTopology { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTopologyError))]
    public partial string? TopologyError { get; set; }

    [ObservableProperty] public partial string ServersTabText { get; set; } = "Рабочие серверы";
    [ObservableProperty] public partial string ManagersTabText { get; set; } = "Менеджеры";
    [ObservableProperty] public partial string ProcessesTabText { get; set; } = "Рабочие процессы";
    [ObservableProperty] public partial string ServersEmptyText { get; set; } = "Рабочие серверы не найдены.";
    [ObservableProperty] public partial string ManagersEmptyText { get; set; } = "Менеджеры кластера не найдены.";
    [ObservableProperty] public partial string ProcessesEmptyText { get; set; } = "Рабочие процессы не найдены.";

    public bool IsBusy => isOperationBusy || registry.IsBusy;
    public bool IsLoaded => registry.IsLoaded;
    public string? DiscoveryError => registry.DiscoveryError;
    public bool HasDiscoveryError => registry.HasDiscoveryError;
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public bool CanEdit => IsLoaded && !IsBusy;
    public bool CanCancel => refreshCts is { IsCancellationRequested: false };
    public bool CanManageSelected => CanEdit && SelectedServer is not null;
    public bool CanRemoveSelected => CanManageSelected && SelectedServer is { IsDiscovered: false };
    public bool HasSelectedCluster => SelectedCluster is not null;
    public bool HasTopologyError => !string.IsNullOrWhiteSpace(TopologyError);

    public string SelectedClusterTitle => SelectedCluster is { } row
        ? $"{row.NameText} ({row.AddressText})"
        : string.Empty;

    public string SelectedClusterSubtitle => SelectedCluster is { } row
        ? $"{row.ServerCellText} · {row.ServerDetails}"
        : string.Empty;

    private Guid? RefreshServerId => ConnectionFilter?.Id;

    private IEnumerable<ServerConnectionItemViewModel> CurrentScope
        => Connections.Where(c => RefreshServerId is not { } id || c.Profile.Id == id);

    public string ConnectionErrors => string.Join("\n", CurrentScope
        .Where(c => !string.IsNullOrWhiteSpace(c.Error))
        .Select(c => $"{c.Name}: {c.Error}"));

    public int ConnectionErrorCount => CurrentScope.Count(c => !string.IsNullOrWhiteSpace(c.Error));

    public InfoBarSeverity ConnectionErrorSeverity => CurrentScope.Any(c => c.IsConnected)
        ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

    public bool HasConnectionError => !string.IsNullOrWhiteSpace(ConnectionErrors);

    public string ConnectionWarnings => string.Join("\n", CurrentScope
        .Where(c => !string.IsNullOrWhiteSpace(c.Warning))
        .Select(c => $"{c.Name}: {c.Warning}"));

    public int ConnectionWarningCount => CurrentScope.Count(c => !string.IsNullOrWhiteSpace(c.Warning));

    public bool HasConnectionWarning => !string.IsNullOrWhiteSpace(ConnectionWarnings);

    public string ListSummary
    {
        get
        {
            var total = AllRows().Count();
            if (total == 0)
                return Clusters.Count == 0 ? "Кластеры не отображаются" : $"Кластеров: {Clusters.Count}";
            return Clusters.Count == total
                ? $"Показано кластеров: {Clusters.Count}"
                : $"Показано кластеров: {Clusters.Count} из {total}";
        }
    }

    public string EmptyStateText
    {
        get
        {
            if (Connections.Count == 0) return "Добавьте сервер, чтобы просматривать кластеры.";
            var scope = CurrentScope.ToArray();
            if (!scope.Any(c => c.IsMonitoring))
                return "Нажмите «Обновить», чтобы получить кластеры выбранной области.";
            if (scope.Any(c => c.IsMonitoring && !string.IsNullOrWhiteSpace(c.Error)))
                return scope.Any(c => c.IsConnected && snapshots.ContainsKey(c.Profile.Id))
                    ? "Данные о кластерах неполные. Проверьте состояние серверов и сообщения подключения."
                    : "Не удалось получить кластеры. Проверьте состояние серверов и сообщения подключения.";
            return "Кластеры не найдены. Проверьте выбранный сервер и поиск.";
        }
    }

    public void SelectServer(Guid? id)
    {
        ConnectionFilter = ConnectionFilters.FirstOrDefault(f => f.Id == id) ?? ConnectionFilters[0];
    }

    public Task ActivateAsync()
    {
        activationRequested = true;
        if (activationTask is { IsCompleted: false }) return activationTask;
        return activationTask = ActivateCoreAsync();
    }

    private async Task ActivateCoreAsync()
    {
        await registry.WaitForIdleAsync();
        await LoadAsync();
        if (!IsLoaded) return;
        do
        {
            await RefreshConnectionsAsync(() =>
            {
                activationRequested = false;
                return RefreshServerId;
            });
        }
        while (activationRequested);
    }

    public Task LoadAsync()
    {
        if (registry.IsLoaded)
        {
            SynchronizeConnections();
            return Task.CompletedTask;
        }
        if (loadTask is { IsCompleted: false }) return loadTask;
        return loadTask = LoadCoreAsync();
    }

    private async Task LoadCoreAsync()
    {
        await registry.LoadAsync();
        SynchronizeConnections();
        if (!registry.IsLoaded)
            ShowError(registry.LoadError ?? "Не удалось загрузить подключения.");
    }

    public async Task RemoveConnectionByIdAsync(Guid connectionId)
    {
        if (!CanEdit) return;
        try
        {
            var wasSelected = SelectedServer?.Profile.Id == connectionId;
            await registry.RemoveConnectionAsync(connectionId);
            SynchronizeConnections();
            if (wasSelected)
                SelectServer(null);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    public Task RemoveSelectedServerAsync()
    {
        if (!CanRemoveSelected || SelectedServer is not { } selected) return Task.CompletedTask;
        return RemoveConnectionByIdAsync(selected.Profile.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RefreshScopeAsync() => RefreshConnectionsAsync(() => RefreshServerId);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RefreshAllAsync() => RefreshConnectionsAsync(() => null);

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelRefresh()
    {
        var cts = refreshCts;
        if (cts is null || cts.IsCancellationRequested) return;
        activationRequested = false;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        CancelTopologyLoad(markCancelled: true);
        OnPropertyChanged(nameof(CanCancel));
        CancelRefreshCommand.NotifyCanExecuteChanged();
    }

    public bool TryCancelTopologyLoad()
    {
        if (topologyCts is null && !IsLoadingTopology) return false;
        CancelTopologyLoad(markCancelled: true);
        return true;
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try { await operationGate.WaitAsync(); }
        catch (ObjectDisposedException ex)
        {
            System.Diagnostics.Trace.TraceInformation($"ClustersPageViewModel disposed before operation start: {ex.Message}");
            return;
        }
        isOperationBusy = true;
        NotifyBusyChanged();
        try { await operation(); }
        finally
        {
            isOperationBusy = false;
            try { operationGate.Release(); }
            catch (ObjectDisposedException ex)
            {
                System.Diagnostics.Trace.TraceInformation($"ClustersPageViewModel disposed during operation: {ex.Message}");
            }
            if (Volatile.Read(ref disposed) == 0)
                NotifyBusyChanged();
        }
    }

    private Task RefreshConnectionsAsync(Func<Guid?> getServerId)
    {
        return RunOperationAsync(async () =>
        {
            if (!IsLoaded) return;
            Message = null;
            using var cts = new CancellationTokenSource();
            refreshCts = cts;
            OnPropertyChanged(nameof(CanCancel));
            CancelRefreshCommand.NotifyCanExecuteChanged();

            var previousStatuses = new Dictionary<Guid, string>();
            var previousMonitoring = new Dictionary<Guid, bool>();
            var completedIds = new HashSet<Guid>();
            ServerConnectionItemViewModel[] available = [];
            try
            {
                var connectionId = getServerId();
                await registry.RefreshLocalConnectionsAsync(cts.Token);
                SynchronizeConnections();
                var connections = Connections.Where(c => connectionId is null || c.Profile.Id == connectionId).ToArray();
                foreach (var connection in connections)
                {
                    previousStatuses[connection.Profile.Id] = connection.Status;
                    previousMonitoring[connection.Profile.Id] = connection.IsMonitoring;
                    connection.IsMonitoring = true;
                    connection.Status = "Подключение…";
                }

                available = connections.Where(c => c.LocalService is null or { State: "Running" }).ToArray();
                var stopped = connections.Except(available).ToArray();
                foreach (var item in stopped)
                    SetFailure(item, "Локальная служба агента не работает. Запустите её в разделе «Службы», затем обновите список.");

                pendingTotal = available.Length;
                pendingCompleted = 0;
                if (stopped.Length > 0 || pendingTotal > 0)
                    RebuildClusters();

                var profiles = available.Select(c => c.Profile).ToArray();
                await foreach (var result in reader.ReadEachAsync(profiles, id => registry.GetPassword(id), cts.Token))
                {
                    pendingCompleted++;
                    var current = Connections.FirstOrDefault(c => c.Profile == result.Profile);
                    if (current is not null)
                    {
                        completedIds.Add(result.Profile.Id);
                        if (result.Snapshot is not null && result.Error is null)
                            ApplySnapshot(current, result);
                        else
                            SetFailure(current, result.Error ?? "Ошибка подключения");
                    }
                    RebuildClusters(refreshedServerId: result.Profile.Id);
                }

                if (available.Length == 0 && stopped.Length == 0)
                    RebuildClusters();
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                activationRequested = false;
                foreach (var connection in available)
                {
                    if (completedIds.Contains(connection.Profile.Id)) continue;
                    var current = Connections.FirstOrDefault(c => c.Profile == connection.Profile);
                    if (current is null) continue;
                    var hasSnapshot = snapshots.ContainsKey(current.Profile.Id);
                    if (!hasSnapshot && string.IsNullOrWhiteSpace(current.Error)
                        && previousMonitoring.TryGetValue(current.Profile.Id, out var wasMonitoring))
                    {
                        current.IsMonitoring = wasMonitoring;
                    }
                    current.Status = (hasSnapshot || !string.IsNullOrWhiteSpace(current.Error))
                        && previousStatuses.TryGetValue(current.Profile.Id, out var prev)
                        ? prev
                        : "Обновление отменено";
                }
                MessageSeverity = InfoBarSeverity.Informational;
                Message = "Обновление отменено.";
                RebuildClusters();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShowError(ex.Message);
            }
            finally
            {
                refreshCts = null;
                pendingTotal = 0;
                pendingCompleted = 0;
                OnPropertyChanged(nameof(CanCancel));
                CancelRefreshCommand.NotifyCanExecuteChanged();
                UpdateStatusText();
            }
        });
    }

    private void ApplySnapshot(ServerConnectionItemViewModel connection, OneCClusterServerInventory result)
    {
        var snapshot = result.Snapshot!;
        var profileChanged = snapshots.TryGetValue(connection.Profile.Id, out var previous)
            && previous.Profile != result.Profile;
        snapshots[connection.Profile.Id] = result;
        if (profileChanged)
            InvalidateServerTopologies(connection.Profile.Id);
        else
            PruneRemovedServerTopologies(connection.Profile.Id, snapshot.Clusters);
        connection.IsConnected = true;
        connection.Warning = snapshot.Warning;
        connection.Error = null;
        connection.Status = $"Кластеров: {snapshot.Clusters.Count} · {snapshot.UpdatedAt:HH:mm:ss}";
    }

    private void PruneRemovedServerTopologies(Guid connectionId, IReadOnlyList<OneCClusterInfo> clusters)
    {
        var activeClusterUuids = new HashSet<string>(
            clusters.Select(static c => c.Uuid),
            StringComparer.OrdinalIgnoreCase);
        foreach (var key in topologies.Keys.Where(k => k.ConnectionId == connectionId && !activeClusterUuids.Contains(k.ClusterUuid)).ToArray())
            topologies.Remove(key);
    }

    private void SetFailure(ServerConnectionItemViewModel connection, string error)
    {
        snapshots.Remove(connection.Profile.Id);
        InvalidateServerTopologies(connection.Profile.Id);
        connection.IsConnected = false;
        connection.Warning = null;
        connection.Error = error;
        connection.Status = connection.LocalService is { State: not "Running" }
            ? "Локальная служба не работает" : "Ошибка подключения";
    }

    private void InvalidateServerTopologies(Guid connectionId)
    {
        foreach (var key in topologies.Keys.Where(k => k.ConnectionId == connectionId).ToArray())
            topologies.Remove(key);
    }

    private void SynchronizeConnections()
    {
        foreach (var old in Connections.Where(c => !registry.Entries.Any(e => e.Profile == c.Profile)).ToArray())
        {
            snapshots.Remove(old.Profile.Id);
            InvalidateServerTopologies(old.Profile.Id);
            Connections.Remove(old);
        }

        foreach (var entry in registry.Entries)
        {
            var item = Connections.FirstOrDefault(c => c.Profile == entry.Profile);
            if (item is null || item.IsDiscovered != entry.IsDiscovered)
            {
                var previous = item;
                if (previous is not null) Connections.Remove(previous);
                item = new(entry.Profile)
                {
                    IsDiscovered = entry.IsDiscovered,
                    IsMonitoring = previous?.IsMonitoring ?? false,
                    IsConnected = previous?.IsConnected ?? false,
                    Status = previous?.Status ?? "Не подключён",
                    Error = previous?.Error,
                    Warning = previous?.Warning
                };
                Connections.Add(item);
            }
            item.LocalService = entry.LocalService;
        }

        RebuildServerFilters();
        RebuildClusters();
    }

    private void RebuildServerFilters()
    {
        var selectedId = ConnectionFilter?.Id;
        synchronizingFilters = true;
        try
        {
            var desiredFilters = new List<ServerConnectionFilter>(Connections.Count + 1)
            {
                CreateAllServersFilter()
            };
            foreach (var connection in ServerConnectionPresentation.OrderForDisplay(
                Connections,
                static c => c.Profile,
                static c => c.LocalService is not null || c.IsDiscovered,
                Environment.MachineName))
            {
                desiredFilters.Add(new(connection.Profile.Id, connection.Name, connection, "Общий список кластеров"));
            }

            ObservableCollectionReconciler.SyncByKey(
                ConnectionFilters,
                desiredFilters,
                static f => f.Id?.ToString("N") ?? "all",
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.OrdinalIgnoreCase);

            ConnectionFilter = ConnectionFilters.FirstOrDefault(f => f.Id == selectedId) ?? ConnectionFilters[0];
            SelectedServer = Connections.FirstOrDefault(c => c.Profile.Id == ConnectionFilter.Id);
        }
        finally { synchronizingFilters = false; }
    }

    private IEnumerable<ClusterRow> AllRows() => Connections
        .Where(c => c.IsConnected && snapshots.ContainsKey(c.Profile.Id))
        .SelectMany(c => snapshots[c.Profile.Id].Snapshot!.Clusters.Select(cluster => new ClusterRow(c.Profile, cluster)));

    private void RebuildClusters(Guid? refreshedServerId = null)
    {
        var search = SearchText.Trim();
        var serverId = ConnectionFilter?.Id;
        var rows = AllRows()
            .Where(r => (serverId is null || r.Profile.Id == serverId)
                && (string.IsNullOrWhiteSpace(search)
                    || r.SearchBlob.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.ServerCellText, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.NameText, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Cluster.Port ?? 0)
            .ToArray();

        var previousKey = SelectedCluster?.ClusterKey;
        var previousProfile = SelectedCluster?.Profile;
        ClusterRow? nextSelected = previousKey is not null
            ? rows.FirstOrDefault(r => r.ClusterKey == previousKey)
            : null;
        if (nextSelected is null && rows.Length > 0 && !hasAutoSelected)
        {
            nextSelected = rows[0];
            hasAutoSelected = true;
        }
        else if (nextSelected is null && rows.Length == 0)
        {
            hasAutoSelected = false;
        }

        var selectionKeyChanged = !string.Equals(previousKey, nextSelected?.ClusterKey, StringComparison.OrdinalIgnoreCase);
        var selectedServerRefreshed = nextSelected is not null
            && ((refreshedServerId is { } rid && nextSelected.Profile.Id == rid)
                || previousProfile != nextSelected.Profile);

        restoringSelection = true;
        ClustersRebuilding?.Invoke(this, EventArgs.Empty);
        try
        {
            ObservableCollectionReconciler.SyncByKey(
                Clusters,
                rows,
                static r => r.ClusterKey,
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.OrdinalIgnoreCase);

            nextSelected = nextSelected is not null
                ? Clusters.FirstOrDefault(r => string.Equals(r.ClusterKey, nextSelected.ClusterKey, StringComparison.OrdinalIgnoreCase))
                : null;
            SelectedCluster = nextSelected;
        }
        finally
        {
            ClustersRebuilt?.Invoke(this, EventArgs.Empty);
            restoringSelection = false;
        }

        if (nextSelected is null)
        {
            ClearTopologyView();
        }
        else if (selectionKeyChanged || selectedServerRefreshed)
        {
            _ = LoadSelectedTopologyAsync(forceRefresh: selectedServerRefreshed);
        }
        else if (TryGetCachedTopology(nextSelected) is { } cached)
        {
            ApplyTopologyPresentation(nextSelected, cached);
        }
        else if (!IsLoadingTopology)
        {
            ApplyTopologyPresentation(nextSelected, topology: null, hasError: HasTopologyError, isCancelled: topologyCancelled);
        }
        else
        {
            SelectedParameters = ClusterParametersPresentation.Create(nextSelected.Cluster);
        }

        UpdateStatusText();
        OnPropertyChanged(nameof(ListSummary));
        OnPropertyChanged(nameof(ConnectionErrors));
        OnPropertyChanged(nameof(ConnectionErrorCount));
        OnPropertyChanged(nameof(HasConnectionError));
        OnPropertyChanged(nameof(ConnectionErrorSeverity));
        OnPropertyChanged(nameof(ConnectionWarnings));
        OnPropertyChanged(nameof(ConnectionWarningCount));
        OnPropertyChanged(nameof(HasConnectionWarning));
        OnPropertyChanged(nameof(EmptyStateText));
    }

    public async Task LoadSelectedTopologyAsync(bool forceRefresh = false)
    {
        var row = SelectedCluster;
        CancelTopologyLoad();
        topologyCancelled = false;
        if (row is null)
        {
            ClearTopologyView();
            return;
        }

        var key = (row.Profile.Id, row.Cluster.Uuid.ToUpperInvariant());
        var hasCached = topologies.TryGetValue(key, out var cached);
        if (!forceRefresh && hasCached && cached is not null)
        {
            IsLoadingTopology = false;
            ApplyTopologyPresentation(row, cached);
            return;
        }

        IsLoadingTopology = true;
        TopologyError = null;
        if (hasCached && cached is not null)
        {
            // Stale-while-revalidate: keep existing topology visible while refreshing in the background.
            SelectedParameters = ClusterParametersPresentation.Create(cached.ClusterInfo ?? row.Cluster);
        }
        else
        {
            ApplyTopologyPresentation(row, topology: null);
        }
        var cts = new CancellationTokenSource();
        topologyCts = cts;
        var password = registry.GetPassword(row.Profile.Id);
        try
        {
            var topology = await client.ReadClusterTopologyAsync(row.Profile, row.Cluster.Uuid, password, cts.Token);
            if (!ReferenceEquals(topologyCts, cts) || cts.IsCancellationRequested)
                return;

            // Ensure the profile is still active before storing topology.
            if (!Connections.Any(c => c.Profile == row.Profile))
                return;

            topologies[key] = topology;
            if (SelectedCluster?.ClusterKey == row.ClusterKey)
                ApplyTopologyPresentation(row, topology);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            System.Diagnostics.Trace.TraceInformation($"Cluster topology load cancelled for {row.ClusterKey}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (ReferenceEquals(topologyCts, cts) && SelectedCluster?.ClusterKey == row.ClusterKey)
            {
                topologies.Remove(key);
                TopologyError = SecretRedactor.Redact(ex.Message, password);
                ApplyTopologyPresentation(row, topology: null, hasError: true);
            }
        }
        finally
        {
            if (ReferenceEquals(topologyCts, cts))
            {
                topologyCts = null;
                IsLoadingTopology = false;
            }
            cts.Dispose();
        }
    }

    private OneCClusterTopology? TryGetCachedTopology(ClusterRow row)
        => topologies.TryGetValue((row.Profile.Id, row.Cluster.Uuid.ToUpperInvariant()), out var topology)
            ? topology
            : null;

    private void CancelTopologyLoad(bool markCancelled = false)
    {
        var cts = topologyCts;
        var wasLoading = cts is not null || IsLoadingTopology;
        topologyCts = null;
        IsLoadingTopology = false;
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        if (markCancelled && wasLoading && SelectedCluster is { } row && TryGetCachedTopology(row) is null)
        {
            topologyCancelled = true;
            ApplyTopologyPresentation(row, topology: null, isCancelled: true);
        }
    }

    private void ClearTopologyView()
    {
        CancelTopologyLoad();
        topologyCancelled = false;
        IsLoadingTopology = false;
        HasLoadedTopology = false;
        TopologyError = null;
        SelectedParameters = null;
        SelectedServers.Clear();
        SelectedManagers.Clear();
        SelectedProcesses.Clear();
        ServersTabText = "Рабочие серверы";
        ManagersTabText = "Менеджеры";
        ProcessesTabText = "Рабочие процессы";
    }

    private void ApplyTopologyPresentation(ClusterRow row, OneCClusterTopology? topology, bool hasError = false, bool isCancelled = false)
    {
        SelectedParameters = ClusterParametersPresentation.Create(topology?.ClusterInfo ?? row.Cluster);
        if (topology is null)
        {
            HasLoadedTopology = false;
            SelectedServers.Clear();
            SelectedManagers.Clear();
            SelectedProcesses.Clear();
            ServersTabText = "Рабочие серверы";
            ManagersTabText = "Менеджеры";
            ProcessesTabText = "Рабочие процессы";
            var fallback = hasError
                ? "Не удалось получить сведения. Проверьте сообщение выше."
                : isCancelled
                    ? "Загрузка состава кластера отменена. Нажмите «Обновить»."
                    : "Загрузка состава кластера…";
            ServersEmptyText = fallback;
            ManagersEmptyText = fallback;
            ProcessesEmptyText = fallback;
            return;
        }

        topologyCancelled = false;
        HasLoadedTopology = true;
        TopologyError = topology.DetailsMessage;

        var desiredServers = topology.Servers
            .OrderBy(static s => string.Equals(s.Using, "main", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(static s => s.NameText, StringComparer.CurrentCultureIgnoreCase)
            .Select(static s => new ClusterServerRow(s))
            .ToArray();
        ObservableCollectionReconciler.SyncByKey(
            SelectedServers,
            desiredServers,
            static r => r.Server.Uuid,
            static (a, b) => a.HasSamePresentation(b),
            StringComparer.OrdinalIgnoreCase);

        var desiredManagers = topology.Managers
            .OrderBy(static m => string.Equals(m.Using, "main", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(static m => m.Port ?? 0)
            .Select(static m => new ClusterManagerRow(m))
            .ToArray();
        ObservableCollectionReconciler.SyncByKey(
            SelectedManagers,
            desiredManagers,
            static r => r.Manager.Uuid,
            static (a, b) => a.HasSamePresentation(b),
            StringComparer.OrdinalIgnoreCase);

        var desiredProcesses = topology.Processes
            .OrderBy(static p => p.Host ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static p => p.Port ?? 0)
            .Select(static p => new ClusterProcessRow(p))
            .ToArray();
        ObservableCollectionReconciler.SyncByKey(
            SelectedProcesses,
            desiredProcesses,
            static r => r.Process.Uuid,
            static (a, b) => a.HasSamePresentation(b),
            StringComparer.OrdinalIgnoreCase);

        ServersTabText = $"Рабочие серверы ({SelectedServers.Count})";
        ManagersTabText = $"Менеджеры ({SelectedManagers.Count})";
        ProcessesTabText = $"Рабочие процессы ({SelectedProcesses.Count})";
        ServersEmptyText = string.IsNullOrWhiteSpace(topology.DetailsMessage)
            ? "Рабочие серверы не найдены."
            : "Рабочие серверы не найдены или недоступны.";
        ManagersEmptyText = string.IsNullOrWhiteSpace(topology.DetailsMessage)
            ? "Менеджеры кластера не найдены."
            : "Менеджеры кластера не найдены или недоступны.";
        ProcessesEmptyText = string.IsNullOrWhiteSpace(topology.DetailsMessage)
            ? "Рабочие процессы не найдены."
            : "Рабочие процессы не найдены или недоступны.";
    }

    private void UpdateStatusText()
    {
        var errors = Connections.Count(c => c.IsMonitoring && !string.IsNullOrWhiteSpace(c.Error));
        var progress = pendingTotal > 0 ? $" · обновление {pendingCompleted} из {pendingTotal}…" : string.Empty;
        Status = Connections.Count == 0
            ? "Добавьте сервер для просмотра кластеров"
            : $"Серверов: {Connections.Count} · подключено: {Connections.Count(c => c.IsConnected)} · кластеров: {Clusters.Count}"
                + (errors > 0 ? $" · с ошибками: {errors}" : string.Empty)
                + progress;
    }

    public void ShowMessage(string message, InfoBarSeverity severity)
    {
        MessageSeverity = severity;
        Message = message;
    }

    public void ShowError(string message) => ShowMessage(message, InfoBarSeverity.Error);

    partial void OnConnectionFilterChanged(ServerConnectionFilter? value)
    {
        if (synchronizingFilters) return;
        SelectedServer = Connections.FirstOrDefault(c => c.Profile.Id == value?.Id);
        RebuildClusters();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!synchronizingFilters)
            RebuildClusters();
    }

    partial void OnSelectedClusterChanged(ClusterRow? value)
    {
        if (restoringSelection) return;
        if (value is null)
            ClearTopologyView();
        else
            _ = LoadSelectedTopologyAsync(forceRefresh: false);
    }

    private void Registry_ConnectionsChanged(object? sender, EventArgs e) => SynchronizeConnections();

    private void Registry_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ServerConnectionRegistry.DiscoveryError) or nameof(ServerConnectionRegistry.HasDiscoveryError))
        {
            OnPropertyChanged(nameof(DiscoveryError));
            OnPropertyChanged(nameof(HasDiscoveryError));
            return;
        }

        if (e.PropertyName is nameof(ServerConnectionRegistry.IsLoaded) or nameof(ServerConnectionRegistry.IsBusy) or nameof(ServerConnectionRegistry.CanEdit))
            NotifyBusyChanged();
    }

    private void NotifyBusyChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanManageSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
        RefreshScopeCommand.NotifyCanExecuteChanged();
        RefreshAllCommand.NotifyCanExecuteChanged();
        CancelRefreshCommand.NotifyCanExecuteChanged();
    }

    private static ServerConnectionFilter CreateAllServersFilter()
        => new(null, "Все серверы", ScopeDescription: "Общий список кластеров");

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        foreach (var cts in new[] { Interlocked.Exchange(ref refreshCts, null), Interlocked.Exchange(ref topologyCts, null) })
        {
            if (cts is null) continue;
            try { cts.Cancel(); }
            catch (ObjectDisposedException ex) { System.Diagnostics.Trace.TraceInformation($"Cluster CTS already disposed: {ex.Message}"); }
        }
        operationGate.Dispose();
    }
}

internal static class ClusterFormatting
{
    private static readonly string[] IsoDateFormats =
    [
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd"
    ];

    public static string SecurityLevel(string? value) => value?.Trim() switch
    {
        null or "" => "-",
        "0" => "Выключено (0)",
        "1" => "Только соединение (1)",
        "2" => "Постоянно (2)",
        var other => other
    };

    public static string LoadBalancing(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => "-",
        "performance" => "По производительности",
        "memory" => "По памяти",
        _ => value!.Trim()
    };

    public static string ServerUsing(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => "-",
        "main" => "Центральный",
        "normal" => "Обычный",
        _ => value!.Trim()
    };

    public static string ManagerUsing(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => "-",
        "main" => "Главный",
        "normal" => "Обычный",
        _ => value!.Trim()
    };

    public static string DedicateManagers(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => "-",
        "all" => "Все раздельно",
        "none" => "В одном менеджере",
        _ => value!.Trim()
    };

    public static string BoolFlag(bool? value) => value switch
    {
        true => "Да",
        false => "Нет",
        null => "-"
    };

    public static string OptionalSeconds(int? seconds) => seconds switch
    {
        null or < 0 => "-",
        0 => "Не задан",
        var value => $"{value} с"
    };

    public static string SecondsOrZero(int? seconds) => seconds switch
    {
        null or < 0 => "-",
        var value => $"{value} с"
    };

    public static string OptionalMilliseconds(int? milliseconds) => milliseconds switch
    {
        null or < 0 => "-",
        0 => "Не задан",
        var value => $"{value} мс"
    };

    public static string OptionalPercent(int? percent) => percent switch
    {
        null or < 0 => "-",
        0 => "Не задан",
        var value => $"{value} %"
    };

    public static string OptionalKilobytesLimit(long? kilobytes) => kilobytes switch
    {
        null or < 0 => "-",
        0 => "Без ограничения",
        long value => FormatBytesDouble(value * 1024d)
    };

    public static string OptionalBytesLimit(long? bytes) => bytes switch
    {
        null or < 0 => "-",
        0 => "Без ограничения",
        long value => FormatBytesDouble(value)
    };

    public static string KilobytesSize(long? kilobytes)
        => kilobytes is null || kilobytes.Value < 0 ? "-" : FormatBytesDouble(kilobytes.Value * 1024d);

    public static string FormatBytesDouble(double value)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var index = 0;
        while (value >= 1024d && index < units.Length - 1)
        {
            value /= 1024d;
            index++;
        }
        return index == 0 ? $"{value:0} {units[index]}" : $"{value:0.#} {units[index]}";
    }

    public static string CallSeconds(double? seconds)
    {
        if (seconds is null || seconds.Value < 0 || !double.IsFinite(seconds.Value)) return "-";
        if (seconds.Value == 0) return "0 с";
        return seconds.Value < 1
            ? $"{seconds.Value * 1000:0.#} мс"
            : $"{seconds.Value:0.###} с";
    }

    public static string Decimal(double? value)
        => value is null || !double.IsFinite(value.Value) ? "-" : value.Value.ToString("0.###", CultureInfo.CurrentCulture);

    public static string DateWithSeconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "-";
        if (TryParseDate(value, out var date) && date.Year > 1)
            return date.ToString("G", CultureInfo.CurrentCulture);
        return value;
    }

    public static DateTime ParseDateSort(string? value)
        => TryParseDate(value, out var date) && date.Year > 1 ? date : DateTime.MinValue;

    private static bool TryParseDate(string? value, out DateTime date)
        => DateTime.TryParseExact(value?.Trim(), IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            || DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.None, out date)
            || DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}

public sealed record ClusterRow(OneCServerConnectionProfile Profile, OneCClusterInfo Cluster)
{
    public string ClusterKey => $"{Profile.Id:N}|{Cluster.Uuid.ToUpperInvariant()}";
    public string NameText => Cluster.NameText;
    public string NameTooltip => $"{NameText}\nUUID: {Cluster.Uuid}";
    public string AddressText => Cluster.Host is null || Cluster.Port is null ? "-" : $"{Cluster.Host}:{Cluster.Port}";
    public string ServerCellText => ServerConnectionPresentation.FormatServerCellText(Profile, Environment.MachineName);
    public string ServerDetails => $"{Profile.EndpointLabel} · Платформа: {Profile.PlatformVersion}";
    public string PlatformText => Profile.PlatformVersion;
    public string LoadBalancingText => ClusterFormatting.LoadBalancing(Cluster.LoadBalancingMode);
    public string SecurityLevelText => ClusterFormatting.SecurityLevel(Cluster.SecurityLevel);
    public string FaultToleranceText => Cluster.SessionFaultToleranceLevel?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int FaultToleranceSort => Cluster.SessionFaultToleranceLevel ?? -1;
    public string ExpirationTimeoutText => ClusterFormatting.SecondsOrZero(Cluster.ExpirationTimeout);
    public int ExpirationTimeoutSort => Cluster.ExpirationTimeout ?? -1;
    public string MaxMemoryText => ClusterFormatting.OptionalKilobytesLimit(Cluster.MaxMemorySizeKb);
    public long MaxMemorySort => Cluster.MaxMemorySizeKb ?? -1;

    public string SearchBlob => string.Join(' ',
        NameText,
        AddressText,
        Cluster.Uuid,
        ServerCellText,
        ServerDetails,
        PlatformText,
        LoadBalancingText,
        SecurityLevelText);

    public override string ToString() => $"{NameText} ({AddressText}) · {ServerCellText}";

    public bool HasSamePresentation(ClusterRow? other)
        => ReferenceEquals(this, other)
            || (other is not null && Profile == other.Profile && Cluster.HasSameClusterMetadata(other.Cluster));
}

public sealed record ClusterServerRow(OneCClusterServerInfo Server)
{
    public string NameText => Server.NameText;
    public string NameTooltip => $"{NameText}\nUUID: {Server.Uuid}";
    public string AgentAddressText => Server.AgentAddressText;
    public string ClusterPortText => Server.ClusterPort?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int ClusterPortSort => Server.ClusterPort ?? -1;
    public string PortRangeText => string.IsNullOrWhiteSpace(Server.PortRange) ? "-" : Server.PortRange;
    public string UsageText => ClusterFormatting.ServerUsing(Server.Using);
    public string DedicateManagersText => ClusterFormatting.DedicateManagers(Server.DedicateManagers);
    public string InfobasesLimitText => Server.InfobasesLimit?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int InfobasesLimitSort => Server.InfobasesLimit ?? -1;
    public string ConnectionsLimitText => Server.ConnectionsLimit?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int ConnectionsLimitSort => Server.ConnectionsLimit ?? -1;
    public string MemoryLimitText => ClusterFormatting.OptionalKilobytesLimit(Server.MemoryLimitKb);
    public long MemoryLimitSort => Server.MemoryLimitKb ?? -1;
    public string SafeMemoryText => ClusterFormatting.OptionalBytesLimit(Server.SafeWorkingProcessesMemoryLimitBytes);
    public long SafeMemorySort => Server.SafeWorkingProcessesMemoryLimitBytes ?? -1;

    public string MemoryTooltip => string.Join("\n",
        $"Лимит памяти процесса: {MemoryLimitText}",
        $"Безопасный расход памяти rphost: {SafeMemoryText}",
        $"Безопасный расход памяти за вызов: {ClusterFormatting.OptionalBytesLimit(Server.SafeCallMemoryLimitBytes)}",
        $"Критический объём памяти процессов: {ClusterFormatting.OptionalBytesLimit(Server.CriticalTotalMemoryBytes)}",
        $"Временно допустимый объём: {ClusterFormatting.OptionalBytesLimit(Server.TemporaryAllowedTotalMemoryBytes)}",
        $"Время превышения допустимого: {ClusterFormatting.OptionalSeconds(Server.TemporaryAllowedTotalMemoryTimeLimitSec)}");

    public override string ToString() => $"{NameText} ({AgentAddressText}) · {UsageText}";

    public bool HasSamePresentation(ClusterServerRow? other)
        => ReferenceEquals(this, other) || (other is not null && Server.HasSameContent(other.Server));
}

public sealed record ClusterManagerRow(OneCClusterManagerInfo Manager)
{
    public string DescriptionText => string.IsNullOrWhiteSpace(Manager.Description) ? "-" : Manager.Description;
    public string HostText => string.IsNullOrWhiteSpace(Manager.Host) ? "-" : Manager.Host;
    public string PortText => Manager.Port?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int PortSort => Manager.Port ?? -1;
    public string PidText => Manager.Pid?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int PidSort => Manager.Pid ?? -1;
    public string UsageText => ClusterFormatting.ManagerUsing(Manager.Using);
    public string UuidText => string.IsNullOrWhiteSpace(Manager.Uuid) ? "-" : Manager.Uuid;

    public override string ToString() => $"{HostText}:{PortText} · {UsageText}";

    public bool HasSamePresentation(ClusterManagerRow? other)
        => ReferenceEquals(this, other) || (other is not null && Manager.HasSameContent(other.Manager));
}

public sealed record ClusterProcessRow(OneCWorkingProcessInfo Process)
{
    public string HostText => string.IsNullOrWhiteSpace(Process.Host) ? "-" : Process.Host;
    public string PortText => Process.Port?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int PortSort => Process.Port ?? -1;
    public string PidText => Process.Pid?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int PidSort => Process.Pid ?? -1;
    public bool IsNotRunning => Process.TurnedOn == false || Process.Running == false;
    public bool IsUnused => Process.Use?.Trim().ToLowerInvariant() is "unused" or "not-used";
    public TableCellTone StateTone => IsNotRunning ? TableCellTone.Critical : TableCellTone.Default;
    public TableCellTone UseTone => IsUnused ? TableCellTone.Attention : TableCellTone.Default;
    public string StateText => Process.TurnedOn == false
        ? "Выключен"
        : Process.Running switch
        {
            true => "Работает",
            false => "Остановлен",
            null => "-"
        };
    public string UseText => Process.Use?.Trim().ToLowerInvariant() switch
    {
        null or "" => "-",
        "used" => "Используется",
        "unused" or "not-used" => "Не используется",
        _ => Process.Use!.Trim()
    };
    public string ReserveText => ClusterFormatting.BoolFlag(Process.Reserve);
    public int ReserveSort => Process.Reserve == true ? 1 : 0;
    public string AvailablePerformanceText => Process.AvailablePerformance?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int AvailablePerformanceSort => Process.AvailablePerformance ?? -1;
    public string CapacityText => Process.Capacity?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int CapacitySort => Process.Capacity ?? -1;
    public string ConnectionsText => Process.Connections?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public int ConnectionsSort => Process.Connections ?? -1;
    public string MemoryText => ClusterFormatting.KilobytesSize(Process.MemorySizeKb);
    public long MemorySort => Process.MemorySizeKb ?? -1;
    public string AvgCallTimeText => ClusterFormatting.CallSeconds(Process.AvgCallTimeSec);
    public double AvgCallTimeSort => Process.AvgCallTimeSec ?? -1;
    public string AvgCallTooltip => string.Join("\n",
        $"Средний вызов: {AvgCallTimeText}",
        $"СУБД: {ClusterFormatting.CallSeconds(Process.AvgDbCallTimeSec)}",
        $"Блокировки: {ClusterFormatting.CallSeconds(Process.AvgLockCallTimeSec)}",
        $"Сервер: {ClusterFormatting.CallSeconds(Process.AvgServerCallTimeSec)}",
        $"Среднее число потоков: {ClusterFormatting.Decimal(Process.AvgThreads)}",
        $"Превышение памяти: {ClusterFormatting.SecondsOrZero(Process.MemoryExcessTimeSec)}");
    public string StartedAtText => ClusterFormatting.DateWithSeconds(Process.StartedAt);
    public DateTime StartedAtSort => ClusterFormatting.ParseDateSort(Process.StartedAt);
    public string UuidTooltip => string.IsNullOrWhiteSpace(Process.Uuid) ? "-" : $"UUID: {Process.Uuid}";

    public override string ToString() => $"{HostText}:{PortText} (PID {PidText}) · {StateText}";

    public bool HasSamePresentation(ClusterProcessRow? other)
        => ReferenceEquals(this, other) || (other is not null && Process.HasSameContent(other.Process));
}

public sealed record ClusterParametersPresentation(
    string NameText,
    string AddressText,
    string UuidText,
    string LoadBalancingText,
    string FaultToleranceText,
    string SecurityLevelText,
    string AuditText,
    string ExpirationTimeoutText,
    string LifetimeLimitText,
    string MaxMemoryText,
    string MaxMemoryTimeLimitText,
    string ErrorsThresholdText,
    string KillProblemProcessesText,
    string KillByMemoryWithDumpText,
    string PingPeriodText,
    string PingTimeoutText,
    string RestartScheduleText)
{
    public static ClusterParametersPresentation Create(OneCClusterInfo cluster) => new(
        NameText: cluster.NameText,
        AddressText: cluster.Host is null || cluster.Port is null ? "-" : $"{cluster.Host}:{cluster.Port}",
        UuidText: string.IsNullOrWhiteSpace(cluster.Uuid) ? "-" : cluster.Uuid,
        LoadBalancingText: ClusterFormatting.LoadBalancing(cluster.LoadBalancingMode),
        FaultToleranceText: cluster.SessionFaultToleranceLevel?.ToString(CultureInfo.InvariantCulture) ?? "-",
        SecurityLevelText: ClusterFormatting.SecurityLevel(cluster.SecurityLevel),
        AuditText: ClusterFormatting.BoolFlag(cluster.AllowAccessRightAuditEventsRecording),
        ExpirationTimeoutText: ClusterFormatting.SecondsOrZero(cluster.ExpirationTimeout),
        LifetimeLimitText: ClusterFormatting.OptionalSeconds(cluster.LifetimeLimit),
        MaxMemoryText: ClusterFormatting.OptionalKilobytesLimit(cluster.MaxMemorySizeKb),
        MaxMemoryTimeLimitText: ClusterFormatting.OptionalSeconds(cluster.MaxMemoryTimeLimit),
        ErrorsThresholdText: ClusterFormatting.OptionalPercent(cluster.ErrorsCountThreshold),
        KillProblemProcessesText: ClusterFormatting.BoolFlag(cluster.KillProblemProcesses),
        KillByMemoryWithDumpText: ClusterFormatting.BoolFlag(cluster.KillByMemoryWithDump),
        PingPeriodText: ClusterFormatting.OptionalMilliseconds(cluster.PingPeriodMs),
        PingTimeoutText: ClusterFormatting.OptionalMilliseconds(cluster.PingTimeoutMs),
        RestartScheduleText: string.IsNullOrWhiteSpace(cluster.RestartSchedule) ? "Не задано" : cluster.RestartSchedule);
}
