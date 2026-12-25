using System.Collections.ObjectModel;
using System.ComponentModel;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Collections;
using AdminConsoleFor1C.Core.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class SessionsPageViewModel : ObservableObject, IDisposable
{
    private readonly IOneCServerSessionClient client;
    private readonly OneCServerSessionInventoryReader reader;
    private readonly ServerConnectionRegistry registry;
    private readonly OneCClusterSnapshotCache? snapshotCache;
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private Task? loadTask;
    private Task? activationTask;
    private CancellationTokenSource? refreshCts;
    private bool activationRequested;
    private bool isOperationBusy;
    private bool updatingSelectedConnection;
    private bool updatingQuickFilters;
    private int pendingTotal;
    private int pendingCompleted;
    private int disposed;

    public SessionsPageViewModel(
        IOneCServerSessionClient client,
        ServerConnectionRegistry registry,
        OneCClusterSnapshotCache? snapshotCache = null)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        this.snapshotCache = snapshotCache;
        reader = new(client);
        Scope = new("Общий список сеансов", "Пользователь, компьютер или приложение");
        Scope.CanEditScope = CanEdit;
        Scope.PropertyChanged += Scope_PropertyChanged;
        Scope.ScopeChanged += Scope_Changed;
        Scope.ConnectionChanged += Scope_ConnectionChanged;

        // Registry and view models are cached for the application lifetime by the DI container.
        this.registry.PropertyChanged += Registry_PropertyChanged;
        this.registry.ConnectionsChanged += Registry_ConnectionsChanged;
        if (this.registry.Entries.Count > 0)
            SynchronizeConnections();
    }

    public event EventHandler? ScopeConnectionChanged;
    public event EventHandler? SessionsRebuilding;
    public event EventHandler? SessionsRebuilt;

    public ServerConnectionRegistry Registry => registry;
    public IOneCServerSessionClient Client => client;
    public ServerScopeFilterViewModel Scope { get; }

    public ObservableCollection<ServerConnectionItemViewModel> Connections { get; } = [];
    public ObservableCollection<ServerSessionRow> Sessions { get; } = [];
    public ObservableCollection<ServerConnectionFilter> ConnectionFilters => Scope.ConnectionFilters;
    public ObservableCollection<ServerClusterFilter> Clusters => Scope.Clusters;
    public ObservableCollection<ServerInfobaseFilter> InfobaseFilters => Scope.InfobaseFilters;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManageSelected))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    [NotifyPropertyChangedFor(nameof(SelectedConnectionError))]
    [NotifyPropertyChangedFor(nameof(ConnectionErrorCount))]
    public partial ServerConnectionItemViewModel? SelectedConnection { get; set; }

    [ObservableProperty] public partial bool IsAutoRefreshEnabled { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; set; }
    [ObservableProperty] public partial InfoBarSeverity MessageSeverity { get; set; } = InfoBarSeverity.Informational;
    [ObservableProperty] public partial string Status { get; set; } = "Добавьте сервер для просмотра сеансов";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailsSession))]
    [NotifyPropertyChangedFor(nameof(IsDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    [NotifyPropertyChangedFor(nameof(CanTerminateDetailsSession))]
    public partial ServerSessionRow? DetailsSession { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial ServerSessionRow? PrimarySelectedSession { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasActiveQuickFilters))]
    public partial bool FilterDesignerOnly { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasActiveQuickFilters))]
    public partial bool FilterBackgroundJobsOnly { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasActiveQuickFilters))]
    public partial bool FilterBlockedOnly { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasActiveQuickFilters))]
    public partial bool FilterHibernateOnly { get; set; }

    public int DesignerCount { get; private set; }
    public int BackgroundJobCount { get; private set; }
    public int BlockedCount { get; private set; }
    public int HibernateCount { get; private set; }
    public string DesignerFilterLabel => DesignerCount > 0 ? $"Конфигуратор ({DesignerCount})" : "Конфигуратор";
    public string BackgroundJobFilterLabel => BackgroundJobCount > 0 ? $"Фоновые ({BackgroundJobCount})" : "Фоновые";
    public string BlockedFilterLabel => BlockedCount > 0 ? $"С блокировками ({BlockedCount})" : "С блокировками";
    public string HibernateFilterLabel => HibernateCount > 0 ? $"Спящие ({HibernateCount})" : "Спящие";
    public bool HasActiveQuickFilters => FilterDesignerOnly || FilterBackgroundJobsOnly || FilterBlockedOnly || FilterHibernateOnly;
    public bool HasDetailsSession => DetailsSession is not null;
    public bool CanToggleDetailsPane => HasDetailsSession || PrimarySelectedSession is not null;
    public bool IsDetailsPaneOpen
    {
        get => HasDetailsSession;
        set
        {
            if (!value)
            {
                DetailsSession = null;
            }
            else if (DetailsSession is null && PrimarySelectedSession is { } row)
            {
                DetailsSession = row;
            }
        }
    }
    public bool CanTerminateDetailsSession => CanEdit && DetailsSession is { } row && !HasPatchWarningFor([row]);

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

    public bool IsBusy => isOperationBusy || registry.IsBusy;
    public bool IsLoaded => registry.IsLoaded;
    public string? DiscoveryError => registry.DiscoveryError;
    public bool HasDiscoveryError => registry.HasDiscoveryError;
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public bool CanEdit => IsLoaded && !IsBusy;
    public bool CanCancel => refreshCts is { IsCancellationRequested: false };
    public bool CanManageSelected => CanEdit && SelectedConnection is not null;
    public bool CanRemoveSelected => CanManageSelected && SelectedConnection is { IsDiscovered: false };

    private Guid? RefreshServerId => Scope.RefreshServerId;
    private IEnumerable<ServerConnectionItemViewModel> CurrentScope
        => Connections.Where(c => RefreshServerId is not { } id || c.Profile.Id == id);

    public string SelectedConnectionError => string.Join("\n", CurrentScope
        .Where(c => !string.IsNullOrWhiteSpace(c.Error))
        .Select(c => $"{c.Name}: {c.Error}"));

    public int ConnectionErrorCount => CurrentScope.Count(c => !string.IsNullOrWhiteSpace(c.Error));

    public InfoBarSeverity ConnectionErrorSeverity => CurrentScope.Any(c => c.IsConnected)
        ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

    public bool HasConnectionError => !string.IsNullOrWhiteSpace(SelectedConnectionError);

    public string ConnectionWarnings => string.Join("\n", CurrentScope
        .Where(c => !string.IsNullOrWhiteSpace(c.Warning))
        .Select(c => $"{c.Name}: {c.Warning}"));

    public int ConnectionWarningCount => CurrentScope.Count(c => !string.IsNullOrWhiteSpace(c.Warning));

    public bool HasConnectionWarning => !string.IsNullOrWhiteSpace(ConnectionWarnings);

    public string EmptyStateText
    {
        get
        {
            if (Connections.Count == 0) return "Добавьте сервер, чтобы просматривать сеансы.";
            var scope = CurrentScope.ToArray();
            if (!scope.Any(c => c.IsMonitoring))
                return "Нажмите «Обновить», чтобы получить сеансы выбранной области.";
            if (scope.Any(c => c.IsMonitoring && !string.IsNullOrWhiteSpace(c.Error)))
                return scope.Any(c => c.IsConnected && c.Snapshot is not null)
                    ? "Данные о сеансах неполные. Проверьте состояние серверов и сообщения подключения."
                    : "Не удалось получить сеансы. Проверьте состояние серверов и сообщения подключения.";
            if (HasActiveQuickFilters)
                return "Сеансы не найдены с учётом активных быстрых фильтров. Сбросьте фильтры или измените поиск.";
            return "Сеансы не найдены. Проверьте выбранные кластер, базу и поиск.";
        }
    }

    public string? GetPassword(Guid id) => registry.GetPassword(id);

    public void SelectScope(Guid? serverId, string? clusterUuid = null, string? infobaseUuid = null)
        => Scope.SelectScope(serverId, clusterUuid, infobaseUuid);

    public bool HasPatchWarningFor(IEnumerable<ServerSessionRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            var connection = Connections.FirstOrDefault(c => c.Profile.Id == row.Profile.Id);
            if (connection is { Warning: not null and not "" })
                return true;
        }
        return false;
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
        HydrateFromCache();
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

    public async Task WaitForIdleAsync()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try
        {
            await operationGate.WaitAsync();
            operationGate.Release();
        }
        catch (ObjectDisposedException ex)
        {
            System.Diagnostics.Trace.TraceInformation($"SessionsPageViewModel disposed while waiting for idle: {ex.Message}");
        }
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try { await operationGate.WaitAsync(); }
        catch (ObjectDisposedException ex)
        {
            System.Diagnostics.Trace.TraceInformation($"SessionsPageViewModel disposed before operation start: {ex.Message}");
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
                System.Diagnostics.Trace.TraceInformation($"SessionsPageViewModel disposed during operation: {ex.Message}");
            }
            if (Volatile.Read(ref disposed) == 0)
                NotifyBusyChanged();
        }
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

    public Task RefreshLocalConnectionsAsync(CancellationToken cancellationToken = default)
        => registry.RefreshLocalConnectionsAsync(cancellationToken);

    public async Task SaveConnectionAsync(OneCServerConnectionProfile profile, string? password, bool rememberPassword = false)
    {
        if (!CanEdit) throw new InvalidOperationException("Дождитесь завершения текущей операции.");
        await registry.SaveConnectionAsync(profile, new OneCServerCredentialsInput(password, rememberPassword));
        SynchronizeConnections();
        SelectedConnection = Connections.FirstOrDefault(c => c.Profile.Id == profile.Id);
    }

    public async Task RemoveConnectionByIdAsync(Guid connectionId)
    {
        if (!CanEdit) return;
        try
        {
            var wasSelected = SelectedConnection?.Profile.Id == connectionId;
            await registry.RemoveConnectionAsync(connectionId);
            SynchronizeConnections();
            if (wasSelected)
                SelectedConnection = null;
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    public Task RemoveSelectedAsync()
    {
        if (!CanRemoveSelected || SelectedConnection is not { } selected) return Task.CompletedTask;
        return RemoveConnectionByIdAsync(selected.Profile.Id);
    }

    private void HydrateFromCache()
    {
        if (snapshotCache is null || Connections.Count == 0) return;
        var hydratedAny = false;
        foreach (var connection in Connections)
        {
            if (connection.Snapshot is not null) continue;
            if (connection.LocalService is { State: not "Running" }) continue;
            if (!snapshotCache.TryGet(connection.Profile, requireSessions: true, out var cached) || cached is null)
                continue;
            connection.IsMonitoring = true;
            ApplySnapshot(connection, new(cached.Clusters, cached.UpdatedAt, cached.Warning), writeToCache: false);
            hydratedAny = true;
        }
        if (hydratedAny) RebuildFilters();
    }

    private void SynchronizeConnections()
    {
        foreach (var old in Connections.Where(c => !registry.Entries.Any(e => e.Profile == c.Profile)).ToArray())
            Connections.Remove(old);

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
                    Warning = previous?.Warning,
                    Snapshot = previous?.Snapshot
                };
                Connections.Add(item);
            }
            item.LocalService = entry.LocalService;
        }
        RebuildFilters();
    }

    [RelayCommand(CanExecute = nameof(CanManageSelected))]
    private async Task ConnectSelectedAsync()
    {
        if (SelectedConnection is not { } connection) return;
        await RefreshConnectionsAsync(() => connection.Profile.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RefreshAllAsync() => RefreshConnectionsAsync(() => null);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ConnectAllAsync() => RefreshAllAsync();

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RefreshScopeAsync() => RefreshConnectionsAsync(() => RefreshServerId);

    [RelayCommand(CanExecute = nameof(HasActiveQuickFilters))]
    public void ClearQuickFilters()
    {
        if (!HasActiveQuickFilters) return;
        updatingQuickFilters = true;
        try
        {
            FilterDesignerOnly = false;
            FilterBackgroundJobsOnly = false;
            FilterBlockedOnly = false;
            FilterHibernateOnly = false;
        }
        finally
        {
            updatingQuickFilters = false;
        }
        ClearQuickFiltersCommand.NotifyCanExecuteChanged();
        RebuildSessions();
    }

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
                    RebuildFilters();

                var profiles = available.Select(c => c.Profile).ToArray();
                await foreach (var result in reader.ReadEachAsync(profiles, id => registry.GetPassword(id), cts.Token))
                {
                    pendingCompleted++;
                    var current = Connections.FirstOrDefault(c => c.Profile == result.Profile);
                    if (current is not null)
                    {
                        completedIds.Add(result.Profile.Id);
                        if (result.Snapshot is not null && result.Error is null)
                            ApplySnapshot(current, result.Snapshot, writeToCache: true);
                        else
                            SetFailure(current, result.Error ?? "Ошибка подключения");
                    }
                    RebuildFilters();
                }

                if (available.Length == 0 && stopped.Length == 0)
                    RebuildFilters();
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                activationRequested = false;
                foreach (var connection in available)
                {
                    if (completedIds.Contains(connection.Profile.Id)) continue;
                    var current = Connections.FirstOrDefault(c => c.Profile == connection.Profile);
                    if (current is null) continue;
                    var hasSnapshot = current.Snapshot is not null;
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
                RebuildFilters();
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

    private async Task ReadSingleConnectionAsync(ServerConnectionItemViewModel connection, CancellationToken cancellationToken)
    {
        connection.Status = "Подключение…";
        connection.Error = null;
        var password = GetPassword(connection.Profile.Id);
        try
        {
            if (connection.LocalService is { State: not "Running" })
                throw new InvalidOperationException("Локальная служба агента не работает. Запустите её в разделе «Службы», затем обновите список.");
            var snapshot = await client.ReadAsync(connection.Profile, password, cancellationToken);
            ApplySnapshot(connection, snapshot, writeToCache: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetFailure(connection, SecretRedactor.Redact(ex.Message, password));
        }
    }

    private void ApplySnapshot(ServerConnectionItemViewModel connection, OneCServerSessionSnapshot snapshot, bool writeToCache)
    {
        connection.Snapshot = snapshot;
        connection.IsConnected = true;
        connection.Warning = snapshot.Warning;
        var errors = snapshot.Clusters
            .Where(c => !string.IsNullOrWhiteSpace(c.DetailsMessage))
            .Select(c => $"{c.NameText}: {c.DetailsMessage}")
            .ToArray();
        connection.Error = errors.Length > 0 ? string.Join("\n", errors) : null;
        connection.Status = errors.Length > 0
            ? "Частичные данные · проверьте сообщения подключения"
            : $"Кластеров: {snapshot.Clusters.Count} · баз: {snapshot.Clusters.Sum(c => c.Infobases.Count)} · сеансов: {snapshot.Clusters.Sum(c => c.Sessions.Count)} · {snapshot.UpdatedAt:HH:mm:ss}";
        if (writeToCache)
            snapshotCache?.Set(connection.Profile, snapshot.Clusters, snapshot.UpdatedAt, includesSessions: true, snapshot.Warning);
    }

    private void SetFailure(ServerConnectionItemViewModel connection, string error)
    {
        // Failed refresh must not leave stale sessions available for termination.
        connection.IsConnected = false;
        connection.Snapshot = null;
        connection.Warning = null;
        snapshotCache?.Invalidate(connection.Profile.Id);
        connection.Status = connection.LocalService is { State: not "Running" }
            ? "Локальная служба не работает" : "Ошибка подключения";
        connection.Error = error;
    }

    public Task TerminateAsync(IReadOnlyList<ServerSessionRow> rows, string reason)
    {
        if (!CanEdit || rows.Count == 0) return Task.CompletedTask;
        return RunOperationAsync(async () =>
        {
            Message = null;
            var success = 0;
            var errors = new List<string>();
            foreach (var group in rows.GroupBy(r => r.Profile.Id))
            {
                var connection = Connections.SingleOrDefault(c => c.Profile.Id == group.Key);
                if (connection is null || !connection.IsConnected || connection.Snapshot is null
                    || group.Any(r => r.Profile != connection.Profile))
                {
                    errors.Add("Параметры подключения изменились. Выберите сеансы заново.");
                    continue;
                }
                var password = GetPassword(group.Key);
                try
                {
                    var results = await client.TerminateAsync(connection.Profile, password,
                        group.Select(r => r.Target).ToArray(), reason);
                    success += results.Count(r => r.Success);
                    errors.AddRange(results.Where(r => !r.Success).Select(r => $"{connection.Name} · {r.SessionUuid}: {r.Message}"));
                }
                catch (Exception ex) { errors.Add(connection.Name + ": " + SecretRedactor.Redact(ex.Message, password)); }
                await ReadSingleConnectionAsync(connection, CancellationToken.None);
            }
            MessageSeverity = errors.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
            Message = $"Завершено сеансов: {success}." + (errors.Count > 0 ? "\n" + string.Join("\n", errors) : string.Empty);
            RebuildFilters();
        });
    }

    private IEnumerable<ServerSessionRow> AllRows() => Connections
        .Where(c => c.IsConnected && c.Snapshot is not null)
        .SelectMany(c => c.Snapshot!.Clusters.SelectMany(cluster => cluster.Sessions.Select(session => new ServerSessionRow(
            c.Profile, cluster.Uuid, cluster.NameText,
            cluster.Infobases.FirstOrDefault(b => UuidEquals(b.Uuid, session.InfobaseUuid))?.NameText ?? session.InfobaseText, session))));

    private void RebuildFilters()
    {
        Scope.Rebuild(
            Connections,
            static c => c.IsConnected && c.Snapshot is not null ? c.Snapshot.Clusters : null,
            includeOrphanSessionInfobases: true,
            IsUnavailable);
    }

    private bool IsUnavailable(Guid? serverId, string? clusterUuid, bool clusterList)
    {
        if (ConnectionFilter?.Id is { } id && serverId != id) return false;
        if (clusterList)
            return Connections.Any(c => c.Profile.Id == serverId && !c.IsConnected && !string.IsNullOrWhiteSpace(c.Error));
        var connection = Connections.FirstOrDefault(c => c.Profile.Id == serverId);
        return connection is { IsConnected: false, Error: not null and not "" }
            || connection?.Snapshot?.Clusters.Any(c => UuidEquals(c.Uuid, clusterUuid) && !string.IsNullOrWhiteSpace(c.DetailsMessage)) == true;
    }

    private static bool UuidEquals(string? left, string? right) => ServerScopeFilterViewModel.UuidEquals(left, right);

    private void RebuildSessions()
    {
        var search = SearchText.Trim();
        var scopedRows = AllRows()
            .Where(r => (ConnectionFilter?.Id is not { } id || r.Profile.Id == id)
                && Scope.MatchesCluster(r.Profile.Id, r.ClusterUuid)
                && Scope.MatchesInfobase(r.Profile.Id, r.ClusterUuid, r.Session.InfobaseUuid)
                && (string.IsNullOrWhiteSpace(search) || $"{r.ServerText} {r.ServerDetails} {r.ClusterName} {r.InfobaseName} {r.UserName} {r.Host} {r.Application} {r.ApplicationRaw} {r.SessionId} {r.ClientIpText} {r.RphostText} {r.LicenseTypeText}"
                    .Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            .ToArray();

        UpdateQuickFilterCounts(scopedRows);

        var typeFilterActive = FilterDesignerOnly || FilterBackgroundJobsOnly;
        var rows = scopedRows
            .Where(r => (!typeFilterActive || (FilterDesignerOnly && r.IsDesigner) || (FilterBackgroundJobsOnly && r.IsBackgroundJob))
                && (!FilterBlockedOnly || r.IsBlocked)
                && (!FilterHibernateOnly || r.IsHibernate))
            .OrderBy(r => r.ServerText).ThenBy(r => r.InfobaseName).ThenBy(r => r.UserName)
            .ToArray();

        var previousDetailsKey = DetailsSession?.SessionKey;
        SessionsRebuilding?.Invoke(this, EventArgs.Empty);
        ObservableCollectionReconciler.SyncByKey(
            Sessions,
            rows,
            static r => r.SessionKey,
            static (a, b) => a.HasSamePresentation(b),
            StringComparer.OrdinalIgnoreCase);
        if (previousDetailsKey is not null)
        {
            DetailsSession = Sessions.FirstOrDefault(r =>
                string.Equals(r.SessionKey, previousDetailsKey, StringComparison.OrdinalIgnoreCase));
        }
        SessionsRebuilt?.Invoke(this, EventArgs.Empty);
        UpdateStatusText();
        OnPropertyChanged(nameof(SelectedConnectionError));
        OnPropertyChanged(nameof(ConnectionErrorCount));
        OnPropertyChanged(nameof(HasConnectionError));
        OnPropertyChanged(nameof(ConnectionErrorSeverity));
        OnPropertyChanged(nameof(ConnectionWarnings));
        OnPropertyChanged(nameof(ConnectionWarningCount));
        OnPropertyChanged(nameof(HasConnectionWarning));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(CanTerminateDetailsSession));
    }

    private void UpdateQuickFilterCounts(IReadOnlyList<ServerSessionRow> scopedRows)
    {
        var designers = 0;
        var backgroundJobs = 0;
        var blocked = 0;
        var hibernate = 0;
        foreach (var row in scopedRows)
        {
            if (row.IsDesigner) designers++;
            if (row.IsBackgroundJob) backgroundJobs++;
            if (row.IsBlocked) blocked++;
            if (row.IsHibernate) hibernate++;
        }

        if (DesignerCount != designers)
        {
            DesignerCount = designers;
            OnPropertyChanged(nameof(DesignerCount));
            OnPropertyChanged(nameof(DesignerFilterLabel));
        }
        if (BackgroundJobCount != backgroundJobs)
        {
            BackgroundJobCount = backgroundJobs;
            OnPropertyChanged(nameof(BackgroundJobCount));
            OnPropertyChanged(nameof(BackgroundJobFilterLabel));
        }
        if (BlockedCount != blocked)
        {
            BlockedCount = blocked;
            OnPropertyChanged(nameof(BlockedCount));
            OnPropertyChanged(nameof(BlockedFilterLabel));
        }
        if (HibernateCount != hibernate)
        {
            HibernateCount = hibernate;
            OnPropertyChanged(nameof(HibernateCount));
            OnPropertyChanged(nameof(HibernateFilterLabel));
        }
    }

    private void UpdateStatusText()
    {
        var errors = Connections.Count(c => c.IsMonitoring && !string.IsNullOrWhiteSpace(c.Error));
        var progress = pendingTotal > 0 ? $" · обновление {pendingCompleted} из {pendingTotal}…" : string.Empty;
        Status = Connections.Count == 0
            ? "Добавьте сервер для просмотра сеансов"
            : $"Серверов: {Connections.Count} · подключено: {Connections.Count(c => c.IsConnected)} · показывается сеансов: {Sessions.Count}"
                + (errors > 0 ? $" · с ошибками: {errors}" : string.Empty)
                + progress;
    }

    public void ShowMessage(string message, InfoBarSeverity severity) { MessageSeverity = severity; Message = message; }
    public void ShowError(string message) => ShowMessage(message, InfoBarSeverity.Error);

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

    private void Scope_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ServerScopeFilterViewModel.ConnectionFilter):
                OnPropertyChanged(nameof(ConnectionFilter));
                break;
            case nameof(ServerScopeFilterViewModel.SelectedConnection):
                updatingSelectedConnection = true;
                try { SelectedConnection = Scope.SelectedConnection; }
                finally { updatingSelectedConnection = false; }
                break;
            case nameof(ServerScopeFilterViewModel.SelectedCluster):
                OnPropertyChanged(nameof(SelectedCluster));
                break;
            case nameof(ServerScopeFilterViewModel.InfobaseFilter):
                OnPropertyChanged(nameof(InfobaseFilter));
                break;
            case nameof(ServerScopeFilterViewModel.SearchText):
                OnPropertyChanged(nameof(SearchText));
                break;
        }
    }

    private void Scope_Changed(object? sender, EventArgs e) => RebuildSessions();
    private void Scope_ConnectionChanged(object? sender, EventArgs e)
    {
        DetailsSession = null;
        ScopeConnectionChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnFilterDesignerOnlyChanged(bool value) => OnQuickFilterChanged();
    partial void OnFilterBackgroundJobsOnlyChanged(bool value) => OnQuickFilterChanged();
    partial void OnFilterBlockedOnlyChanged(bool value) => OnQuickFilterChanged();
    partial void OnFilterHibernateOnlyChanged(bool value) => OnQuickFilterChanged();

    private void OnQuickFilterChanged()
    {
        if (updatingQuickFilters) return;
        ClearQuickFiltersCommand.NotifyCanExecuteChanged();
        RebuildSessions();
    }

    partial void OnSelectedConnectionChanged(ServerConnectionItemViewModel? value)
    {
        NotifyCommands();
        OnPropertyChanged(nameof(HasConnectionError));
        if (!updatingSelectedConnection)
            Scope.SyncSelectedConnection(value);
    }

    private void NotifyBusyChanged()
    {
        Scope.CanEditScope = CanEdit;
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanManageSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
        OnPropertyChanged(nameof(CanTerminateDetailsSession));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        ConnectSelectedCommand.NotifyCanExecuteChanged();
        ConnectAllCommand.NotifyCanExecuteChanged();
        RefreshAllCommand.NotifyCanExecuteChanged();
        RefreshScopeCommand.NotifyCanExecuteChanged();
        CancelRefreshCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        var cts = Interlocked.Exchange(ref refreshCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException ex) { System.Diagnostics.Trace.TraceInformation($"Refresh CTS already disposed: {ex.Message}"); }
        }
        operationGate.Dispose();
    }
}
