using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class InfobasesPageViewModel : ObservableObject, IDisposable
{
    private readonly IOneCInfobaseClient client;
    private readonly OneCInfobaseInventoryReader reader;
    private readonly ServerConnectionRegistry registry;
    private readonly OneCClusterSnapshotCache? snapshotCache;
    private readonly Dictionary<Guid, OneCInfobaseServerInventory> snapshots = [];
    private readonly Dictionary<(Guid ConnectionId, string InfobaseUuid), OneCInfobaseCredentials> sessionInfobaseCredentials = [];
    private readonly Dictionary<(Guid ConnectionId, string InfobaseUuid), OneCInfobaseSummaryInfo> detailsCache = [];
    private readonly object enrichmentSync = new();
    private readonly Dictionary<Guid, (CancellationTokenSource Cts, Task Task)> serverEnrichments = [];
    private Task? activationTask;
    private Task? readTask;
    private CancellationTokenSource? refreshCts;
    private CancellationTokenSource? detailsCts;
    private bool suppressAutoLoadOnPaneOpen;
    private bool activationRequested;
    private bool isActivating;
    private bool restoringSelection;
    private int pendingTotal;
    private int pendingCompleted;
    private int disposed;

    public InfobasesPageViewModel(
        IOneCInfobaseClient client,
        ServerConnectionRegistry registry,
        OneCClusterSnapshotCache? snapshotCache = null)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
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
    public IOneCInfobaseClient Client => client;
    public ServerScopeFilterViewModel Scope { get; }

    public event EventHandler? InfobasesRebuilding;
    public event EventHandler? InfobasesRebuilt;
    public event EventHandler? DetailsUpdated;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedInfobase))]
    [NotifyPropertyChangedFor(nameof(ShowDetailsPane))]
    [NotifyPropertyChangedFor(nameof(CanMutateSelectedInfobase))]
    [NotifyPropertyChangedFor(nameof(MutationBlockedHint))]
    [NotifyPropertyChangedFor(nameof(HasMutationBlockedHint))]
    public partial ServerInfobaseRow? SelectedInfobase { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetailsPane))]
    public partial bool IsDetailsPaneOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadedDetails))]
    public partial OneCInfobaseSummaryInfo? SelectedInfobaseDetails { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMutateSelectedInfobase))]
    public partial bool IsLoadingDetails { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailsError))]
    [NotifyPropertyChangedFor(nameof(IsDetailsAuthError))]
    public partial string? DetailsError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMutateSelectedInfobase))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    public partial bool IsInfobaseActionBusy { get; set; }

    public bool HasSelectedInfobase => SelectedInfobase is not null;
    public bool ShowDetailsPane => IsDetailsPaneOpen && SelectedInfobase is not null;
    public bool HasLoadedDetails => SelectedInfobaseDetails is not null;
    public bool HasDetailsError => !string.IsNullOrWhiteSpace(DetailsError);
    public bool IsDetailsAuthError => LooksLikeAuthError(DetailsError);
    public string? LastActionError { get; private set; }
    public bool CanMutateSelectedInfobase => CanEdit && SelectedInfobase is { } row && GetMutationBlockedReason(row.Profile.Id) is null;
    public string? MutationBlockedHint => SelectedInfobase is { } row ? GetMutationBlockedReason(row.Profile.Id) : null;
    public bool HasMutationBlockedHint => !string.IsNullOrWhiteSpace(MutationBlockedHint);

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
    public bool CanEdit => !IsBusy && !IsInfobaseActionBusy && registry.CanEdit;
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

    public int ConnectionErrorCount => ScopedConnections.Count(c => !string.IsNullOrWhiteSpace(c.Error));
    public bool HasConnectionError => !string.IsNullOrWhiteSpace(ConnectionErrors);
    public InfoBarSeverity ConnectionErrorSeverity => ScopedConnections.Any(c => c.IsConnected) ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

    public string ConnectionWarnings => string.Join("\n", ScopedConnections
        .Where(c => !string.IsNullOrWhiteSpace(c.Warning))
        .Select(c => $"{c.Name}: {c.Warning}"));

    public int ConnectionWarningCount => ScopedConnections.Count(c => !string.IsNullOrWhiteSpace(c.Warning));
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

    public void SelectScope(Guid? serverId, string? clusterUuid = null, string? infobaseUuid = null)
        => Scope.SelectScope(serverId, clusterUuid, infobaseUuid);

    public OneCInfobaseCredentials? GetEffectiveCredentials(ServerInfobaseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var key = (row.Profile.Id, row.Infobase.Uuid.ToUpperInvariant());
        if (sessionInfobaseCredentials.TryGetValue(key, out var overrideCreds))
            return overrideCreds;
        if (!string.IsNullOrWhiteSpace(row.Profile.InfobaseUser))
        {
            return new OneCInfobaseCredentials(
                row.Profile.InfobaseUser,
                registry.GetPassword(row.Profile.Id, OneCCredentialKind.InfobaseAdmin));
        }
        return null;
    }

    public void SetInfobaseCredentials(Guid connectionId, string infobaseUuid, string? userName, string? password)
    {
        var key = (connectionId, infobaseUuid.ToUpperInvariant());
        if (string.IsNullOrWhiteSpace(userName))
            sessionInfobaseCredentials.Remove(key);
        else
            sessionInfobaseCredentials[key] = new OneCInfobaseCredentials(userName, password);
    }

    public string? GetMutationBlockedReason(Guid connectionId)
    {
        var connection = Connections.FirstOrDefault(c => c.Profile.Id == connectionId);
        if (connection is null) return "Подключение больше не найдено.";
        if (connection.LocalService is { State: not "Running" })
            return "Локальная служба агента остановлена. Запустите её для изменения базы.";
        if (!string.IsNullOrWhiteSpace(connection.Warning))
            return "Для изменения базы выберите точную сборку платформы (совпадающую до 4-й цифры).";
        return null;
    }

    public static bool LooksLikeAuthError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        return message.Contains("недостаточно прав", StringComparison.OrdinalIgnoreCase)
            || message.Contains("аутентификац", StringComparison.OrdinalIgnoreCase)
            || message.Contains("авторизац", StringComparison.OrdinalIgnoreCase)
            || message.Contains("не идентифицирован", StringComparison.OrdinalIgnoreCase)
            || message.Contains("имя или пароль", StringComparison.OrdinalIgnoreCase)
            || message.Contains("authentication", StringComparison.OrdinalIgnoreCase)
            || message.Contains("insufficient", StringComparison.OrdinalIgnoreCase)
            || message.Contains("access denied", StringComparison.OrdinalIgnoreCase)
            || message.Contains("not authorized", StringComparison.OrdinalIgnoreCase);
    }

    public void OpenDetails(ServerInfobaseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!ReferenceEquals(SelectedInfobase, row))
            SelectedInfobase = row;
        IsDetailsPaneOpen = true;
    }

    public async Task OpenDetailsAndRefreshAsync()
    {
        if (SelectedInfobase is null) return;
        suppressAutoLoadOnPaneOpen = true;
        try
        {
            IsDetailsPaneOpen = true;
        }
        finally
        {
            suppressAutoLoadOnPaneOpen = false;
        }
        await LoadSelectedDetailsAsync(forceRefresh: true);
    }

    private void CancelDetailsLoad()
    {
        detailsCts?.Cancel();
        detailsCts?.Dispose();
        detailsCts = null;
        IsLoadingDetails = false;
    }

    public async Task LoadSelectedDetailsAsync(bool forceRefresh = false)
    {
        detailsCts?.Cancel();
        detailsCts?.Dispose();
        detailsCts = null;

        var row = SelectedInfobase;
        if (row is null)
        {
            SelectedInfobaseDetails = null;
            DetailsError = null;
            IsLoadingDetails = false;
            return;
        }

        var cacheKey = (row.Profile.Id, row.Infobase.Uuid.ToUpperInvariant());
        if (!forceRefresh && detailsCache.TryGetValue(cacheKey, out var cached))
        {
            SelectedInfobaseDetails = cached;
            DetailsError = null;
            ApplyDetailsToRow(row.Profile.Id, row.Cluster.Uuid, cached);
            return;
        }

        var cts = new CancellationTokenSource();
        detailsCts = cts;
        IsLoadingDetails = true;
        DetailsError = null;
        if (!forceRefresh) SelectedInfobaseDetails = null;

        try
        {
            var clusterPassword = registry.GetPassword(row.Profile.Id);
            var creds = GetEffectiveCredentials(row);
            var info = await client.ReadInfoAsync(row.Profile, row.Target, clusterPassword, creds, cts.Token);
            if (cts.IsCancellationRequested || SelectedInfobase?.InfobaseKey != row.InfobaseKey)
                return;
            detailsCache[cacheKey] = info;
            SelectedInfobaseDetails = info;
            DetailsError = null;
            ApplyDetailsToRow(row.Profile.Id, row.Cluster.Uuid, info);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested || SelectedInfobase?.InfobaseKey != row.InfobaseKey)
                return;
            SelectedInfobaseDetails = null;
            DetailsError = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(detailsCts, cts))
                IsLoadingDetails = false;
        }
    }

    public async Task<bool> UpdateInfobaseAsync(
        ServerInfobaseRow row,
        OneCInfobaseUpdateOptions options,
        string successMessage,
        OneCInfobaseCredentials? overrideCredentials = null,
        string? databasePassword = null,
        bool suppressErrorMessage = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(options);
        LastActionError = null;
        if (GetMutationBlockedReason(row.Profile.Id) is { } reason)
        {
            LastActionError = reason;
            if (!suppressErrorMessage)
                ShowMessage(reason, InfoBarSeverity.Warning);
            return false;
        }

        IsInfobaseActionBusy = true;
        try
        {
            var clusterPassword = registry.GetPassword(row.Profile.Id);
            var creds = overrideCredentials ?? GetEffectiveCredentials(row);
            await client.UpdateAsync(row.Profile, row.Target, options, clusterPassword, creds, databasePassword);
            var cacheKey = (row.Profile.Id, row.Infobase.Uuid.ToUpperInvariant());
            detailsCache.Remove(cacheKey);
            snapshotCache?.Invalidate(row.Profile.Id);
            ApplyLocalUpdateToRow(row, options);
            if (SelectedInfobase?.InfobaseKey == row.InfobaseKey)
                await LoadSelectedDetailsAsync(forceRefresh: true);
            ShowMessage(successMessage, InfoBarSeverity.Success);
            return true;
        }
        catch (Exception ex)
        {
            LastActionError = ex.Message;
            if (!suppressErrorMessage)
                ShowMessage(ex.Message, InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            IsInfobaseActionBusy = false;
        }
    }

    public IReadOnlyList<InfobaseMigrationTarget> GetMigrationTargets()
    {
        var eligibleConnections = ServerConnectionPresentation.OrderForDisplay(
            Connections.Where(c => c.IsConnected
                && c.LocalService is null or { State: "Running" }
                && string.IsNullOrWhiteSpace(c.Warning)
                && snapshots.TryGetValue(c.Profile.Id, out var snapshot)
                && snapshot.Profile == c.Profile),
            static c => c.Profile,
            static c => c.LocalService is not null || c.IsDiscovered,
            Environment.MachineName);

        var targets = new List<InfobaseMigrationTarget>();
        foreach (var connection in eligibleConnections)
        {
            if (!snapshots.TryGetValue(connection.Profile.Id, out var snapshot))
                continue;
            foreach (var cluster in snapshot.Clusters
                .Where(static c => string.IsNullOrWhiteSpace(c.DetailsMessage))
                .OrderBy(static c => c.NameText, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(static c => c.Port ?? 0))
            {
                targets.Add(new InfobaseMigrationTarget(connection, cluster));
            }
        }
        return targets;
    }

    public static bool IsSameClusterAndName(
        ServerInfobaseRow source,
        Guid targetConnectionId,
        string? targetClusterUuid,
        string? targetInfobaseName)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Profile.Id == targetConnectionId
            && SameId(source.Cluster.Uuid, targetClusterUuid)
            && string.Equals(source.Infobase.Name?.Trim(), targetInfobaseName?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public async Task<InfobaseMigrationResult> MigrateInfobaseAsync(
        ServerInfobaseRow source,
        OneCServerConnectionProfile targetProfile,
        OneCClusterInfo targetCluster,
        OneCEmptyInfobaseOptions options,
        string? databasePassword,
        bool dropSourceRegistration,
        OneCInfobaseCredentials? sourceInfobaseCredentials = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetProfile);
        ArgumentNullException.ThrowIfNull(targetCluster);
        ArgumentNullException.ThrowIfNull(options);

        // Migration registers an existing database without creating or modifying it in DBMS.
        var registerOptions = options with { CreateDatabase = false };
        try
        {
            registerOptions.Validate();
        }
        catch (ArgumentException ex)
        {
            return new(false, false, false, null, ex.Message, false);
        }

        if (databasePassword is not null && databasePassword.Any(char.IsControl))
            return new(false, false, false, null, "Пароль СУБД не должен содержать управляющие символы.", false);

        if (!CanEdit)
            return new(false, false, false, null, "Дождитесь завершения текущей операции.", false);

        if (IsSameClusterAndName(source, targetProfile.Id, targetCluster.Uuid, registerOptions.Name))
            return new(false, false, false, null, "Выберите другой кластер или укажите другое имя информационной базы.", false);

        var targetConnection = Connections.FirstOrDefault(c => c.Profile.Id == targetProfile.Id);
        if (targetConnection is not { IsConnected: true }
            || targetConnection.Profile != targetProfile
            || !snapshots.TryGetValue(targetProfile.Id, out var targetSnapshot)
            || !targetSnapshot.Clusters.Any(c => SameId(c.Uuid, targetCluster.Uuid) && string.IsNullOrWhiteSpace(c.DetailsMessage)))
        {
            return new(false, false, false, null, "Целевой сервер или кластер не подключён. Обновите список и выберите цель заново.", false);
        }

        if (GetMutationBlockedReason(targetProfile.Id) is { } targetReason)
            return new(false, false, false, null, $"Целевой сервер: {targetReason}", false);

        if (dropSourceRegistration && GetMutationBlockedReason(source.Profile.Id) is { } sourceReason)
            return new(false, false, false, null, $"Удаление исходной регистрации недоступно: {sourceReason}", false);

        IsInfobaseActionBusy = true;
        try
        {
            var targetClusterPassword = registry.GetPassword(targetProfile.Id);
            string createdUuid;
            try
            {
                createdUuid = await client.CreateAsync(
                    targetProfile,
                    new OneCInfobaseCreationTarget(targetProfile.Id, targetCluster),
                    registerOptions,
                    targetClusterPassword,
                    databasePassword,
                    cancellationToken);
            }
            catch (OneCInfobaseCreationUncertainException ex)
            {
                snapshotCache?.Invalidate(targetProfile.Id);
                return new(false, false, true, null, ex.Message, true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new(false, false, false, null, ex.Message, false);
            }

            snapshotCache?.Invalidate(targetProfile.Id);
            var targetAddress = targetCluster.AddressText == "-" ? targetProfile.EndpointAddress : targetCluster.AddressText;

            if (!dropSourceRegistration)
            {
                return new(
                    Created: true,
                    SourceDropped: false,
                    ResultUncertain: false,
                    CreatedUuid: createdUuid,
                    Message: $"Регистрация базы «{registerOptions.Name}» создана на {targetAddress} ({targetProfile.PlatformVersion}). Исходная регистрация и база данных в СУБД не изменены.",
                    IsWarning: false);
            }

            try
            {
                var sourceClusterPassword = registry.GetPassword(source.Profile.Id);
                var creds = sourceInfobaseCredentials ?? GetEffectiveCredentials(source);
                // Strictly preserve DBMS data when removing the old registration after migration.
                await client.DropAsync(
                    source.Profile,
                    source.Target,
                    new OneCInfobaseDropOptions(DropDatabase: false, ClearDatabase: false),
                    sourceClusterPassword,
                    creds,
                    cancellationToken);
                RemoveInfobaseFromLocalState(source);
                return new(
                    Created: true,
                    SourceDropped: true,
                    ResultUncertain: false,
                    CreatedUuid: createdUuid,
                    Message: $"Регистрация базы «{registerOptions.Name}» перенесена на {targetAddress} ({targetProfile.PlatformVersion}). Исходная регистрация удалена, база данных в СУБД сохранена.",
                    IsWarning: false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new(
                    Created: true,
                    SourceDropped: false,
                    ResultUncertain: false,
                    CreatedUuid: createdUuid,
                    Message: $"Регистрация базы «{registerOptions.Name}» создана на целевом сервере ({targetAddress}), но удалить исходную регистрацию «{source.NameText}» не удалось: {ex.Message}\n\nУдалите старую регистрацию вручную. База данных в СУБД сохранена.",
                    IsWarning: true);
            }
        }
        finally
        {
            IsInfobaseActionBusy = false;
        }
    }

    private void RemoveInfobaseFromLocalState(ServerInfobaseRow row)
    {
        var cacheKey = (row.Profile.Id, row.Infobase.Uuid.ToUpperInvariant());
        detailsCache.Remove(cacheKey);
        sessionInfobaseCredentials.Remove(cacheKey);
        snapshotCache?.Invalidate(row.Profile.Id);

        if (snapshots.TryGetValue(row.Profile.Id, out var existingSnapshot))
        {
            var updatedClusters = existingSnapshot.Clusters.Select(c =>
                SameId(c.Uuid, row.Cluster.Uuid)
                    ? c with { Infobases = c.Infobases.Where(b => !SameId(b.Uuid, row.Infobase.Uuid)).ToArray() }
                    : c).ToArray();
            snapshots[row.Profile.Id] = existingSnapshot with { Clusters = updatedClusters };
        }

        if (SelectedInfobase?.InfobaseKey == row.InfobaseKey)
        {
            SelectedInfobase = null;
            SelectedInfobaseDetails = null;
            DetailsError = null;
        }

        RebuildServerFilters();
    }

    private void ApplyLocalUpdateToRow(ServerInfobaseRow row, OneCInfobaseUpdateOptions options)
    {
        var baseInfo = row.KnownDetails ?? row.Infobase;
        var hasLockChange = options.SessionsDeny is not null || options.ScheduledJobsDeny is not null;
        var updatedDescription = options.Description is not null
            ? (string.IsNullOrWhiteSpace(options.Description) ? null : options.Description)
            : row.Infobase.Description;
        var updatedDetails = (row.KnownDetails is not null || hasLockChange || options.Description is not null)
            ? baseInfo with
            {
                Description = updatedDescription,
                SessionsDeny = options.SessionsDeny is { } sd ? (sd ? "on" : "off") : baseInfo.SessionsDeny,
                ScheduledJobsDeny = options.ScheduledJobsDeny is { } jd ? (jd ? "on" : "off") : baseInfo.ScheduledJobsDeny,
                LicenseDistribution = options.LicenseDistribution ?? baseInfo.LicenseDistribution,
                Dbms = options.Dbms ?? baseInfo.Dbms,
                DbServer = options.DbServer ?? baseInfo.DbServer,
                DbName = options.DbName ?? baseInfo.DbName,
                DbUser = options.DbUser is not null ? (string.IsNullOrWhiteSpace(options.DbUser) ? null : options.DbUser) : baseInfo.DbUser
            }
            : null;
        if (updatedDetails is not null)
            ApplyDetailsToRow(row.Profile.Id, row.Cluster.Uuid, updatedDetails);
    }

    private void ApplyDetailsToRow(Guid connectionId, string clusterUuid, OneCInfobaseSummaryInfo info)
    {
        if (snapshots.TryGetValue(connectionId, out var snapshot))
        {
            var snapshotChanged = false;
            var updatedClusters = snapshot.Clusters.Select(c =>
            {
                if (!SameId(c.Uuid, clusterUuid)) return c;
                var clusterChanged = false;
                var updatedBases = c.Infobases.Select(b =>
                {
                    if (!SameId(b.Uuid, info.Uuid)) return b;
                    if (string.Equals(b.Description, info.Description, StringComparison.Ordinal))
                        return b;
                    clusterChanged = true;
                    return b with { Description = info.Description };
                }).ToArray();
                if (!clusterChanged) return c;
                snapshotChanged = true;
                return c with { Infobases = updatedBases };
            }).ToArray();
            if (snapshotChanged)
                snapshots[connectionId] = snapshot with { Clusters = updatedClusters };
        }

        var index = -1;
        for (var i = 0; i < Infobases.Count; i++)
        {
            var item = Infobases[i];
            if (item.Profile.Id == connectionId && SameId(item.Cluster.Uuid, clusterUuid) && SameId(item.Infobase.Uuid, info.Uuid))
            {
                index = i;
                break;
            }
        }
        if (index < 0) return;

        var existing = Infobases[index];
        var nextInfobase = string.Equals(existing.Infobase.Description, info.Description, StringComparison.Ordinal)
            ? existing.Infobase
            : existing.Infobase with { Description = info.Description };
        var nextKnown = info.HasDetailedInfo || info.SessionsDeny is not null || info.ScheduledJobsDeny is not null
            ? info
            : existing.KnownDetails;
        if (ReferenceEquals(nextInfobase, existing.Infobase)
            && OneCInfobaseSummaryInfo.NullableHasSameContent(existing.KnownDetails, nextKnown))
        {
            return;
        }

        var updatedRow = existing with { Infobase = nextInfobase, KnownDetails = nextKnown };
        var wasSelected = SelectedInfobase?.InfobaseKey == existing.InfobaseKey;
        var previousRestoring = restoringSelection;
        if (!previousRestoring)
        {
            restoringSelection = true;
            InfobasesRebuilding?.Invoke(this, EventArgs.Empty);
        }
        try
        {
            Infobases[index] = updatedRow;
            if (wasSelected)
                SelectedInfobase = updatedRow;
        }
        finally
        {
            if (!previousRestoring)
            {
                restoringSelection = false;
                InfobasesRebuilt?.Invoke(this, EventArgs.Empty);
            }
        }
        DetailsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyDetailsBatch(Guid connectionId, IReadOnlyDictionary<string, OneCInfobaseSummaryInfo> loaded)
    {
        if (loaded.Count == 0) return;

        var cacheChanged = false;
        foreach (var info in loaded.Values)
        {
            var key = (connectionId, info.Uuid.ToUpperInvariant());
            if (!detailsCache.TryGetValue(key, out var existingCached) || !existingCached.HasSameContent(info))
            {
                detailsCache[key] = info;
                cacheChanged = true;
            }
        }

        if (snapshots.TryGetValue(connectionId, out var snapshot))
        {
            var snapshotChanged = false;
            var updatedClusters = snapshot.Clusters.Select(c =>
            {
                var clusterChanged = false;
                var updatedBases = c.Infobases.Select(b =>
                {
                    if (!loaded.TryGetValue(b.Uuid, out var info))
                        return b;
                    if (string.Equals(b.Description, info.Description, StringComparison.Ordinal))
                        return b;
                    clusterChanged = true;
                    return b with { Description = info.Description };
                }).ToArray();
                if (!clusterChanged) return c;
                snapshotChanged = true;
                return c with { Infobases = updatedBases };
            }).ToArray();
            if (snapshotChanged)
                snapshots[connectionId] = snapshot with { Clusters = updatedClusters };
        }

        if (SelectedInfobase is { } selected
            && selected.Profile.Id == connectionId
            && loaded.TryGetValue(selected.Infobase.Uuid, out var selectedInfo))
        {
            if (!OneCInfobaseSummaryInfo.NullableHasSameContent(SelectedInfobaseDetails, selectedInfo))
                SelectedInfobaseDetails = selectedInfo;
            DetailsError = null;
        }

        var indicesToUpdate = new List<(int Index, ServerInfobaseRow Row)>();
        for (var i = 0; i < Infobases.Count; i++)
        {
            var existing = Infobases[i];
            if (existing.Profile.Id != connectionId) continue;
            if (!loaded.TryGetValue(existing.Infobase.Uuid, out var info)) continue;

            var nextInfobase = string.Equals(existing.Infobase.Description, info.Description, StringComparison.Ordinal)
                ? existing.Infobase
                : existing.Infobase with { Description = info.Description };
            var nextKnown = info.HasDetailedInfo || info.SessionsDeny is not null || info.ScheduledJobsDeny is not null
                ? info
                : existing.KnownDetails;
            if (ReferenceEquals(nextInfobase, existing.Infobase)
                && OneCInfobaseSummaryInfo.NullableHasSameContent(existing.KnownDetails, nextKnown))
            {
                continue;
            }

            indicesToUpdate.Add((i, existing with { Infobase = nextInfobase, KnownDetails = nextKnown }));
        }

        var rebuiltInfobases = false;
        if (indicesToUpdate.Count > 0)
        {
            var previousRestoring = restoringSelection;
            if (!previousRestoring)
            {
                restoringSelection = true;
                InfobasesRebuilding?.Invoke(this, EventArgs.Empty);
            }
            try
            {
                foreach (var (index, updatedRow) in indicesToUpdate)
                {
                    var wasSelected = SelectedInfobase?.InfobaseKey == Infobases[index].InfobaseKey;
                    Infobases[index] = updatedRow;
                    if (wasSelected)
                        SelectedInfobase = updatedRow;
                }
            }
            finally
            {
                if (!previousRestoring)
                {
                    restoringSelection = false;
                    InfobasesRebuilt?.Invoke(this, EventArgs.Empty);
                    rebuiltInfobases = true;
                }
            }
        }

        if (!rebuiltInfobases && cacheChanged)
            DetailsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public Task WaitForDetailsEnrichmentAsync()
    {
        Task[] tasks;
        lock (enrichmentSync)
            tasks = serverEnrichments.Values.Select(static e => e.Task).ToArray();
        return tasks.Length == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    private void StartServerDetailsEnrichment(
        OneCServerConnectionProfile profile,
        IReadOnlyList<OneCClusterInfo> clusters,
        bool revalidateCached = false)
    {
        CancelServerEnrichment(profile.Id);

        var targets = new List<OneCInfobaseTarget>();
        foreach (var cluster in clusters)
        {
            if (!Guid.TryParse(cluster.Uuid, out _)) continue;
            foreach (var infobase in cluster.Infobases)
            {
                if (!Guid.TryParse(infobase.Uuid, out _)) continue;
                var cacheKey = (profile.Id, infobase.Uuid.ToUpperInvariant());
                if (!revalidateCached && detailsCache.TryGetValue(cacheKey, out var cached) && cached.HasDetailedInfo)
                    continue;
                targets.Add(new OneCInfobaseTarget(profile.Id, cluster.Uuid, infobase.Uuid, infobase.Name));
            }
        }

        if (targets.Count == 0)
            return;

        var cts = new CancellationTokenSource();
        var task = EnrichServerDetailsAsync(profile, targets.ToArray(), cts);
        lock (enrichmentSync)
        {
            if (!task.IsCompleted)
                serverEnrichments[profile.Id] = (cts, task);
        }
    }

    private async Task EnrichServerDetailsAsync(
        OneCServerConnectionProfile profile,
        OneCInfobaseTarget[] targets,
        CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            var clusterPassword = registry.GetPassword(profile.Id);
            var credentialsMap = new Dictionary<string, OneCInfobaseCredentials?>(StringComparer.OrdinalIgnoreCase);
            var defaultUser = profile.InfobaseUser;
            var defaultPwd = !string.IsNullOrWhiteSpace(defaultUser)
                ? registry.GetPassword(profile.Id, OneCCredentialKind.InfobaseAdmin)
                : null;
            foreach (var target in targets)
            {
                var key = (profile.Id, target.InfobaseUuid.ToUpperInvariant());
                if (sessionInfobaseCredentials.TryGetValue(key, out var overrideCreds))
                    credentialsMap[target.InfobaseUuid] = overrideCreds;
                else if (!string.IsNullOrWhiteSpace(defaultUser))
                    credentialsMap[target.InfobaseUuid] = new OneCInfobaseCredentials(defaultUser, defaultPwd);
            }

            var streamedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pendingBatch = new Dictionary<string, OneCInfobaseSummaryInfo>(StringComparer.OrdinalIgnoreCase);
            var lastFlushTimestamp = Stopwatch.GetTimestamp();
            var loaded = await client.ReadInfoBatchAsync(
                profile,
                targets,
                clusterPassword,
                uuid => credentialsMap.TryGetValue(uuid, out var creds) ? creds : null,
                maxConcurrency: 1,
                onItemLoaded: info =>
                {
                    if (token.IsCancellationRequested)
                        return;
                    if (!snapshots.TryGetValue(profile.Id, out var currentSnapshot) || currentSnapshot.Profile != profile)
                        return;
                    streamedKeys.Add(info.Uuid);
                    pendingBatch[info.Uuid] = info;

                    var cacheKey = (profile.Id, info.Uuid.ToUpperInvariant());
                    var itemChanged = !detailsCache.TryGetValue(cacheKey, out var cached) || !cached.HasSameContent(info);
                    if (itemChanged && Stopwatch.GetElapsedTime(lastFlushTimestamp) >= TimeSpan.FromMilliseconds(350))
                    {
                        var flush = new Dictionary<string, OneCInfobaseSummaryInfo>(pendingBatch, StringComparer.OrdinalIgnoreCase);
                        pendingBatch.Clear();
                        lastFlushTimestamp = Stopwatch.GetTimestamp();
                        ApplyDetailsBatch(profile.Id, flush);
                    }
                },
                cancellationToken: token);

            if (token.IsCancellationRequested)
                return;
            if (!snapshots.TryGetValue(profile.Id, out var finalSnapshot) || finalSnapshot.Profile != profile)
                return;

            foreach (var pair in loaded)
            {
                if (!streamedKeys.Contains(pair.Key))
                    pendingBatch[pair.Key] = pair.Value;
            }
            if (pendingBatch.Count > 0)
                ApplyDetailsBatch(profile.Id, pendingBatch);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Infobase background details enrichment failed for {profile.Name}: {ex.Message}");
        }
        finally
        {
            lock (enrichmentSync)
            {
                if (serverEnrichments.TryGetValue(profile.Id, out var active) && ReferenceEquals(active.Cts, cts))
                    serverEnrichments.Remove(profile.Id);
            }
            cts.Dispose();
        }
    }

    private void CancelServerEnrichment(Guid connectionId)
    {
        (CancellationTokenSource Cts, Task Task) active;
        lock (enrichmentSync)
        {
            if (!serverEnrichments.Remove(connectionId, out active))
                return;
        }
        try { active.Cts.Cancel(); }
        catch (ObjectDisposedException ex)
        {
            System.Diagnostics.Trace.TraceInformation($"Enrichment cancellation token already disposed: {ex.Message}");
        }
    }

    private void CancelAllServerEnrichments()
    {
        Guid[] ids;
        lock (enrichmentSync)
            ids = serverEnrichments.Keys.ToArray();
        foreach (var id in ids)
            CancelServerEnrichment(id);
    }

    public async Task<bool> DropInfobaseAsync(
        ServerInfobaseRow row,
        OneCInfobaseDropOptions options,
        OneCInfobaseCredentials? overrideCredentials = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(options);
        if (GetMutationBlockedReason(row.Profile.Id) is { } reason)
        {
            ShowMessage(reason, InfoBarSeverity.Warning);
            return false;
        }

        IsInfobaseActionBusy = true;
        try
        {
            var clusterPassword = registry.GetPassword(row.Profile.Id);
            var creds = overrideCredentials ?? GetEffectiveCredentials(row);
            await client.DropAsync(row.Profile, row.Target, options, clusterPassword, creds);
            RemoveInfobaseFromLocalState(row);
            var suffix = options.DropDatabase
                ? " (включая базу данных в СУБД)"
                : options.ClearDatabase ? " (с очисткой базы данных)" : " (база данных в СУБД сохранена)";
            ShowMessage($"Регистрация базы «{row.NameText}» удалена{suffix}.", InfoBarSeverity.Success);
            return true;
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message, InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            IsInfobaseActionBusy = false;
        }
    }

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
            CancelServerEnrichment(old.Profile.Id);
            InvalidateDetailsCache(old.Profile.Id);
            foreach (var key in sessionInfobaseCredentials.Keys.Where(k => k.ConnectionId == old.Profile.Id).ToArray())
                sessionInfobaseCredentials.Remove(key);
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
            .SelectMany(x => x.Cluster.Infobases.Select(infobase =>
            {
                detailsCache.TryGetValue((x.Profile.Id, infobase.Uuid.ToUpperInvariant()), out var cachedDetails);
                return new ServerInfobaseRow(x.Profile, x.Cluster, infobase, cachedDetails);
            }));

    public IReadOnlyList<ServerInfobaseRow> GetAllDiscoveredRows()
        => Connections
            .Where(c => c.IsConnected && snapshots.TryGetValue(c.Profile.Id, out var snapshot) && snapshot.Profile == c.Profile)
            .SelectMany(c => snapshots[c.Profile.Id].Clusters.Select(cluster => (c.Profile, cluster)))
            .SelectMany(x => x.cluster.Infobases.Select(infobase =>
            {
                detailsCache.TryGetValue((x.Profile.Id, infobase.Uuid.ToUpperInvariant()), out var cachedDetails);
                return new ServerInfobaseRow(x.Profile, x.cluster, infobase, cachedDetails);
            }))
            .OrderBy(static r => r.NameText, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static r => r.ServerText, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    public async Task<OneCInfobaseSummaryInfo> LoadInfobaseDetailsAsync(
        ServerInfobaseRow row,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        var key = (row.Profile.Id, row.Infobase.Uuid.ToUpperInvariant());
        if (!forceRefresh && detailsCache.TryGetValue(key, out var cached) && cached.HasDetailedInfo)
            return cached;

        var clusterPwd = registry.GetPassword(row.Profile.Id);
        var loaded = await client.ReadInfoAsync(row.Profile, row.Target, clusterPwd, GetEffectiveCredentials(row), cancellationToken);
        detailsCache[key] = loaded;
        return loaded;
    }

    [RelayCommand(CanExecute = nameof(CanManageSelected))]
    private Task ConnectSelectedAsync() => ReadScopeAsync(SelectedServer?.Profile.Id);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ConnectAllAsync() => ReadScopeAsync(null);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    public Task RefreshAsync() => ReadScopeAsync(Scope.RefreshServerId);

    public Task RefreshServerAsync(Guid serverId) => ReadScopeAsync(serverId);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RefreshAllAsync() => ReadScopeAsync(null);

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelRefresh()
    {
        CancelAllServerEnrichments();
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
        var profileChanged = snapshots.TryGetValue(result.Profile.Id, out var previousSnapshot)
            && previousSnapshot.Profile != result.Profile;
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
        {
            if (profileChanged)
                InvalidateDetailsCache(result.Profile.Id);
            else
                PruneRemovedDetailsCache(result.Profile.Id, result.Clusters);
            snapshotCache?.Set(result.Profile, result.Clusters, result.UpdatedAt, includesSessions: false, result.Warning);
            StartServerDetailsEnrichment(result.Profile, result.Clusters, revalidateCached: true);
        }
    }

    private void PruneRemovedDetailsCache(Guid connectionId, IReadOnlyList<OneCClusterInfo> clusters)
    {
        var activeUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cluster in clusters)
        {
            foreach (var infobase in cluster.Infobases)
                activeUuids.Add(infobase.Uuid);
        }

        foreach (var key in detailsCache.Keys.Where(k => k.ConnectionId == connectionId && !activeUuids.Contains(k.InfobaseUuid)).ToArray())
            detailsCache.Remove(key);
    }

    private void SetFailure(ServerConnectionItemViewModel connection, string error)
    {
        snapshots.Remove(connection.Profile.Id);
        CancelServerEnrichment(connection.Profile.Id);
        InvalidateDetailsCache(connection.Profile.Id);
        snapshotCache?.Invalidate(connection.Profile.Id);
        connection.IsConnected = false;
        connection.Warning = null;
        connection.Error = error;
        connection.Status = connection.LocalService is { State: not "Running" } ? "Локальная служба не работает" : "Ошибка подключения";
    }

    private void InvalidateDetailsCache(Guid connectionId)
    {
        foreach (var key in detailsCache.Keys.Where(k => k.ConnectionId == connectionId).ToArray())
            detailsCache.Remove(key);
    }

    public async Task RemoveConnectionByIdAsync(Guid connectionId)
    {
        if (!CanEdit) return;
        try
        {
            await registry.RemoveConnectionAsync(connectionId);
            SynchronizeConnections();
        }
        catch (Exception ex) { ShowMessage(ex.Message, InfoBarSeverity.Error); }
    }

    public Task RemoveSelectedServerAsync()
    {
        if (!CanRemoveSelected || SelectedServer is not { } selected) return Task.CompletedTask;
        return RemoveConnectionByIdAsync(selected.Profile.Id);
    }

    private void RebuildInfobases()
    {
        var previousKey = SelectedInfobase?.InfobaseKey;
        var search = SearchText.Trim();
        var desiredRows = ScopedRows()
            .Where(r => Scope.MatchesInfobase(r.Profile.Id, r.Cluster.Uuid, r.Infobase.Uuid))
            .Where(r => search.Length == 0 || $"{r.NameText} {r.DescriptionText} {r.ServerText} {r.Profile.EndpointAddress} {r.PlatformText} {r.ClusterText}"
                .Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(r => r.NameText).ThenBy(r => r.ServerText).ThenBy(r => r.ClusterText)
            .ToArray();

        restoringSelection = true;
        InfobasesRebuilding?.Invoke(this, EventArgs.Empty);
        try
        {
            ObservableCollectionReconciler.SyncByKey(
                Infobases,
                desiredRows,
                static r => r.InfobaseKey,
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.OrdinalIgnoreCase);

            if (previousKey is not null)
            {
                var matchingIndex = -1;
                for (var i = 0; i < Infobases.Count; i++)
                {
                    if (Infobases[i].InfobaseKey == previousKey)
                    {
                        matchingIndex = i;
                        break;
                    }
                }
                if (matchingIndex >= 0)
                {
                    var matching = Infobases[matchingIndex];
                    // Keep the row lock indicator aligned with the still-visible details pane if detailsCache was cleared.
                    if (matching.KnownDetails is null
                        && SelectedInfobaseDetails is { } currentDetails
                        && SameId(currentDetails.Uuid, matching.Infobase.Uuid))
                    {
                        matching = matching with { KnownDetails = currentDetails };
                        Infobases[matchingIndex] = matching;
                    }
                    SelectedInfobase = matching;
                }
                else
                {
                    SelectedInfobase = null;
                    IsDetailsPaneOpen = false;
                    CancelDetailsLoad();
                    SelectedInfobaseDetails = null;
                    DetailsError = null;
                }
            }
        }
        finally
        {
            restoringSelection = false;
            InfobasesRebuilt?.Invoke(this, EventArgs.Empty);
        }
        UpdateStatusText();
        foreach (var property in new[]
        {
            nameof(ListSummary), nameof(EmptyStateText),
            nameof(ConnectionErrors), nameof(ConnectionErrorCount), nameof(HasConnectionError), nameof(ConnectionErrorSeverity),
            nameof(ConnectionWarnings), nameof(ConnectionWarningCount), nameof(HasConnectionWarning),
            nameof(CanCreate), nameof(CreationHint),
            nameof(CanMutateSelectedInfobase), nameof(MutationBlockedHint), nameof(HasMutationBlockedHint)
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

    partial void OnSelectedInfobaseChanged(ServerInfobaseRow? value)
    {
        if (restoringSelection) return;
        if (value is null)
        {
            IsDetailsPaneOpen = false;
            CancelDetailsLoad();
            SelectedInfobaseDetails = null;
            DetailsError = null;
            return;
        }

        if (IsDetailsPaneOpen)
        {
            _ = LoadSelectedDetailsAsync(forceRefresh: false);
        }
        else
        {
            CancelDetailsLoad();
            DetailsError = null;
            var cacheKey = (value.Profile.Id, value.Infobase.Uuid.ToUpperInvariant());
            SelectedInfobaseDetails = detailsCache.TryGetValue(cacheKey, out var cached) ? cached : null;
        }
    }

    partial void OnIsDetailsPaneOpenChanged(bool value)
    {
        if (value)
        {
            if (SelectedInfobase is null)
            {
                IsDetailsPaneOpen = false;
                return;
            }
            if (!suppressAutoLoadOnPaneOpen)
                _ = LoadSelectedDetailsAsync(forceRefresh: false);
        }
        else
        {
            CancelDetailsLoad();
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        Scope.CanEditScope = CanEdit;
        NotifyCommands();
        OnPropertyChanged(nameof(CreationHint));
        OnPropertyChanged(nameof(ListSummary));
        OnPropertyChanged(nameof(CanMutateSelectedInfobase));
    }

    partial void OnIsInfobaseActionBusyChanged(bool value)
    {
        Scope.CanEditScope = CanEdit;
        NotifyCommands();
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanManageSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
        OnPropertyChanged(nameof(IsUpdating));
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        registry.PropertyChanged -= Registry_PropertyChanged;
        registry.ConnectionsChanged -= Registry_ConnectionsChanged;
        Scope.PropertyChanged -= Scope_PropertyChanged;
        Scope.ScopeChanged -= Scope_Changed;

        CancelAllServerEnrichments();

        var activeRefresh = Interlocked.Exchange(ref refreshCts, null);
        if (activeRefresh is not null)
        {
            try { activeRefresh.Cancel(); }
            catch (ObjectDisposedException ex) { System.Diagnostics.Trace.TraceInformation($"Infobase refresh CTS already disposed: {ex.Message}"); }
        }

        var activeDetails = Interlocked.Exchange(ref detailsCts, null);
        if (activeDetails is not null)
        {
            try { activeDetails.Cancel(); }
            catch (ObjectDisposedException ex) { System.Diagnostics.Trace.TraceInformation($"Infobase details CTS already disposed: {ex.Message}"); }
            activeDetails.Dispose();
        }
    }
}

public sealed record InfobaseMigrationTarget(ServerConnectionItemViewModel Server, OneCClusterInfo Cluster)
{
    public string DisplayText => $"{Server.Name} ({Server.Profile.PlatformVersion}) - {ServerDataScopePresentation.ClusterCaption(Cluster.NameText, Cluster.AddressText)}";
    public override string ToString() => DisplayText;
}

public sealed record InfobaseMigrationResult(
    bool Created,
    bool SourceDropped,
    bool ResultUncertain,
    string? CreatedUuid,
    string Message,
    bool IsWarning);

public sealed record ServerInfobaseRow(
    OneCServerConnectionProfile Profile,
    OneCClusterInfo Cluster,
    OneCInfobaseSummaryInfo Infobase,
    OneCInfobaseSummaryInfo? KnownDetails = null)
{
    public string InfobaseKey => $"{Profile.Id:N}|{Cluster.Uuid.ToUpperInvariant()}|{Infobase.Uuid.ToUpperInvariant()}";
    public OneCInfobaseTarget Target => new(Profile.Id, Cluster.Uuid, Infobase.Uuid, Infobase.Name);
    public string NameText => Infobase.NameText;
    public string DescriptionText => Infobase.DescriptionText;
    public string ServerText => ServerConnectionPresentation.DisplayName(Profile, Environment.MachineName);
    public string EndpointAddress => Profile.EndpointAddress;
    public bool HasDistinctEndpoint => ServerConnectionPresentation.HasDistinctEndpointAddress(ServerText, Profile, Environment.MachineName);
    public string ServerCellText => ServerConnectionPresentation.FormatServerCellText(Profile, Environment.MachineName);
    public string ServerDetails => $"{Profile.EndpointLabel} · Платформа: {Profile.PlatformVersion}";
    public string PlatformText => Profile.PlatformVersion;
    public string ClusterDisplayText => ServerDataScopePresentation.ClusterCaption(Cluster.NameText, Cluster.AddressText);
    public string ClusterText => $"{Cluster.NameText} · {Cluster.AddressText}";
    public bool AreSessionsDeniedKnown => (KnownDetails ?? Infobase).AreSessionsDenied;
    public bool AreScheduledJobsDeniedKnown => (KnownDetails ?? Infobase).AreScheduledJobsDenied;
    public bool HasKnownLock => AreSessionsDeniedKnown || AreScheduledJobsDeniedKnown;
    public TableCellTone LockIconTone => AreSessionsDeniedKnown
        ? TableCellTone.Critical
        : AreScheduledJobsDeniedKnown ? TableCellTone.Attention : TableCellTone.Default;
    public string? LockStatusTooltip => (AreSessionsDeniedKnown, AreScheduledJobsDeniedKnown) switch
    {
        (true, true) => "Вход пользователей запрещён, регламентные задания заблокированы",
        (true, false) => "Вход пользователей запрещён",
        (false, true) => "Регламентные задания заблокированы",
        _ => null
    };
    public override string ToString() => $"{NameText} · {ServerText} · {ClusterText}";

    public bool HasSamePresentation(ServerInfobaseRow? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Profile == other.Profile
            && Cluster.HasSameClusterMetadata(other.Cluster)
            && Infobase.HasSameContent(other.Infobase)
            && OneCInfobaseSummaryInfo.NullableHasSameContent(KnownDetails, other.KnownDetails);
    }
}
