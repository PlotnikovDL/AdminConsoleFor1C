using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed record LicenseCategoryOption(OneCLicenseCategoryFilter Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record LicenseTypeOption(OneCLicenseTypeFilter Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class LicensesPageViewModel : ObservableObject
{
    private readonly OneCLicenseInventoryReader reader;
    private readonly ServerConnectionRegistry registry;
    private readonly Dictionary<Guid, OneCLicenseServerInventory> snapshots = [];
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private Task? loadTask;
    private Task? activationTask;
    private CancellationTokenSource? refreshCts;
    private bool activationRequested;
    private bool isOperationBusy;
    private bool restoringSelection;
    private int pendingTotal;
    private int pendingCompleted;
    private int scopeTotalCount;

    public LicensesPageViewModel(
        OneCLicenseInventoryReader reader,
        ServerConnectionRegistry registry)
    {
        this.reader = reader ?? throw new ArgumentNullException(nameof(reader));
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));

        Scope = new("Общий список лицензий", "Пользователь, база, серия, файл, rmngr, PID");
        Scope.CanEditScope = CanEdit;
        Scope.PropertyChanged += Scope_PropertyChanged;
        Scope.ScopeChanged += Scope_Changed;

        CategoryOptions =
        [
            new(OneCLicenseCategoryFilter.All, "Все"),
            new(OneCLicenseCategoryFilter.Client, "Клиентские"),
            new(OneCLicenseCategoryFilter.Server, "Серверные")
        ];
        TypeOptions =
        [
            new(OneCLicenseTypeFilter.All, "Все"),
            new(OneCLicenseTypeFilter.Soft, "Программные"),
            new(OneCLicenseTypeFilter.Hasp, "Аппаратные HASP")
        ];
        SelectedCategory = CategoryOptions[0];
        SelectedType = TypeOptions[0];

        this.registry.PropertyChanged += Registry_PropertyChanged;
        this.registry.ConnectionsChanged += Registry_ConnectionsChanged;
        if (this.registry.Entries.Count > 0)
            SynchronizeConnections();
    }

    public event EventHandler? LicensesRebuilding;
    public event EventHandler? LicensesRebuilt;

    public ServerConnectionRegistry Registry => registry;
    public ServerScopeFilterViewModel Scope { get; }
    public IReadOnlyList<LicenseCategoryOption> CategoryOptions { get; }
    public IReadOnlyList<LicenseTypeOption> TypeOptions { get; }

    public ObservableCollection<ServerConnectionItemViewModel> Connections { get; } = [];
    public ObservableCollection<ServerConnectionFilter> ConnectionFilters => Scope.ConnectionFilters;
    public ObservableCollection<ServerClusterFilter> Clusters => Scope.Clusters;
    public ObservableCollection<OccupiedLicenseRow> Licenses { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManageSelected))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    public partial ServerConnectionItemViewModel? SelectedServer { get; set; }

    [ObservableProperty] public partial LicenseCategoryOption? SelectedCategory { get; set; }
    [ObservableProperty] public partial LicenseTypeOption? SelectedType { get; set; }
    [ObservableProperty] public partial bool IsAutoRefreshEnabled { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; set; }
    [ObservableProperty] public partial InfoBarSeverity MessageSeverity { get; set; } = InfoBarSeverity.Informational;
    [ObservableProperty] public partial string Status { get; set; } = "Загрузка лицензий…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLicense))]
    public partial OccupiedLicenseRow? SelectedLicense { get; set; }

    [ObservableProperty] public partial OneCLicenseSummary Summary { get; set; } = OneCLicenseSummary.Empty;

    public bool IsBusy => isOperationBusy || registry.IsBusy;
    public bool IsLoaded => registry.IsLoaded;
    public string? DiscoveryError => registry.DiscoveryError;
    public bool HasDiscoveryError => registry.HasDiscoveryError;
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public bool CanEdit => IsLoaded && !IsBusy;
    public bool CanCancel => refreshCts is { IsCancellationRequested: false };
    public bool CanManageSelected => CanEdit && SelectedServer is not null;
    public bool CanRemoveSelected => CanManageSelected && SelectedServer is { IsDiscovered: false };
    public bool HasSelectedLicense => SelectedLicense is not null;

    private Guid? RefreshServerId => Scope.RefreshServerId;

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

    public string ListSummary => scopeTotalCount == 0
        ? "Занятые лицензии не отображаются"
        : Licenses.Count == scopeTotalCount
            ? $"Показано занятых лицензий: {Licenses.Count}"
            : $"Показано занятых лицензий: {Licenses.Count} из {scopeTotalCount}";

    public string EmptyStateText
    {
        get
        {
            if (Connections.Count == 0) return "Добавьте сервер, чтобы просматривать занятые лицензии.";
            var scope = CurrentScope.ToArray();
            if (!scope.Any(c => c.IsMonitoring))
                return "Нажмите «Обновить», чтобы получить занятые лицензии выбранной области.";
            if (scope.Any(c => c.IsMonitoring && !string.IsNullOrWhiteSpace(c.Error)))
                return scope.Any(c => c.IsConnected && snapshots.ContainsKey(c.Profile.Id))
                    ? "Данные о лицензиях неполные. Проверьте состояние серверов и сообщения подключения."
                    : "Не удалось получить лицензии. Проверьте состояние серверов и сообщения подключения.";
            return scopeTotalCount == 0
                ? "В выбранной области нет занятых лицензий."
                : "Лицензии не найдены. Проверьте фильтры категории, типа и поиск.";
        }
    }

    public void SelectScope(Guid? serverId, string? clusterUuid = null)
    {
        restoringSelection = true;
        try
        {
            SelectedCategory = CategoryOptions[0];
            SelectedType = TypeOptions[0];
        }
        finally { restoringSelection = false; }
        Scope.SelectScope(serverId, clusterUuid, infobaseUuid: null);
    }

    public void SelectServer(Guid? id) => Scope.SelectServer(id);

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

    public async Task RemoveSelectedServerAsync()
    {
        if (!CanRemoveSelected || SelectedServer is not { } selected) return;
        try
        {
            await registry.RemoveConnectionAsync(selected.Profile.Id);
            SynchronizeConnections();
            SelectServer(null);
        }
        catch (Exception ex) { ShowError(ex.Message); }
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
        OnPropertyChanged(nameof(CanCancel));
        CancelRefreshCommand.NotifyCanExecuteChanged();
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        await operationGate.WaitAsync();
        isOperationBusy = true;
        NotifyBusyChanged();
        try { await operation(); }
        finally
        {
            isOperationBusy = false;
            operationGate.Release();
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
                            ApplySnapshot(current, result);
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

    private void ApplySnapshot(ServerConnectionItemViewModel connection, OneCLicenseServerInventory result)
    {
        var snapshot = result.Snapshot!;
        snapshots[connection.Profile.Id] = result;
        connection.IsConnected = true;
        connection.Warning = snapshot.Warning;
        var errors = snapshot.Clusters
            .Where(c => !string.IsNullOrWhiteSpace(c.DetailsMessage))
            .Select(c => $"{c.Cluster.NameText}: {c.DetailsMessage}")
            .ToArray();
        connection.Error = errors.Length > 0 ? string.Join("\n", errors) : null;
        var count = snapshot.Clusters.Sum(c => c.ProcessLicenses.Count + c.SessionLicenses.Count);
        connection.Status = errors.Length > 0
            ? "Частичные данные · проверьте сообщения подключения"
            : $"Кластеров: {snapshot.Clusters.Count} · занято лицензий: {count} · {snapshot.UpdatedAt:HH:mm:ss}";
    }

    private void SetFailure(ServerConnectionItemViewModel connection, string error)
    {
        snapshots.Remove(connection.Profile.Id);
        connection.IsConnected = false;
        connection.Warning = null;
        connection.Error = error;
        connection.Status = connection.LocalService is { State: not "Running" }
            ? "Локальная служба не работает" : "Ошибка подключения";
    }

    private void SynchronizeConnections()
    {
        foreach (var old in Connections.Where(c => !registry.Entries.Any(e => e.Profile == c.Profile)).ToArray())
        {
            snapshots.Remove(old.Profile.Id);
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

        RebuildFilters();
    }

    private void RebuildFilters()
    {
        Scope.Rebuild(
            Connections,
            c => c.IsConnected && snapshots.TryGetValue(c.Profile.Id, out var inv) && inv.Snapshot is not null
                ? inv.Snapshot.Clusters.Select(static cl => cl.Cluster).ToArray()
                : null,
            includeOrphanSessionInfobases: false,
            IsUnavailable);
    }

    private bool IsUnavailable(Guid? serverId, string? clusterUuid, bool clusterList)
    {
        if (Scope.ConnectionFilter?.Id is { } id && serverId != id) return false;
        return Connections.Any(c => c.Profile.Id == serverId && !c.IsConnected && !string.IsNullOrWhiteSpace(c.Error));
    }

    private IEnumerable<OccupiedLicenseRow> ScopedRows()
    {
        var serverId = Scope.ConnectionFilter?.Id;
        foreach (var connection in Connections)
        {
            if (serverId is { } id && connection.Profile.Id != id) continue;
            if (!connection.IsConnected || !snapshots.TryGetValue(connection.Profile.Id, out var inv) || inv.Snapshot is null)
                continue;
            foreach (var clusterSnapshot in inv.Snapshot.Clusters)
            {
                if (!Scope.MatchesCluster(connection.Profile.Id, clusterSnapshot.Cluster.Uuid))
                    continue;
                var seenCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var license in clusterSnapshot.SessionLicenses.Concat(clusterSnapshot.ProcessLicenses))
                {
                    var baseKey = OccupiedLicenseRow.BuildBaseKey(connection.Profile.Id, clusterSnapshot.Cluster.Uuid, license);
                    seenCounts.TryGetValue(baseKey, out var occurrence);
                    seenCounts[baseKey] = occurrence + 1;
                    yield return new OccupiedLicenseRow(connection.Profile, clusterSnapshot.Cluster, license, occurrence);
                }
            }
        }
    }

    private void RebuildLicenses()
    {
        var scoped = ScopedRows().ToArray();
        scopeTotalCount = scoped.Length;
        Summary = OneCLicenseSummary.Compute(scoped.Select(static r => r.License));

        var category = SelectedCategory?.Value ?? OneCLicenseCategoryFilter.All;
        var type = SelectedType?.Value ?? OneCLicenseTypeFilter.All;
        var search = Scope.SearchText.Trim();

        var filtered = scoped
            .Where(r => r.License.MatchesCategory(category)
                && r.License.MatchesType(type)
                && (string.IsNullOrWhiteSpace(search)
                    || r.SearchBlob.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.License.OwnerKind == OneCLicenseOwnerKind.Session ? 0 : 1)
            .ThenBy(r => r.ServerCellText, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.OwnerText, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.SeriesText, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var previousKey = SelectedLicense?.LicenseKey;
        var nextSelected = previousKey is not null
            ? filtered.FirstOrDefault(r => r.LicenseKey == previousKey)
            : null;

        restoringSelection = true;
        LicensesRebuilding?.Invoke(this, EventArgs.Empty);
        try
        {
            Licenses.Clear();
            foreach (var row in filtered) Licenses.Add(row);
            SelectedLicense = nextSelected;
        }
        finally
        {
            LicensesRebuilt?.Invoke(this, EventArgs.Empty);
            restoringSelection = false;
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

    private void UpdateStatusText()
    {
        var errors = Connections.Count(c => c.IsMonitoring && !string.IsNullOrWhiteSpace(c.Error));
        var progress = pendingTotal > 0 ? $" · обновление {pendingCompleted} из {pendingTotal}…" : string.Empty;
        Status = Connections.Count == 0
            ? "Добавьте сервер для просмотра занятых лицензий"
            : $"Серверов: {Connections.Count} · подключено: {Connections.Count(c => c.IsConnected)} · занято лицензий: {Summary.TotalCount}"
                + (errors > 0 ? $" · с ошибками: {errors}" : string.Empty)
                + progress;
    }

    public void ShowError(string message)
    {
        MessageSeverity = InfoBarSeverity.Error;
        Message = message;
    }

    partial void OnSelectedCategoryChanged(LicenseCategoryOption? value)
    {
        if (!restoringSelection) RebuildLicenses();
    }

    partial void OnSelectedTypeChanged(LicenseTypeOption? value)
    {
        if (!restoringSelection) RebuildLicenses();
    }

    private void Scope_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ServerScopeFilterViewModel.SelectedConnection))
            SelectedServer = Scope.SelectedConnection;
    }

    private void Scope_Changed(object? sender, EventArgs e) => RebuildLicenses();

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
        Scope.CanEditScope = CanEdit;
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanManageSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
        RefreshScopeCommand.NotifyCanExecuteChanged();
        RefreshAllCommand.NotifyCanExecuteChanged();
        CancelRefreshCommand.NotifyCanExecuteChanged();
    }
}

public sealed record OccupiedLicenseRow(
    OneCServerConnectionProfile Profile,
    OneCClusterInfo Cluster,
    OneCOccupiedLicenseInfo License,
    int Index)
{
    public static string BuildBaseKey(Guid profileId, string clusterUuid, OneCOccupiedLicenseInfo license)
        => string.Join('|',
            profileId.ToString("N"),
            clusterUuid.ToUpperInvariant(),
            ((int)license.OwnerKind).ToString(CultureInfo.InvariantCulture),
            (license.SessionUuid ?? license.ProcessUuid ?? string.Empty).ToUpperInvariant(),
            license.Series ?? string.Empty,
            license.EffectiveLicenseFile ?? string.Empty,
            license.ShortPresentation ?? string.Empty);

    public string LicenseKey => $"{BuildBaseKey(Profile.Id, Cluster.Uuid, License)}|{Index.ToString(CultureInfo.InvariantCulture)}";

    public bool IsSessionLicense => License.OwnerKind == OneCLicenseOwnerKind.Session;
    public bool IsProcessLicense => License.OwnerKind == OneCLicenseOwnerKind.Process;

    public string CategoryText => IsSessionLicense ? "Клиентская" : "Серверная";

    public string LicenseKindText => License.LicenseKind switch
    {
        OneCLicenseKind.Soft => "Программная",
        OneCLicenseKind.Hasp => "HASP",
        OneCLicenseKind.Other => License.LicenseType ?? "Другой",
        _ => "-"
    };

    public string LicenseTypeRawText => string.IsNullOrWhiteSpace(License.LicenseType) ? "-" : License.LicenseType;

    public string OwnerText => IsSessionLicense
        ? (string.IsNullOrWhiteSpace(License.UserName) ? "Пользователь не указан" : License.UserName)
        : FormatProcessLabel(License.ProcessHost, License.ProcessPort, License.Pid, includePrefix: true);

    public string OwnerTooltip => IsSessionLicense
        ? string.Join("\n", new[]
        {
            OwnerText,
            string.IsNullOrWhiteSpace(License.SessionId) ? null : $"Сеанс: {License.SessionId}",
            string.IsNullOrWhiteSpace(License.AppId) ? null : $"Приложение: {OneCSessionInfo.FormatApplicationName(License.AppId)} ({License.AppId})",
            string.IsNullOrWhiteSpace(License.Host) ? null : $"Компьютер: {License.Host}",
            string.IsNullOrWhiteSpace(License.ClientIp) ? null : $"IP: {License.ClientIp}"
        }.Where(static s => !string.IsNullOrWhiteSpace(s)))
        : string.Join("\n", new[]
        {
            OwnerText,
            string.IsNullOrWhiteSpace(License.ProcessUuid) ? null : $"UUID: {License.ProcessUuid}"
        }.Where(static s => !string.IsNullOrWhiteSpace(s)));

    public string TargetText => IsSessionLicense
        ? FormatInfobaseTarget()
        : (License.Pid is { } pid ? $"PID {pid}" : FormatProcessLabel(License.ProcessHost, License.ProcessPort, null, includePrefix: false));

    public string TargetTooltip => IsSessionLicense
        ? string.Join("\n", new[]
        {
            $"База: {InfobaseNameText}",
            $"Приложение: {ApplicationText}",
            string.IsNullOrWhiteSpace(License.SessionId) ? null : $"Сеанс: {License.SessionId}"
        }.Where(static s => !string.IsNullOrWhiteSpace(s)))
        : OwnerTooltip;

    public string HostText => string.IsNullOrWhiteSpace(License.Host ?? License.ProcessHost)
        ? "-"
        : (License.Host ?? License.ProcessHost)!;

    public string IssuedByText => License.IssuedByServer switch
    {
        true => "Сервером",
        false => IsSessionLicense ? "Клиентом" : "Локально",
        null => "-"
    };

    public string IssuedByDetailText => License.IssuedByServer switch
    {
        true => "Да (выдана сервером)",
        false => IsSessionLicense ? "Нет (получена клиентом)" : "Нет (локально)",
        null => "-"
    };

    public string NetText => License.Net switch
    {
        true => "Сетевая",
        false => "Локальная",
        null => "-"
    };

    public string MaxUsersText => (License.MaxUsersCurrent, License.MaxUsersAll) switch
    {
        (null, null) => "-",
        (int cur, int all) when cur == all => all.ToString(CultureInfo.InvariantCulture),
        (int cur, int all) => $"{cur} / {all}",
        (int cur, null) => cur.ToString(CultureInfo.InvariantCulture),
        (null, int all) => all.ToString(CultureInfo.InvariantCulture)
    };

    public string MaxUsersDetailText => (License.MaxUsersCurrent, License.MaxUsersAll) switch
    {
        (null, null) => "-",
        (int cur, int all) when cur == all => $"{all} (всего / текущая)",
        (int cur, int all) => $"Текущая: {cur}, всего: {all}",
        (int cur, null) => $"Текущая: {cur}",
        (null, int all) => $"Всего: {all}"
    };

    public int MaxUsersSort => License.MaxUsersAll ?? License.MaxUsersCurrent ?? -1;

    public string SeriesText => string.IsNullOrWhiteSpace(License.Series) ? "-" : License.Series;

    public string ShortPresentationText => !string.IsNullOrWhiteSpace(License.ShortPresentation)
        ? License.ShortPresentation
        : !string.IsNullOrWhiteSpace(License.License)
            ? License.License
            : "-";

    public string FullPresentationText => !string.IsNullOrWhiteSpace(License.FullPresentation)
        ? License.FullPresentation
        : ShortPresentationText;

    public string LicenseFileText => string.IsNullOrWhiteSpace(License.EffectiveLicenseFile)
        ? "-"
        : License.EffectiveLicenseFile;

    public string RmngrText
    {
        get
        {
            var address = !string.IsNullOrWhiteSpace(License.RmngrAddress)
                ? (License.RmngrPort is { } port ? $"{License.RmngrAddress}:{port}" : License.RmngrAddress)
                : (License.RmngrPort is { } onlyPort ? $":{onlyPort}" : null);
            var pid = License.RmngrPid is { } p ? $"PID {p}" : null;
            return (address, pid) switch
            {
                (not null, not null) => $"{address} ({pid})",
                (not null, null) => address,
                (null, not null) => pid,
                _ => "-"
            };
        }
    }

    public string ServerCellText => ServerConnectionPresentation.FormatServerCellText(Profile, Environment.MachineName);
    public string ServerDetails => $"{Profile.EndpointLabel} · Платформа: {Profile.PlatformVersion}";
    public string ClusterAddressText => Cluster.Host is null || Cluster.Port is null ? "-" : $"{Cluster.Host}:{Cluster.Port}";
    public string ClusterDisplayText => ServerDataScopePresentation.ClusterCaption(Cluster.NameText, ClusterAddressText);
    public string ClusterUuidText => string.IsNullOrWhiteSpace(Cluster.Uuid) ? "-" : Cluster.Uuid;

    // Session detail fields
    public string UserNameText => string.IsNullOrWhiteSpace(License.UserName) ? "-" : License.UserName;
    public string InfobaseNameText => !string.IsNullOrWhiteSpace(License.InfobaseName)
        ? License.InfobaseName
        : !string.IsNullOrWhiteSpace(License.InfobaseUuid)
            ? License.InfobaseUuid
            : "-";
    public string ApplicationText => string.IsNullOrWhiteSpace(License.AppId)
        ? "-"
        : FormatApplication();
    public string SessionIdText => string.IsNullOrWhiteSpace(License.SessionId) ? "-" : License.SessionId;
    public string SessionUuidText => string.IsNullOrWhiteSpace(License.SessionUuid) ? "-" : License.SessionUuid;
    public string ClientIpText => string.IsNullOrWhiteSpace(License.ClientIp) ? "-" : License.ClientIp;

    // Process detail fields
    public string ProcessAddressText => FormatProcessLabel(License.ProcessHost, License.ProcessPort, null, includePrefix: false);
    public string ProcessPidText => License.Pid?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public string ProcessUuidText => string.IsNullOrWhiteSpace(License.ProcessUuid) ? "-" : License.ProcessUuid;

    public string SearchBlob => string.Join(' ',
        CategoryText,
        LicenseKindText,
        License.LicenseType ?? string.Empty,
        OwnerText,
        InfobaseNameText,
        License.AppId ?? string.Empty,
        ApplicationText,
        HostText,
        ClientIpText,
        SeriesText,
        ShortPresentationText,
        FullPresentationText,
        LicenseFileText,
        RmngrText,
        SessionIdText,
        ProcessPidText,
        ServerCellText,
        ServerDetails,
        ClusterDisplayText,
        Cluster.NameText,
        IssuedByText,
        NetText);

    private string FormatInfobaseTarget()
    {
        if (!string.IsNullOrWhiteSpace(License.InfobaseName))
            return License.InfobaseName;
        if (!string.IsNullOrWhiteSpace(License.AppId))
            return OneCSessionInfo.FormatApplicationName(License.AppId);
        return "-";
    }

    private string FormatApplication()
    {
        var display = OneCSessionInfo.FormatApplicationName(License.AppId);
        return string.Equals(display, License.AppId, StringComparison.OrdinalIgnoreCase)
            ? display
            : $"{display} ({License.AppId})";
    }

    private static string FormatProcessLabel(string? host, int? port, int? pid, bool includePrefix)
    {
        var prefix = includePrefix ? "rphost " : string.Empty;
        var address = !string.IsNullOrWhiteSpace(host) && port is not null
            ? $"{host}:{port}"
            : !string.IsNullOrWhiteSpace(host)
                ? host
                : port is not null
                    ? $":{port}"
                    : null;
        if (address is not null)
            return pid is not null ? $"{prefix}{address} (PID {pid})" : $"{prefix}{address}";
        if (pid is not null)
            return $"{prefix}PID {pid}";
        return includePrefix ? "rphost" : "-";
    }
}
