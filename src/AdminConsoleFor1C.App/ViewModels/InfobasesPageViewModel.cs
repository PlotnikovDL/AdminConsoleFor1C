using System.Collections.ObjectModel;
using System.ComponentModel;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class InfobasesPageViewModel : ObservableObject
{
    private readonly OneCInfobaseInventoryReader reader;
    private readonly ServerConnectionRegistry registry;
    private readonly OneCClusterSnapshotCache? snapshotCache;
    private readonly Dictionary<Guid, OneCInfobaseServerInventory> snapshots = [];
    private Task? activationTask;
    private Task? readTask;
    private CancellationTokenSource? refreshCts;
    private bool activationRequested;
    private bool isActivating;
    private int pendingTotal;
    private int pendingCompleted;

    public InfobasesPageViewModel(
        IOneCInfobaseClient client,
        ServerConnectionRegistry registry,
        OneCClusterSnapshotCache? snapshotCache = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        this.snapshotCache = snapshotCache;
        reader = new(client);
        Scope = new("Общий список баз", "Имя, описание, сервер или кластер");
        Scope.CanEditScope = CanEdit;
        Scope.PropertyChanged += Scope_PropertyChanged;
        Scope.ScopeChanged += Scope_Changed;

        // Registry and view models are cached for the application lifetime by the DI container.
        this.registry.PropertyChanged += Registry_PropertyChanged;
        this.registry.ConnectionsChanged += Registry_ConnectionsChanged;
        if (this.registry.Entries.Count > 0)
            SynchronizeConnections();
    }

    public ServerConnectionRegistry Registry => registry;
    public ServerScopeFilterViewModel Scope { get; }

    public ObservableCollection<ServerConnectionItemViewModel> Connections { get; } = [];
    public ObservableCollection<ServerConnectionFilter> ConnectionFilters => Scope.ConnectionFilters;
    public ObservableCollection<ServerClusterFilter> Clusters => Scope.Clusters;
    public ObservableCollection<ServerInfobaseFilter> InfobaseFilters => Scope.InfobaseFilters;
    public ObservableCollection<ServerInfobaseRow> Infobases { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyPropertyChangedFor(nameof(CanCreate))]
    [NotifyPropertyChangedFor(nameof(CanManageSelected))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    [NotifyPropertyChangedFor(nameof(IsUpdating))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreate))]
    [NotifyPropertyChangedFor(nameof(CanManageSelected))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    [NotifyPropertyChangedFor(nameof(CreationHint))]
    [NotifyPropertyChangedFor(nameof(ListSummary))]
    public partial ServerConnectionItemViewModel? SelectedServer { get; set; }

    [ObservableProperty] public partial bool IsAutoRefreshEnabled { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "Загрузка информационных баз…";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; set; }
    [ObservableProperty] public partial InfoBarSeverity MessageSeverity { get; set; } = InfoBarSeverity.Informational;

    public ServerConnectionFilter? ConnectionFilter
    {
        get => Scope.ConnectionFilter;
        set => Scope.ConnectionFilter = value;
    }

    public ServerClusterFilter? SelectedCluster
    {
        get => Scope.SelectedCluster;
        set => Scope.SelectedCluster = value;
    }

    public ServerInfobaseFilter? InfobaseFilter
    {
        get => Scope.InfobaseFilter;
        set => Scope.InfobaseFilter = value;
    }

    public string SearchText
    {
        get => Scope.SearchText;
        set => Scope.SearchText = value;
    }

    public bool IsLoaded => registry.IsLoaded;
    public string? DiscoveryError => registry.DiscoveryError;
    public bool HasDiscoveryError => registry.HasDiscoveryError;
    public bool CanEdit => !IsBusy && registry.CanEdit;
    public bool IsUpdating => IsBusy || isActivating || registry.IsBusy;
    public bool CanCancel => refreshCts is { IsCancellationRequested: false };
    public bool CanManageSelected => CanEdit && SelectedServer is not null;
    public bool CanRemoveSelected => CanManageSelected && SelectedServer is { IsDiscovered: false };
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    private IEnumerable<ServerConnectionItemViewModel> ScopedConnections
        => Connections.Where(c => ConnectionFilter?.Id is not { } id || c.Profile.Id == id);

    public OneCClusterInfo? CreationCluster => SelectedServer is { IsConnected: true } server
        && SelectedCluster is { IsAll: false } cluster
        && cluster.ServerId == server.Profile.Id
        && snapshots.TryGetValue(server.Profile.Id, out var snapshot)
        && snapshot.Profile == server.Profile
            ? snapshot.Clusters.FirstOrDefault(c => SameId(c.Uuid, cluster.ClusterUuid))
            : null;

    public bool CanCreate => CanManageSelected
        && CreationCluster is { DetailsMessage: null or "" }
        && SelectedServer?.LocalService is null or { State: "Running" }
        && string.IsNullOrWhiteSpace(SelectedServer?.Warning);

    public string ConnectionErrors => string.Join("\n", ScopedConnections
        .Where(c => !string.IsNullOrWhiteSpace(c.Error))
        .Select(c => $"{c.Name}: {c.Error}"));

    public bool HasConnectionError => !string.IsNullOrWhiteSpace(ConnectionErrors);
    public InfoBarSeverity ConnectionErrorSeverity => ScopedConnections.Any(c => c.IsConnected) ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

    public string ConnectionWarnings => string.Join("\n", ScopedConnections
        .Where(c => !string.IsNullOrWhiteSpace(c.Warning))
        .Select(c => $"{c.Name}: {c.Warning}"));

    public bool HasConnectionWarning => !string.IsNullOrWhiteSpace(ConnectionWarnings);

    public string CreationHint
    {
        get
        {
            if (CanCreate) return "Новая база создаётся пустой, без конфигурации.";
            if (SelectedServer is { Warning: not null and not "" })
                return "Для создания базы выберите точную сборку платформы (совпадающую до 4-й цифры).";
            return "Для создания базы выберите конкретный сервер и кластер.";
        }
    }

    public string ListSummary => $"Баз: {Infobases.Count} из {ScopedRows().Count()} · {CreationHint}";

    public string EmptyStateText => Connections.Count == 0 ? "Добавьте сервер, чтобы просматривать базы."
        : !ScopedConnections.Any(c => c.IsMonitoring) ? "Нажмите «Обновить», чтобы получить базы выбранного сервера или всех серверов."
        : HasConnectionError ? ScopedConnections.Any(c => c.IsConnected)
            ? "Список баз получен не полностью. Проверьте состояние серверов и сообщения подключения."
            : "Не удалось получить базы. Проверьте состояние серверов и сообщения подключения."
        : !string.IsNullOrWhiteSpace(SearchText) || InfobaseFilter is { IsAll: false } ? "По выбранным фильтрам базы не найдены."
        : "В выбранных кластерах пока нет баз.";

    public Task ActivateAsync()
    {
        activationRequested = true;
        if (activationTask is { IsCompleted: false }) return activationTask;
        return activationTask = ActivateCoreAsync();
    }

    private async Task ActivateCoreAsync()
    {
        isActivating = true;
        OnPropertyChanged(nameof(IsUpdating));
        try
        {
            do
            {
                activationRequested = false;
                if (readTask is { IsCompleted: false } pendingRead) await pendingRead;
                await registry.WaitForIdleAsync();
                await LoadAsync();
                if (!registry.IsLoaded) return;
                HydrateFromCache();
                await RefreshAsync();
            } while (activationRequested);
        }
        finally
        {
            isActivating = false;
            OnPropertyChanged(nameof(IsUpdating));
        }
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await registry.LoadAsync();
            SynchronizeConnections();
            if (!registry.IsLoaded)
                ShowMessage(registry.LoadError ?? "Не удалось загрузить подключения.", InfoBarSeverity.Error);
        }
        finally { IsBusy = false; }
    }

    public async Task RefreshServersAsync(CancellationToken cancellationToken = default)
    {
        await registry.RefreshLocalConnectionsAsync(cancellationToken);
        SynchronizeConnections();
    }

    public void SelectServer(Guid id) => Scope.SelectServer(id);

    private void HydrateFromCache()
    {
        if (snapshotCache is null || Connections.Count == 0) return;
        var hydratedAny = false;
        foreach (var connection in Connections)
        {
            if (snapshots.ContainsKey(connection.Profile.Id)) continue;
            if (connection.LocalService is { State: not "Running" }) continue;
            if (!snapshotCache.TryGet(connection.Profile, requireSessions: false, out var cached) || cached is null)
                continue;
            connection.IsMonitoring = true;
            ApplySnapshot(connection, new(cached.Profile, cached.Clusters, null, cached.UpdatedAt, cached.Warning), writeToCache: false);
            hydratedAny = true;
        }
        if (hydratedAny) RebuildServerFilters();
    }

    private void SynchronizeConnections()
    {
        foreach (var old in Connections.Where(c => !registry.Entries.Any(saved => saved.Profile == c.Profile)).ToArray())
        {
            Connections.Remove(old);
            snapshots.Remove(old.Profile.Id);
        }
        foreach (var source in registry.Entries)
        {
            var item = Connections.FirstOrDefault(c => c.Profile == source.Profile);
            if (item is null || item.IsDiscovered != source.IsDiscovered)
            {
                var previous = item;
                if (previous is not null) Connections.Remove(previous);
                item = new(source.Profile)
                {
                    IsDiscovered = source.IsDiscovered,
                    IsMonitoring = previous?.IsMonitoring ?? false,
                    IsConnected = previous?.IsConnected ?? false,
                    Status = previous?.Status ?? "Не подключён",
                    Error = previous?.Error,
                    Warning = previous?.Warning
                };
                Connections.Add(item);
            }
            item.LocalService = source.LocalService;
        }
        RebuildServerFilters();
    }

    private void RebuildServerFilters()
    {
        Scope.Rebuild(
            Connections,
            c => c.IsConnected && snapshots.TryGetValue(c.Profile.Id, out var snapshot) && snapshot.Profile == c.Profile
                ? snapshot.Clusters : null,
            includeOrphanSessionInfobases: false,
            IsUnavailable);
    }

    private bool IsUnavailable(Guid? serverId, string? clusterUuid, bool clusterList)
    {
        var connection = ScopedConnections.FirstOrDefault(c => c.Profile.Id == serverId);
        if (connection is null || string.IsNullOrWhiteSpace(connection.Error)) return false;
        if (!snapshots.TryGetValue(connection.Profile.Id, out var snapshot) || snapshot.Profile != connection.Profile) return true;
        return !clusterList && snapshot.Clusters.Any(c => SameId(c.Uuid, clusterUuid) && !string.IsNullOrWhiteSpace(c.DetailsMessage));
    }

    private IEnumerable<(OneCServerConnectionProfile Profile, OneCClusterInfo Cluster)> ScopedClusters()
        => ScopedConnections
            .Where(c => c.IsConnected && snapshots.TryGetValue(c.Profile.Id, out var snapshot) && snapshot.Profile == c.Profile)
            .SelectMany(c => snapshots[c.Profile.Id].Clusters.Select(cluster => (c.Profile, cluster)));

    private IEnumerable<ServerInfobaseRow> ScopedRows()
        => ScopedClusters()
            .Where(x => Scope.MatchesCluster(x.Profile.Id, x.Cluster.Uuid))
            .SelectMany(x => x.Cluster.Infobases.Select(infobase => new ServerInfobaseRow(x.Profile, x.Cluster, infobase)));

    [RelayCommand(CanExecute = nameof(CanManageSelected))]
    private Task ConnectSelectedAsync() => ReadScopeAsync(SelectedServer?.Profile.Id);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ConnectAllAsync() => ReadScopeAsync(null);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    public Task RefreshAsync() => ReadScopeAsync(Scope.RefreshServerId);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RefreshAllAsync() => ReadScopeAsync(null);

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelRefresh()
    {
        var cts = refreshCts;
        if (cts is null || cts.IsCancellationRequested) return;
        activationRequested = false;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        OnPropertyChanged(nameof(CanCancel));
        CancelRefreshCommand.NotifyCanExecuteChanged();
    }

    private Task ReadScopeAsync(Guid? serverId)
    {
        if (readTask is { IsCompleted: false }) return readTask;
        return readTask = ReadScopeCoreAsync(serverId);
    }

    private async Task ReadScopeCoreAsync(Guid? serverId)
    {
        if (IsBusy || !registry.IsLoaded) return;
        IsBusy = true;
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
            await RefreshServersAsync(cts.Token);
            var selected = Connections.Where(c => serverId is null || c.Profile.Id == serverId).ToArray();
            foreach (var connection in selected)
            {
                previousStatuses[connection.Profile.Id] = connection.Status;
                previousMonitoring[connection.Profile.Id] = connection.IsMonitoring;
                connection.IsMonitoring = true;
                connection.Status = "Подключение…";
            }
            available = selected.Where(c => c.LocalService is null or { State: "Running" }).ToArray();
            var stopped = selected.Except(available).ToArray();
            foreach (var item in stopped)
                SetFailure(item, "Локальная служба агента не работает. Запустите её в разделе «Службы», затем обновите список.");

            pendingTotal = available.Length;
            pendingCompleted = 0;
            if (stopped.Length > 0 || pendingTotal > 0)
                RebuildServerFilters();

            var profiles = available.Select(c => c.Profile).ToArray();
            await foreach (var result in reader.ReadEachAsync(profiles, id => registry.GetPassword(id), cts.Token))
            {
                pendingCompleted++;
                // Another page may edit profiles or refresh discovery while the server read is pending.
                var connection = Connections.FirstOrDefault(c => c.Profile == result.Profile);
                if (connection is not null)
                {
                    completedIds.Add(result.Profile.Id);
                    if (result.Error is { } error)
                        SetFailure(connection, error);
                    else
                        ApplySnapshot(connection, result, writeToCache: true);
                }
                RebuildServerFilters();
            }

            if (available.Length == 0 && stopped.Length == 0)
                RebuildServerFilters();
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
            ShowMessage("Обновление отменено.", InfoBarSeverity.Informational);
            RebuildServerFilters();
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            refreshCts = null;
            pendingTotal = 0;
            pendingCompleted = 0;
            IsBusy = false;
            OnPropertyChanged(nameof(CanCancel));
            CancelRefreshCommand.NotifyCanExecuteChanged();
            UpdateStatusText();
        }
    }

    private void ApplySnapshot(ServerConnectionItemViewModel connection, OneCInfobaseServerInventory result, bool writeToCache)
    {
        snapshots[result.Profile.Id] = result;
        connection.IsConnected = true;
        connection.Warning = result.Warning;
        var errors = result.Clusters
            .Where(c => !string.IsNullOrWhiteSpace(c.DetailsMessage))
            .Select(c => $"{c.NameText}: {c.DetailsMessage}")
            .ToArray();
        connection.Error = errors.Length == 0 ? null : string.Join("\n", errors);
        connection.Status = errors.Length > 0
            ? "Частичные данные · проверьте сообщения подключения"
            : $"Баз: {result.Clusters.Sum(c => c.Infobases.Count)} · кластеров: {result.Clusters.Count} · {result.UpdatedAt:HH:mm:ss}";
        if (writeToCache)
            snapshotCache?.Set(result.Profile, result.Clusters, result.UpdatedAt, includesSessions: false, result.Warning);
    }

    private void SetFailure(ServerConnectionItemViewModel connection, string error)
    {
        snapshots.Remove(connection.Profile.Id);
        snapshotCache?.Invalidate(connection.Profile.Id);
        connection.IsConnected = false;
        connection.Warning = null;
        connection.Error = error;
        connection.Status = connection.LocalService is { State: not "Running" } ? "Локальная служба не работает" : "Ошибка подключения";
    }

    public async Task RemoveSelectedServerAsync()
    {
        if (!CanRemoveSelected || SelectedServer is not { } selected) return;
        try
        {
            await registry.RemoveConnectionAsync(selected.Profile.Id);
            SynchronizeConnections();
        }
        catch (Exception ex) { ShowMessage(ex.Message, InfoBarSeverity.Error); }
    }

    private void RebuildInfobases()
    {
        Infobases.Clear();
        var search = SearchText.Trim();
        foreach (var row in ScopedRows()
            .Where(r => Scope.MatchesInfobase(r.Profile.Id, r.Cluster.Uuid, r.Infobase.Uuid))
            .Where(r => search.Length == 0 || $"{r.NameText} {r.DescriptionText} {r.ServerText} {r.Profile.EndpointAddress} {r.PlatformText} {r.ClusterText}"
                .Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(r => r.NameText).ThenBy(r => r.ServerText).ThenBy(r => r.ClusterText))
        {
            Infobases.Add(row);
        }
        UpdateStatusText();
        foreach (var property in new[]
        {
            nameof(ListSummary), nameof(EmptyStateText),
            nameof(ConnectionErrors), nameof(HasConnectionError), nameof(ConnectionErrorSeverity),
            nameof(ConnectionWarnings), nameof(HasConnectionWarning),
            nameof(CanCreate), nameof(CreationHint)
        })
        {
            OnPropertyChanged(property);
        }
    }

    private void UpdateStatusText()
    {
        var errorCount = Connections.Count(c => c.Error is { Length: > 0 });
        var progress = pendingTotal > 0 ? $" · обновление {pendingCompleted} из {pendingTotal}…" : string.Empty;
        Status = $"Серверов: {Connections.Count} · подключено: {Connections.Count(c => c.IsConnected)} · показывается баз: {Infobases.Count}"
            + (errorCount > 0 ? $" · с ошибками: {errorCount}" : string.Empty)
            + progress;
    }

    public void ShowMessage(string text, InfoBarSeverity severity) { MessageSeverity = severity; Message = text; }

    private void Registry_ConnectionsChanged(object? sender, EventArgs e) => SynchronizeConnections();

    private void Registry_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ServerConnectionRegistry.DiscoveryError) or nameof(ServerConnectionRegistry.HasDiscoveryError))
        {
            OnPropertyChanged(nameof(DiscoveryError));
            OnPropertyChanged(nameof(HasDiscoveryError));
            return;
        }

        if (e.PropertyName is not (nameof(ServerConnectionRegistry.IsBusy) or nameof(ServerConnectionRegistry.IsLoaded) or nameof(ServerConnectionRegistry.CanEdit)))
            return;

        Scope.CanEditScope = CanEdit;
        foreach (var property in new[]
        {
            nameof(IsLoaded), nameof(CanEdit), nameof(CanManageSelected), nameof(CanRemoveSelected),
            nameof(CanCreate), nameof(CreationHint), nameof(ListSummary), nameof(IsUpdating)
        })
        {
            OnPropertyChanged(property);
        }
        NotifyCommands();
    }

    private void Scope_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ServerScopeFilterViewModel.ConnectionFilter):
                OnPropertyChanged(nameof(ConnectionFilter));
                break;
            case nameof(ServerScopeFilterViewModel.SelectedConnection):
                SelectedServer = Scope.SelectedConnection;
                break;
            case nameof(ServerScopeFilterViewModel.SelectedCluster):
                OnPropertyChanged(nameof(SelectedCluster));
                OnPropertyChanged(nameof(CanCreate));
                OnPropertyChanged(nameof(CreationHint));
                break;
            case nameof(ServerScopeFilterViewModel.InfobaseFilter):
                OnPropertyChanged(nameof(InfobaseFilter));
                break;
            case nameof(ServerScopeFilterViewModel.SearchText):
                OnPropertyChanged(nameof(SearchText));
                break;
        }
    }

    private void Scope_Changed(object? sender, EventArgs e) => RebuildInfobases();

    partial void OnSelectedServerChanged(ServerConnectionItemViewModel? value) => NotifyCommands();

    partial void OnIsBusyChanged(bool value)
    {
        Scope.CanEditScope = CanEdit;
        NotifyCommands();
        OnPropertyChanged(nameof(CreationHint));
        OnPropertyChanged(nameof(ListSummary));
    }

    private static bool SameId(string? left, string? right) => ServerScopeFilterViewModel.UuidEquals(left, right);

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        RefreshAllCommand.NotifyCanExecuteChanged();
        ConnectAllCommand.NotifyCanExecuteChanged();
        ConnectSelectedCommand.NotifyCanExecuteChanged();
        CancelRefreshCommand.NotifyCanExecuteChanged();
    }
}

public sealed record ServerInfobaseRow(OneCServerConnectionProfile Profile, OneCClusterInfo Cluster, OneCInfobaseSummaryInfo Infobase)
{
    public string NameText => Infobase.NameText;
    public string DescriptionText => Infobase.DescriptionText;
    public string ServerText => ServerConnectionPresentation.DisplayName(Profile, Environment.MachineName);
    public string ServerDetails => $"{Profile.EndpointLabel} · Платформа: {Profile.PlatformVersion}";
    public string PlatformText => Profile.PlatformVersion;
    public string ClusterDisplayText => ServerDataScopePresentation.ClusterCaption(Cluster.NameText, Cluster.AddressText);
    public string ClusterText => $"{Cluster.NameText} · {Cluster.AddressText}";
    public override string ToString() => $"{NameText} · {ServerText} · {ClusterText}";
}
