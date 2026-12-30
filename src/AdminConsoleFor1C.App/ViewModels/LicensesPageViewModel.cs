using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public enum OneCLicenseTab
{
    Available = 0,
    Occupied = 1
}

public sealed record LicenseCategoryOption(OneCLicenseCategoryFilter Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record LicenseTypeOption(OneCLicenseTypeFilter Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record LicenseSourceOption(string Key, string Label, bool IsAll, bool IsLocalOnly, Guid? ServerId, string? ExternalSourceLabel = null)
{
    public static LicenseSourceOption All { get; } = new("all", "Все источники", IsAll: true, IsLocalOnly: false, ServerId: null);
    public static LicenseSourceOption Local { get; } = new("local", OneCLicensePoolBuilder.LocalSourceLabel, IsAll: false, IsLocalOnly: true, ServerId: null);

    public override string ToString() => Label;
}

public sealed record ActiveLicensePoolFilter(string PoolKey, string DisplayTitle, IReadOnlySet<string> MatchedKeys);

public sealed partial class LicensesPageViewModel : ObservableObject, IDisposable
{
    public const string OccupancyDisclaimerText =
        "Занятость рассчитана по подключённым в консоли кластерам (файловые ИБ и неподключённые серверы не учитываются)";

    private readonly OneCLicenseInventoryReader reader;
    private readonly ServerConnectionRegistry registry;
    private readonly IOneCLocalLicenseInventory localInventory;
    private readonly string machineName;
    private readonly Func<DateTimeOffset> clock;
    private readonly Dictionary<Guid, OneCLicenseServerInventory> snapshots = [];
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private OneCLocalLicenseInventorySnapshot localSnapshot = OneCLocalLicenseInventorySnapshot.Empty;
    private string? localReadError;
    private bool hasLoadedLocalInventory;
    private bool lastLocalRefreshCancelled;
    private Task? loadTask;
    private Task? activationTask;
    private CancellationTokenSource? refreshCts;
    private bool activationRequested;
    private bool isOperationBusy;
    private bool restoringSelection;
    private int disposed;
    private int pendingTotal;
    private int pendingCompleted;
    private int scopeTotalCount;
    private int allOccupiedTotalCount;
    private int availableScopeTotalCount;
    private int allAvailableTotalCount;

    public LicensesPageViewModel(
        OneCLicenseInventoryReader reader,
        ServerConnectionRegistry registry,
        IOneCLocalLicenseInventory? localInventory = null,
        string? machineName = null,
        Func<DateTimeOffset>? clock = null)
    {
        this.reader = reader ?? throw new ArgumentNullException(nameof(reader));
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        this.localInventory = localInventory ?? NullOneCLocalLicenseInventory.Instance;
        this.machineName = string.IsNullOrWhiteSpace(machineName) ? Environment.MachineName : machineName;
        this.clock = clock ?? (() => DateTimeOffset.Now);

        Scope = new("Общий список лицензий", "Пользователь, база, серия, файл, rmngr, PID", this.machineName);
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
        AvailableSelectedType = TypeOptions[0];

        AvailableSourceOptions.Add(LicenseSourceOption.All);
        AvailableSourceOptions.Add(LicenseSourceOption.Local);
        SelectedAvailableSource = LicenseSourceOption.All;

        this.registry.PropertyChanged += Registry_PropertyChanged;
        this.registry.ConnectionsChanged += Registry_ConnectionsChanged;
        if (this.registry.Entries.Count > 0)
            SynchronizeConnections();
    }

    public event EventHandler? LicensesRebuilding;
    public event EventHandler? LicensesRebuilt;
    public event EventHandler? AvailableLicensesRebuilding;
    public event EventHandler? AvailableLicensesRebuilt;

    public ServerConnectionRegistry Registry => registry;
    public ServerScopeFilterViewModel Scope { get; }
    public IReadOnlyList<LicenseCategoryOption> CategoryOptions { get; }
    public IReadOnlyList<LicenseTypeOption> TypeOptions { get; }
    public string OccupancyDisclaimer => OccupancyDisclaimerText;

    public ObservableCollection<ServerConnectionItemViewModel> Connections { get; } = [];
    public ObservableCollection<ServerConnectionFilter> ConnectionFilters => Scope.ConnectionFilters;
    public ObservableCollection<ServerClusterFilter> Clusters => Scope.Clusters;
    public ObservableCollection<OccupiedLicenseRow> Licenses { get; } = [];
    public ObservableCollection<AvailableLicenseRow> AvailableLicenses { get; } = [];
    public ObservableCollection<LicenseSourceOption> AvailableSourceOptions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailableTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsOccupiedTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial OneCLicenseTab SelectedTab { get; set; } = OneCLicenseTab.Available;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManageSelected))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    public partial ServerConnectionItemViewModel? SelectedServer { get; set; }

    [ObservableProperty] public partial LicenseCategoryOption? SelectedCategory { get; set; }
    [ObservableProperty] public partial LicenseTypeOption? SelectedType { get; set; }
    [ObservableProperty] public partial LicenseSourceOption? SelectedAvailableSource { get; set; }
    [ObservableProperty] public partial LicenseTypeOption? AvailableSelectedType { get; set; }
    [ObservableProperty] public partial string AvailableSearchText { get; set; } = string.Empty;

    [ObservableProperty] public partial bool IsAutoRefreshEnabled { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; set; }
    [ObservableProperty] public partial InfoBarSeverity MessageSeverity { get; set; } = InfoBarSeverity.Informational;
    [ObservableProperty] public partial string Status { get; set; } = "Загрузка лицензий…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLicense))]
    [NotifyPropertyChangedFor(nameof(ShowOccupiedDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial OccupiedLicenseRow? SelectedLicense { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOccupiedDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial bool IsOccupiedDetailsPaneOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedAvailableLicense))]
    [NotifyPropertyChangedFor(nameof(ShowAvailableDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    [NotifyCanExecuteChangedFor(nameof(ShowOccupiedForSelectedCommand))]
    public partial AvailableLicenseRow? SelectedAvailableLicense { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAvailableDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial bool IsAvailableDetailsPaneOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivePoolFilter))]
    [NotifyPropertyChangedFor(nameof(ActivePoolFilterMessage))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    public partial ActiveLicensePoolFilter? ActivePoolFilter { get; set; }

    [ObservableProperty] public partial OneCLicenseSummary Summary { get; set; } = OneCLicenseSummary.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailableTotalTooltip))]
    [NotifyPropertyChangedFor(nameof(AvailableOccupiedTooltip))]
    [NotifyPropertyChangedFor(nameof(AvailableRemainingTooltip))]
    [NotifyPropertyChangedFor(nameof(AvailableAttentionTooltip))]
    public partial OneCAvailableLicenseSummary AvailableSummary { get; set; } = OneCAvailableLicenseSummary.Empty;

    public bool IsAvailableTabSelected => SelectedTab == OneCLicenseTab.Available;
    public bool IsOccupiedTabSelected => SelectedTab == OneCLicenseTab.Occupied;
    public string AvailableTabText => hasLoadedLocalInventory || allAvailableTotalCount > 0
        ? $"Доступные ({allAvailableTotalCount})"
        : "Доступные";
    public string OccupiedTabText => allOccupiedTotalCount > 0 || Connections.Any(static c => c.IsConnected)
        ? $"Занятые ({allOccupiedTotalCount})"
        : "Занятые";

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
    public bool ShowOccupiedDetailsPane => IsOccupiedDetailsPaneOpen && SelectedLicense is not null;
    public bool HasSelectedAvailableLicense => SelectedAvailableLicense is not null;
    public bool ShowAvailableDetailsPane => IsAvailableDetailsPaneOpen && SelectedAvailableLicense is not null;
    public bool CanToggleDetailsPane => (IsAvailableTabSelected && HasSelectedAvailableLicense)
        || (IsOccupiedTabSelected && HasSelectedLicense);
    public bool IsActiveDetailsPaneOpen
    {
        get => IsAvailableTabSelected ? ShowAvailableDetailsPane : ShowOccupiedDetailsPane;
        set
        {
            if (IsAvailableTabSelected)
                IsAvailableDetailsPaneOpen = value && SelectedAvailableLicense is not null;
            else
                IsOccupiedDetailsPaneOpen = value && SelectedLicense is not null;
        }
    }
    public bool HasActivePoolFilter => ActivePoolFilter is not null;
    public string ActivePoolFilterMessage => ActivePoolFilter is { } filter
        ? $"Показаны занятые лицензии для пула «{filter.DisplayTitle}»."
        : string.Empty;

    public string AvailableTotalTooltip
    {
        get
        {
            var parts = new List<string> { $"Всего позиций: {AvailableSummary.PoolCount}" };
            if (AvailableSummary.HasKnownSeats)
                parts.Add($"Известных мест: {AvailableSummary.TotalKnownSeats}");
            if (AvailableSummary.StationTotalCount > 0)
                parts.Add($"Локальных ключей на станцию (1 ПК): {AvailableSummary.StationTotalCount}");
            if (AvailableSummary.UnknownCapacityCount > 0)
                parts.Add($"Без известной ёмкости: {AvailableSummary.UnknownCapacityCount}");
            return string.Join("\n", parts);
        }
    }

    public string AvailableOccupiedTooltip
        => $"Занято по подключённым кластерам и данным HASP: {AvailableSummary.OccupiedTotalCount}.\nВключает серверные лицензии на комбинированных пулах (они не вычитаются из клиентского остатка).";

    public string AvailableRemainingTooltip
    {
        get
        {
            var parts = new List<string>();
            if (AvailableSummary.HasKnownSeats)
                parts.Add($"Свободных мест (с известной ёмкостью): {AvailableSummary.RemainingKnownSeats}");
            if (AvailableSummary.StationTotalCount > 0)
                parts.Add($"Свободных локальных ключей (1 ПК): {AvailableSummary.StationFreeCount} из {AvailableSummary.StationTotalCount}");
            if (AvailableSummary.UnknownCapacityCount > 0)
                parts.Add($"Позиций без известного остатка: {AvailableSummary.UnknownCapacityCount}");
            return parts.Count > 0 ? string.Join("\n", parts) : "Остаток неизвестен.";
        }
    }

    public string AvailableAttentionTooltip
        => $"Истекли или неисправны: {AvailableSummary.ExpiredCount}\nИстекают в ближайшие {OneCLicensePoolBuilder.ExpiringSoonThresholdDays} дн. или требуют внимания: {AvailableSummary.ExpiringSoonCount}";

    public IReadOnlyList<string> LocalWarningItems
    {
        get
        {
            if (string.IsNullOrWhiteSpace(localReadError))
                return localSnapshot.Warnings;
            var list = new List<string>(localSnapshot.Warnings.Count + 1) { localReadError };
            list.AddRange(localSnapshot.Warnings);
            return list;
        }
    }

    public string LocalWarnings => string.Join("\n", LocalWarningItems);
    public int LocalWarningCount => LocalWarningItems.Count;
    public bool HasLocalWarning => LocalWarningItems.Count > 0;

    private bool IsLocalConnection(ServerConnectionItemViewModel connection)
        => connection.LocalService is not null
            || connection.IsDiscovered
            || ServerConnectionPresentation.IsLocalHost(connection.Profile.Host, machineName);

    private Func<ServerConnectionItemViewModel, bool> BuildCurrentScopePredicate()
    {
        if (SelectedTab == OneCLicenseTab.Available)
        {
            var source = SelectedAvailableSource;
            if (source is { IsLocalOnly: true })
                return IsLocalConnection;
            if (source?.ServerId is { } sourceServerId)
                return c => c.Profile.Id == sourceServerId;
            return static _ => true;
        }

        var occupiedServerId = Scope.RefreshServerId;
        return occupiedServerId is { } id
            ? c => c.Profile.Id == id
            : static _ => true;
    }

    private IEnumerable<ServerConnectionItemViewModel> OccupiedScope
        => Connections.Where(c => Scope.RefreshServerId is not { } id || c.Profile.Id == id);

    private IEnumerable<ServerConnectionItemViewModel> CurrentScope
        => Connections.Where(BuildCurrentScopePredicate());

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

    public string AvailableListSummary => availableScopeTotalCount == 0
        ? "Доступные лицензии не отображаются"
        : AvailableLicenses.Count == availableScopeTotalCount
            ? $"Показано лицензий и ключей: {AvailableLicenses.Count}"
            : $"Показано лицензий и ключей: {AvailableLicenses.Count} из {availableScopeTotalCount}";

    public string EmptyStateText
    {
        get
        {
            if (ActivePoolFilter is not null)
                return "Для выбранной лицензии нет занятых сеансов или процессов. Сбросьте фильтр, чтобы увидеть все занятые лицензии.";
            if (Connections.Count == 0) return "Добавьте сервер, чтобы просматривать занятые лицензии.";
            var scope = OccupiedScope.ToArray();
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

    public string AvailableEmptyStateText
    {
        get
        {
            if (!hasLoadedLocalInventory)
            {
                if (lastLocalRefreshCancelled)
                    return "Обновление отменено. Нажмите «Обновить», чтобы загрузить локальные и серверные лицензии.";
                if (!string.IsNullOrWhiteSpace(localReadError))
                    return "Не удалось проверить локальные лицензии. Подробности указаны в предупреждении выше.";
                return "Нажмите «Обновить», чтобы проверить локальные файлы .lic, ключи HASP и подключённые серверы.";
            }

            if (availableScopeTotalCount == 0)
            {
                if (SelectedAvailableSource is { IsAll: false })
                    return "Для выбранного источника лицензии не найдены.";
                return "Локальные программные лицензии (.lic), ключи HASP и занятые пулы не найдены.";
            }

            return "Лицензии не найдены. Проверьте фильтры источника, типа и поиск.";
        }
    }

    public void SelectScope(Guid? serverId, string? clusterUuid = null)
    {
        restoringSelection = true;
        try
        {
            SelectedCategory = CategoryOptions[0];
            SelectedType = TypeOptions[0];
            ActivePoolFilter = null;
            if (serverId is not null || !string.IsNullOrWhiteSpace(clusterUuid))
                SelectedTab = OneCLicenseTab.Occupied;
        }
        finally { restoringSelection = false; }
        Scope.SelectScope(serverId, clusterUuid, infobaseUuid: null);
    }

    public void SelectServer(Guid? id) => Scope.SelectServer(id);

    [RelayCommand(CanExecute = nameof(HasSelectedAvailableLicense))]
    private void ShowOccupiedForSelected()
    {
        if (SelectedAvailableLicense is { } row)
            ShowOccupiedForPool(row);
    }

    public void ShowOccupiedForPool(AvailableLicenseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var matchedSet = new HashSet<string>(row.Pool.MatchedOccupiedKeys, StringComparer.Ordinal);
        var targetServerId = row.Pool.ServerId is { } id && !row.Pool.IsLocalSource ? id : (Guid?)null;

        restoringSelection = true;
        try
        {
            SelectedCategory = CategoryOptions[0];
            SelectedType = TypeOptions[0];
            ActivePoolFilter = new ActiveLicensePoolFilter(row.Pool.PoolKey, row.TitleText, matchedSet);
            SelectedTab = OneCLicenseTab.Occupied;
            Scope.SelectScope(targetServerId, clusterUuid: null, infobaseUuid: null);
        }
        finally { restoringSelection = false; }

        RebuildLicenses();
    }

    [RelayCommand]
    private void ClearPoolFilter()
    {
        if (ActivePoolFilter is null) return;
        ActivePoolFilter = null;
        RebuildLicenses();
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
                return BuildCurrentScopePredicate();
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
    private Task RefreshScopeAsync() => RefreshConnectionsAsync(BuildCurrentScopePredicate);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task RefreshAllAsync() => RefreshConnectionsAsync(static () => static _ => true);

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
        if (Volatile.Read(ref disposed) != 0) return;
        try { await operationGate.WaitAsync(); }
        catch (ObjectDisposedException ex)
        {
            System.Diagnostics.Trace.TraceInformation($"LicensesPageViewModel disposed before operation start: {ex.Message}");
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
                System.Diagnostics.Trace.TraceInformation($"LicensesPageViewModel disposed during operation: {ex.Message}");
            }
            if (Volatile.Read(ref disposed) == 0)
                NotifyBusyChanged();
        }
    }

    private async Task<(OneCLocalLicenseInventorySnapshot? Snapshot, string? Error)> TryReadLocalInventoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await localInventory.ReadAsync(cancellationToken);
            return (snapshot, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, $"Не удалось проверить локальные лицензии: {ex.Message}");
        }
    }

    private void ApplyLocalResult((OneCLocalLicenseInventorySnapshot? Snapshot, string? Error) result)
    {
        if (result.Snapshot is not null)
        {
            localSnapshot = result.Snapshot;
            hasLoadedLocalInventory = true;
        }
        localReadError = result.Error;
        lastLocalRefreshCancelled = false;
    }

    private Task RefreshConnectionsAsync(Func<Func<ServerConnectionItemViewModel, bool>> getScopePredicate)
    {
        return RunOperationAsync(async () =>
        {
            if (!IsLoaded) return;
            Message = null;
            lastLocalRefreshCancelled = false;
            using var cts = new CancellationTokenSource();
            refreshCts = cts;
            OnPropertyChanged(nameof(CanCancel));
            CancelRefreshCommand.NotifyCanExecuteChanged();

            var previousStatuses = new Dictionary<Guid, string>();
            var previousMonitoring = new Dictionary<Guid, bool>();
            var completedIds = new HashSet<Guid>();
            ServerConnectionItemViewModel[] available = [];
            var localApplied = false;
            Task<(OneCLocalLicenseInventorySnapshot? Snapshot, string? Error)>? localTask = null;

            try
            {
                localTask = TryReadLocalInventoryAsync(cts.Token);

                var scopePredicate = getScopePredicate();
                await registry.RefreshLocalConnectionsAsync(cts.Token);
                SynchronizeConnections();
                var connections = Connections.Where(scopePredicate).ToArray();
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
                if (profiles.Length > 0)
                {
                    await using var enumerator = reader.ReadEachAsync(profiles, id => registry.GetPassword(id), cts.Token)
                        .GetAsyncEnumerator(cts.Token);
                    var moveNextTask = enumerator.MoveNextAsync().AsTask();
                    while (true)
                    {
                        if (!localApplied)
                        {
                            var completed = await Task.WhenAny(localTask, moveNextTask);
                            if (completed == localTask)
                            {
                                localApplied = true;
                                ApplyLocalResult(await localTask);
                                RebuildLicenses();
                                continue;
                            }
                        }

                        if (!await moveNextTask)
                            break;

                        var result = enumerator.Current;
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
                        moveNextTask = enumerator.MoveNextAsync().AsTask();
                    }
                }

                if (!localApplied)
                {
                    ApplyLocalResult(await localTask);
                    localApplied = true;
                    RebuildLicenses();
                }
                else if (available.Length == 0 && stopped.Length == 0)
                {
                    RebuildFilters();
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                activationRequested = false;
                if (!localApplied)
                    lastLocalRefreshCancelled = true;
                if (localTask is { IsCompleted: false })
                    _ = localTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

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
                if (localTask is { IsCompleted: false })
                    _ = localTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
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

    private List<(OccupiedLicenseRow Row, OneCOccupiedLicenseRecord Record)> BuildAllOccupiedRows()
    {
        var items = new List<(OccupiedLicenseRow, OneCOccupiedLicenseRecord)>();
        foreach (var connection in Connections)
        {
            if (!connection.IsConnected || !snapshots.TryGetValue(connection.Profile.Id, out var inv) || inv.Snapshot is null)
                continue;
            var isLocal = IsLocalConnection(connection);
            var serverLabel = ServerConnectionPresentation.FormatServerCellText(connection.Profile, machineName);
            foreach (var clusterSnapshot in inv.Snapshot.Clusters)
            {
                var seenCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var license in clusterSnapshot.SessionLicenses.Concat(clusterSnapshot.ProcessLicenses))
                {
                    var baseKey = OccupiedLicenseRow.BuildBaseKey(connection.Profile.Id, clusterSnapshot.Cluster.Uuid, license);
                    seenCounts.TryGetValue(baseKey, out var occurrence);
                    seenCounts[baseKey] = occurrence + 1;
                    var row = new OccupiedLicenseRow(connection.Profile, clusterSnapshot.Cluster, license, occurrence);
                    var record = new OneCOccupiedLicenseRecord(
                        row.LicenseKey,
                        connection.Profile.Id,
                        serverLabel,
                        isLocal,
                        clusterSnapshot.Cluster.NameText,
                        license);
                    items.Add((row, record));
                }
            }
        }
        return items;
    }

    private void RebuildAvailableSourceOptions(IReadOnlyList<OneCAvailableLicensePool> allPools)
    {
        var previousKey = SelectedAvailableSource?.Key ?? LicenseSourceOption.All.Key;
        var next = new List<LicenseSourceOption>
        {
            LicenseSourceOption.All,
            LicenseSourceOption.Local
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            LicenseSourceOption.All.Key,
            LicenseSourceOption.Local.Key
        };

        foreach (var connection in ServerConnectionPresentation.OrderForDisplay(
            Connections,
            static c => c.Profile,
            static c => c.LocalService is not null || c.IsDiscovered,
            machineName))
        {
            if (IsLocalConnection(connection)) continue;

            var key = $"srv:{connection.Profile.Id:N}";
            if (seen.Add(key))
            {
                var label = ServerConnectionPresentation.FormatServerCellText(connection.Profile, machineName);
                next.Add(new LicenseSourceOption(key, label, IsAll: false, IsLocalOnly: false, ServerId: connection.Profile.Id));
            }
        }

        foreach (var pool in allPools)
        {
            if (pool.IsLocalSource) continue;
            if (pool.ServerId is { } serverId)
            {
                var key = $"srv:{serverId:N}";
                if (seen.Add(key))
                    next.Add(new LicenseSourceOption(key, pool.SourceLabel, IsAll: false, IsLocalOnly: false, ServerId: serverId));
            }
            else
            {
                var key = $"ext:{pool.SourceLabel.ToLowerInvariant()}";
                if (seen.Add(key))
                    next.Add(new LicenseSourceOption(key, pool.SourceLabel, IsAll: false, IsLocalOnly: false, ServerId: null, ExternalSourceLabel: pool.SourceLabel));
            }
        }

        restoringSelection = true;
        try
        {
            ObservableCollectionReconciler.SyncByKey(
                AvailableSourceOptions,
                next,
                static o => o.Key,
                EqualityComparer<LicenseSourceOption>.Default.Equals,
                StringComparer.OrdinalIgnoreCase);

            var desired = AvailableSourceOptions.FirstOrDefault(o => string.Equals(o.Key, previousKey, StringComparison.OrdinalIgnoreCase))
                ?? AvailableSourceOptions[0];
            if (!Equals(SelectedAvailableSource, desired))
                SelectedAvailableSource = desired;
        }
        finally { restoringSelection = false; }
    }

    private static bool MatchesSource(OneCAvailableLicensePool pool, LicenseSourceOption? source)
    {
        if (source is null || source.IsAll)
            return true;
        if (source.IsLocalOnly)
            return pool.IsLocalSource;
        if (source.ServerId is { } serverId)
            return pool.ServerId == serverId;
        if (!string.IsNullOrWhiteSpace(source.ExternalSourceLabel))
            return !pool.IsLocalSource && string.Equals(pool.SourceLabel, source.ExternalSourceLabel, StringComparison.OrdinalIgnoreCase);
        return true;
    }

    private void RebuildLicenses()
    {
        var now = clock();
        var allOccupied = BuildAllOccupiedRows();
        allOccupiedTotalCount = allOccupied.Count;

        // Build correlated available license pools using all occupied records across connected servers.
        var allPools = OneCLicensePoolBuilder.Build(
            hasLoadedLocalInventory ? localSnapshot : OneCLocalLicenseInventorySnapshot.Empty,
            allOccupied.Select(static x => x.Record).ToArray());
        allAvailableTotalCount = allPools.Count;

        RebuildAvailableSourceOptions(allPools);

        // Keep active pool filter synchronized with the latest matched occupied keys across refreshes.
        if (ActivePoolFilter is { } currentPoolFilter)
        {
            var matchedPool = allPools.FirstOrDefault(p => string.Equals(p.PoolKey, currentPoolFilter.PoolKey, StringComparison.Ordinal));
            var refreshedKeys = matchedPool is not null
                ? new HashSet<string>(matchedPool.MatchedOccupiedKeys, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            if (!refreshedKeys.SetEquals(currentPoolFilter.MatchedKeys))
                ActivePoolFilter = currentPoolFilter with { MatchedKeys = refreshedKeys };
        }

        // Occupied tab filtering
        var serverId = Scope.ConnectionFilter?.Id;
        var scoped = allOccupied
            .Where(x => (serverId is not { } id || x.Row.Profile.Id == id)
                && Scope.MatchesCluster(x.Row.Profile.Id, x.Row.Cluster.Uuid))
            .Select(static x => x.Row)
            .ToArray();
        scopeTotalCount = scoped.Length;
        Summary = OneCLicenseSummary.Compute(scoped.Select(static r => r.License));

        var category = SelectedCategory?.Value ?? OneCLicenseCategoryFilter.All;
        var type = SelectedType?.Value ?? OneCLicenseTypeFilter.All;
        var search = Scope.SearchText.Trim();
        var poolFilter = ActivePoolFilter;

        var filteredOccupied = scoped
            .Where(r => r.License.MatchesCategory(category)
                && r.License.MatchesType(type)
                && (poolFilter is null || poolFilter.MatchedKeys.Contains(r.LicenseKey))
                && (string.IsNullOrWhiteSpace(search)
                    || r.SearchBlob.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.License.OwnerKind == OneCLicenseOwnerKind.Session ? 0 : 1)
            .ThenBy(r => r.ServerCellText, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.OwnerText, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.SeriesText, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var previousOccupiedKey = SelectedLicense?.LicenseKey;
        var nextSelectedOccupied = previousOccupiedKey is not null
            ? filteredOccupied.FirstOrDefault(r => r.LicenseKey == previousOccupiedKey)
            : null;

        // Available tab filtering
        var sourceFilter = SelectedAvailableSource;
        var scopedPools = allPools.Where(p => MatchesSource(p, sourceFilter)).ToArray();
        availableScopeTotalCount = scopedPools.Length;
        AvailableSummary = OneCAvailableLicenseSummary.Compute(scopedPools, now);

        var availableType = AvailableSelectedType?.Value ?? OneCLicenseTypeFilter.All;
        var availableSearch = AvailableSearchText.Trim();
        var filteredAvailable = scopedPools
            .Where(p => p.MatchesType(availableType))
            .Select(p => new AvailableLicenseRow(p, OneCLicensePoolBuilder.EvaluateExpiration(p, now)))
            .Where(r => string.IsNullOrWhiteSpace(availableSearch)
                || r.SearchBlob.Contains(availableSearch, StringComparison.CurrentCultureIgnoreCase))
            .ToArray();

        var previousAvailableKey = SelectedAvailableLicense?.Pool.PoolKey;
        var nextSelectedAvailable = previousAvailableKey is not null
            ? filteredAvailable.FirstOrDefault(r => string.Equals(r.Pool.PoolKey, previousAvailableKey, StringComparison.Ordinal))
            : null;

        restoringSelection = true;
        LicensesRebuilding?.Invoke(this, EventArgs.Empty);
        AvailableLicensesRebuilding?.Invoke(this, EventArgs.Empty);
        try
        {
            ObservableCollectionReconciler.SyncByKey(
                Licenses,
                filteredOccupied,
                static r => r.LicenseKey,
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.Ordinal);
            SelectedLicense = nextSelectedOccupied is not null
                ? Licenses.FirstOrDefault(r => string.Equals(r.LicenseKey, nextSelectedOccupied.LicenseKey, StringComparison.Ordinal))
                : null;

            ObservableCollectionReconciler.SyncByKey(
                AvailableLicenses,
                filteredAvailable,
                static r => r.PoolKey,
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.Ordinal);
            SelectedAvailableLicense = nextSelectedAvailable is not null
                ? AvailableLicenses.FirstOrDefault(r => string.Equals(r.PoolKey, nextSelectedAvailable.PoolKey, StringComparison.Ordinal))
                : null;
        }
        finally
        {
            AvailableLicensesRebuilt?.Invoke(this, EventArgs.Empty);
            LicensesRebuilt?.Invoke(this, EventArgs.Empty);
            restoringSelection = false;
        }

        UpdateStatusText();
        OnPropertyChanged(nameof(AvailableTabText));
        OnPropertyChanged(nameof(OccupiedTabText));
        OnPropertyChanged(nameof(ListSummary));
        OnPropertyChanged(nameof(AvailableListSummary));
        OnPropertyChanged(nameof(LocalWarnings));
        OnPropertyChanged(nameof(LocalWarningCount));
        OnPropertyChanged(nameof(HasLocalWarning));
        OnPropertyChanged(nameof(ConnectionErrors));
        OnPropertyChanged(nameof(ConnectionErrorCount));
        OnPropertyChanged(nameof(HasConnectionError));
        OnPropertyChanged(nameof(ConnectionErrorSeverity));
        OnPropertyChanged(nameof(ConnectionWarnings));
        OnPropertyChanged(nameof(ConnectionWarningCount));
        OnPropertyChanged(nameof(HasConnectionWarning));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(AvailableEmptyStateText));
        NotifyCalmSummaryChanged();
    }

    public string InlineMetricsSummaryText => IsAvailableTabSelected
        ? $"Всего мест: {AvailableSummary.TotalSeatsText} · занято: {AvailableSummary.OccupiedTotalCount} · свободно: {AvailableSummary.RemainingSeatsText} · программных: {AvailableSummary.SoftPoolCount} · HASP: {AvailableSummary.HaspPoolCount}"
        : $"Занято: {Summary.TotalCount} · клиентских: {Summary.ClientCount} · серверных: {Summary.ServerCount} · программных: {Summary.SoftCount} · HASP: {Summary.HaspCount}";

    public bool HasLicenseAttention => IsAvailableTabSelected && AvailableSummary.AttentionCount > 0;

    public string LicenseAttentionPillText => AvailableSummary.AttentionCount == 1
        ? "1 требует внимания"
        : $"{AvailableSummary.AttentionCount} требуют внимания";

    public TableCellTone LicenseAttentionTone => AvailableSummary.AttentionState == OneCLicenseExpirationState.Expired
        ? TableCellTone.Critical
        : TableCellTone.Attention;

    public int ActiveSecondaryFilterCount => IsAvailableTabSelected
        ? (AvailableSelectedType is { Value: not OneCLicenseTypeFilter.All } ? 1 : 0)
        : (Scope.SelectedCluster is { IsAll: false } ? 1 : 0)
            + (SelectedCategory is { Value: not OneCLicenseCategoryFilter.All } ? 1 : 0)
            + (SelectedType is { Value: not OneCLicenseTypeFilter.All } ? 1 : 0);

    public string FiltersButtonLabel => ActiveSecondaryFilterCount > 0
        ? $"Фильтры ({ActiveSecondaryFilterCount})"
        : "Фильтры";

    public void ClearActiveSecondaryFilters()
    {
        if (IsAvailableTabSelected)
        {
            AvailableSelectedType = TypeOptions[0];
            return;
        }

        if (Scope.Clusters.Count > 0)
            Scope.SelectedCluster = Scope.Clusters[0];
        SelectedCategory = CategoryOptions[0];
        SelectedType = TypeOptions[0];
    }

    private void NotifyCalmSummaryChanged()
    {
        OnPropertyChanged(nameof(InlineMetricsSummaryText));
        OnPropertyChanged(nameof(HasLicenseAttention));
        OnPropertyChanged(nameof(LicenseAttentionPillText));
        OnPropertyChanged(nameof(LicenseAttentionTone));
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
    }

    private void UpdateStatusText()
    {
        var errors = Connections.Count(c => c.IsMonitoring && !string.IsNullOrWhiteSpace(c.Error));
        var progress = pendingTotal > 0 ? $" · обновление {pendingCompleted} из {pendingTotal}…" : string.Empty;
        if (!hasLoadedLocalInventory && Connections.Count == 0 && isOperationBusy)
        {
            Status = "Загрузка лицензий…";
            return;
        }

        if (Connections.Count == 0)
        {
            Status = hasLoadedLocalInventory
                ? $"Доступно лицензий и ключей: {allAvailableTotalCount} · серверы 1С не добавлены{progress}"
                : "Добавьте сервер или нажмите «Обновить» для просмотра лицензий";
            return;
        }

        Status = $"Доступно: {allAvailableTotalCount} · занято: {allOccupiedTotalCount} · серверов: {Connections.Count} (подключено: {Connections.Count(c => c.IsConnected)})"
            + (errors > 0 ? $" · с ошибками: {errors}" : string.Empty)
            + progress;
    }

    public void ShowError(string message)
    {
        MessageSeverity = InfoBarSeverity.Error;
        Message = message;
    }

    public void OpenAvailableDetails(AvailableLicenseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!ReferenceEquals(SelectedAvailableLicense, row))
            SelectedAvailableLicense = row;
        IsAvailableDetailsPaneOpen = true;
    }

    public void OpenOccupiedDetails(OccupiedLicenseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!ReferenceEquals(SelectedLicense, row))
            SelectedLicense = row;
        IsOccupiedDetailsPaneOpen = true;
    }

    partial void OnSelectedLicenseChanged(OccupiedLicenseRow? value)
    {
        if (value is null)
            IsOccupiedDetailsPaneOpen = false;
    }

    partial void OnIsOccupiedDetailsPaneOpenChanged(bool value)
    {
        if (value && SelectedLicense is null)
            IsOccupiedDetailsPaneOpen = false;
    }

    partial void OnSelectedAvailableLicenseChanged(AvailableLicenseRow? value)
    {
        if (value is null)
            IsAvailableDetailsPaneOpen = false;
    }

    partial void OnIsAvailableDetailsPaneOpenChanged(bool value)
    {
        if (value && SelectedAvailableLicense is null)
            IsAvailableDetailsPaneOpen = false;
    }

    partial void OnSelectedTabChanged(OneCLicenseTab value)
    {
        OnPropertyChanged(nameof(ConnectionErrors));
        OnPropertyChanged(nameof(ConnectionErrorCount));
        OnPropertyChanged(nameof(HasConnectionError));
        OnPropertyChanged(nameof(ConnectionErrorSeverity));
        OnPropertyChanged(nameof(ConnectionWarnings));
        OnPropertyChanged(nameof(ConnectionWarningCount));
        OnPropertyChanged(nameof(HasConnectionWarning));
        NotifyCalmSummaryChanged();
    }

    partial void OnSelectedCategoryChanged(LicenseCategoryOption? value)
    {
        if (!restoringSelection) RebuildLicenses();
    }

    partial void OnSelectedTypeChanged(LicenseTypeOption? value)
    {
        if (!restoringSelection) RebuildLicenses();
    }

    partial void OnSelectedAvailableSourceChanged(LicenseSourceOption? value)
    {
        if (!restoringSelection) RebuildLicenses();
    }

    partial void OnAvailableSelectedTypeChanged(LicenseTypeOption? value)
    {
        if (!restoringSelection) RebuildLicenses();
    }

    partial void OnAvailableSearchTextChanged(string value)
    {
        if (!restoringSelection) RebuildLicenses();
    }

    private void Scope_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ServerScopeFilterViewModel.SelectedConnection))
            SelectedServer = Scope.SelectedConnection;
    }

    private void Scope_Changed(object? sender, EventArgs e)
    {
        if (!restoringSelection) RebuildLicenses();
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

public sealed record AvailableLicenseRow(
    OneCAvailableLicensePool Pool,
    OneCLicenseExpirationResult Expiration)
{
    public string PoolKey => Pool.PoolKey;
    public bool IsSoftwareLicense => Pool.SourceKind == OneCAvailableLicenseSourceKind.LocalSoftware;
    public bool IsHaspAccLicense => Pool.SourceKind == OneCAvailableLicenseSourceKind.LocalHaspAcc;
    public bool IsHaspPnpLicense => Pool.SourceKind == OneCAvailableLicenseSourceKind.LocalHaspPnp;
    public bool IsRemoteRacLicense => Pool.SourceKind == OneCAvailableLicenseSourceKind.RemoteRac;
    public bool HasDetailsNote => !string.IsNullOrWhiteSpace(Pool.DetailsNote);
    public bool HasOccupied => Pool.RacOccupiedTotal > 0;
    public string DetailsNoteText => Pool.DetailsNote ?? string.Empty;
    public string ShowOccupiedButtonText => Pool.RacOccupiedTotal > 0
        ? $"Показать занятые ({Pool.RacOccupiedTotal})"
        : "Показать занятые";

    public string TotalText => Pool.IsStationLicense
        ? "1 ПК"
        : Pool.TotalCount is > 0 and var total
            ? total.ToString(CultureInfo.InvariantCulture)
            : "-";

    public int TotalSort => Pool.IsStationLicense ? 1 : Pool.TotalCount ?? -1;

    public string TotalTooltip => Pool.IsStationLicense
        ? "1 ПК - локальный ключ на рабочую станцию"
        : Pool.TotalCount is > 0 and var total
            ? $"Всего мест: {total}"
            : "Ёмкость неизвестна";

    public string OccupiedText
    {
        get
        {
            if (IsHaspAccLicense || IsHaspPnpLicense)
            {
                if (Pool.ClientOccupiedCount > 0 && Pool.ServerOccupiedCount > 0)
                {
                    var breakdown = $"{Pool.ClientOccupiedCount} кл. (+{Pool.ServerOccupiedCount} серв.)";
                    return Pool.HaspLoginCount is { } logc && logc > Pool.RacOccupiedTotal
                        ? $"{Pool.EffectiveOccupiedCount} ({breakdown})"
                        : breakdown;
                }
                return Pool.EffectiveOccupiedCount.ToString(CultureInfo.InvariantCulture);
            }

            if (Pool.Category == OneCLicensePoolCategory.Server)
            {
                return Pool.ClientOccupiedCount > 0
                    ? $"{Pool.ServerOccupiedCount} серв. (+{Pool.ClientOccupiedCount} кл.)"
                    : Pool.ServerOccupiedCount.ToString(CultureInfo.InvariantCulture);
            }

            return Pool.ServerOccupiedCount > 0
                ? $"{Pool.ClientOccupiedCount} кл. (+{Pool.ServerOccupiedCount} серв.)"
                : Pool.ClientOccupiedCount.ToString(CultureInfo.InvariantCulture);
        }
    }

    public int OccupiedSort
    {
        get
        {
            if (IsHaspAccLicense || IsHaspPnpLicense)
                return Pool.EffectiveOccupiedCount * 1000 + Pool.RacOccupiedTotal;
            var secondary = Pool.Category == OneCLicensePoolCategory.Server
                ? Pool.ClientOccupiedCount
                : Pool.ServerOccupiedCount;
            return Pool.EffectiveOccupiedCount * 1000 + secondary;
        }
    }

    public string OccupiedTooltip
    {
        get
        {
            var parts = new List<string>();
            if (IsHaspAccLicense && Pool.HaspLoginCount is { } logc)
                parts.Add($"По данным hasplms (logc): {logc}");
            parts.Add($"Клиентских (rac): {Pool.ClientOccupiedCount}");
            parts.Add($"Серверных (rac): {Pool.ServerOccupiedCount}");
            if (!IsHaspAccLicense && !IsHaspPnpLicense
                && (Pool.IsDeveloperLicense || Pool.Category == OneCLicensePoolCategory.Combined))
                parts.Add("Для остатка учитываются только клиентские места.");
            return string.Join("\n", parts);
        }
    }

    public string OccupiedDetailText
    {
        get
        {
            var parts = new List<string>();
            if (IsHaspAccLicense && Pool.HaspLoginCount is { } logc)
                parts.Add($"hasplms: {logc}");
            parts.Add($"кл.: {Pool.ClientOccupiedCount}");
            parts.Add($"серв.: {Pool.ServerOccupiedCount}");
            return $"{OccupiedText} ({string.Join(", ", parts)})";
        }
    }

    public string RemainingText => Pool.IsStationLicense
        ? ((Pool.RemainingCount ?? 0) > 0 ? "1 ПК" : "0")
        : Pool.RemainingCount is { } rem
            ? rem.ToString(CultureInfo.InvariantCulture)
            : "-";

    public int RemainingSort => Pool.RemainingCount ?? -1;

    public string RemainingTooltip => Pool.IsStationLicense
        ? ((Pool.RemainingCount ?? 0) > 0
            ? "Свободен (локальный ключ на 1 ПК)"
            : "Занят (локальный ключ на 1 ПК)")
        : Pool.RemainingCount is { } rem
            ? $"Осталось мест: {rem}"
            : "Остаток неизвестен";

    public string LicenseKindText => Pool.LicenseKind switch
    {
        OneCLicenseKind.Soft => "Программная",
        OneCLicenseKind.Hasp => "Аппаратная HASP",
        OneCLicenseKind.Other => "Другая",
        _ => "-"
    };

    public string CategoryText
    {
        get
        {
            if (IsHaspAccLicense || IsHaspPnpLicense)
            {
                var baseText = string.IsNullOrWhiteSpace(Pool.CategoryRaw) ? "Ключ HASP" : Pool.CategoryRaw;
                var usage = Pool.Category switch
                {
                    OneCLicensePoolCategory.Client => "клиентская",
                    OneCLicensePoolCategory.Server => "серверная",
                    OneCLicensePoolCategory.Combined => "комбинированная",
                    _ => null
                };
                return usage is not null ? $"{baseText} · {usage}" : baseText;
            }

            if (Pool.IsDeveloperLicense)
                return "Для разработчиков";

            return Pool.Category switch
            {
                OneCLicensePoolCategory.Client => "Клиентская",
                OneCLicensePoolCategory.Server => "Серверная",
                OneCLicensePoolCategory.Combined => "Комбинированная",
                _ => string.IsNullOrWhiteSpace(Pool.CategoryRaw) ? "-" : Pool.CategoryRaw
            };
        }
    }

    public string CategoryDetailText => Pool.IsDeveloperLicense
        ? "Комбинированная (для разработчиков)"
        : CategoryText;

    public string SourceText => Pool.SourceLabel;

    public string SourceTooltip => Pool.SourceKind switch
    {
        OneCAvailableLicenseSourceKind.LocalSoftware => $"Локальный файл .lic ({Pool.SourceLabel})",
        OneCAvailableLicenseSourceKind.LocalHaspAcc => $"Sentinel Admin Control Center ({Pool.SourceLabel})",
        OneCAvailableLicenseSourceKind.LocalHaspPnp => "Локальное USB-устройство (Windows PnP)",
        OneCAvailableLicenseSourceKind.RemoteRac => $"Восстановлено по занятым лицензиям rac ({Pool.SourceLabel})",
        _ => Pool.SourceLabel
    };

    public OneCLicenseExpirationState ExpirationState => Expiration.State;

    public string ExpirationStatusText => Expiration.Text;

    public string ExpirationStatusTooltip
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Pool.ExpiresAtRaw) && Pool.ExpiresAtRaw != Expiration.Text)
                return $"{Expiration.Text}\nИсходное значение: {Pool.ExpiresAtRaw}";
            return Expiration.Text;
        }
    }

    public int ExpirationSort => Expiration.State switch
    {
        OneCLicenseExpirationState.Expired => 0,
        OneCLicenseExpirationState.ExpiringSoon => 1 + (Expiration.DaysRemaining ?? 0),
        OneCLicenseExpirationState.Valid => 10000 + (Expiration.DaysRemaining ?? 0),
        OneCLicenseExpirationState.Perpetual => int.MaxValue - 1,
        _ => int.MaxValue
    };

    public string TitleText => Pool.Title;
    public string SeriesText => string.IsNullOrWhiteSpace(Pool.Series) ? "-" : Pool.Series;

    // Software license details
    public string SoftProductNameText => OrDash(Pool.SoftwareDetails?.ProductName);
    public string SoftLicenseTypeText => OrDash(Pool.SoftwareDetails?.LicenseType);
    public string SoftRegNumberText => OrDash(Pool.SoftwareDetails?.RegistrationNumber);
    public string SoftProductNumberText => OrDash(Pool.SoftwareDetails?.ProductNumber);
    public string SoftManufactureDateText => Pool.SoftwareDetails?.ManufactureDate is { } d
        ? d.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
        : OrDash(Pool.SoftwareDetails?.ManufactureDateRaw);
    public string SoftExpirationRawText => !string.IsNullOrWhiteSpace(Pool.SoftwareDetails?.ExpiresAtRaw)
        ? $"{ExpirationStatusText} ({Pool.SoftwareDetails.ExpiresAtRaw})"
        : ExpirationStatusText;
    public string SoftUsersCountText => Pool.SoftwareDetails?.UsersCount?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public string SoftPinCodesText => Pool.SoftwareDetails?.PinCodesInGroup?.ToString(CultureInfo.InvariantCulture) ?? "-";
    public string SoftBindingText => OrDash(Pool.SoftwareDetails?.Binding);
    public string SoftFilePathText => OrDash(Pool.SoftwareDetails?.FilePath);

    // HASP ACC details
    public string HaspModelText => OrDash(Pool.HaspDevice?.Model);
    public string HaspVendorText => Pool.HaspDevice is { } dev
        ? SentinelLdkJsonParser.FormatVendor(dev.VendorId, dev.VendorName)
        : "-";
    public string HaspIdText => OrDash(Pool.HaspDevice?.HaspId);
    public string HaspFeatureIdText => OrDash(Pool.HaspFeature?.FeatureId);
    public string HaspLocationText => Pool.HaspDevice is { IsLocal: true }
        ? "Локальный (Local)"
        : OrDash(Pool.HaspDevice?.Location);
    public string HaspAccessModeText
    {
        get
        {
            var acc = Pool.HaspFeature?.AccessMode;
            var cnt = Pool.HaspFeature?.CountMode;
            if (!string.IsNullOrWhiteSpace(acc) && !string.IsNullOrWhiteSpace(cnt))
                return $"{acc} / {cnt}";
            return OrDash(acc ?? cnt);
        }
    }
    public string HaspFirmwareText => OrDash(Pool.HaspDevice?.FirmwareVersion);
    public string HaspHardwareVersionText => OrDash(Pool.HaspDevice?.HardwareVersion);
    public string HaspConfigurationText => OrDash(Pool.HaspDevice?.Configuration);
    public string HaspLicenseText => OrDash(Pool.HaspFeature?.LicenseText);
    public string HaspRacSeriesText => OrDash(Pool.RacSeries);
    public bool HasHaspRacSeries => !string.IsNullOrWhiteSpace(Pool.RacSeries)
        && !string.Equals(Pool.RacSeries, Pool.HaspDevice?.HaspId, StringComparison.OrdinalIgnoreCase);

    // HASP PnP details
    public string PnpDeviceNameText => OrDash(Pool.HaspPnpDevice?.Name);
    public string PnpManufacturerText => OrDash(Pool.HaspPnpDevice?.Manufacturer);
    public string PnpDriverText => OrDash(Pool.HaspPnpDevice?.Service);
    public string PnpStatusText => OrDash(Pool.HaspPnpDevice?.Status);
    public string HaspServiceStateText => Pool.HaspServiceState switch
    {
        OneCHaspServiceState.Running => "Работает (Running)",
        OneCHaspServiceState.Stopped => "Остановлена (Stopped)",
        OneCHaspServiceState.Disabled => "Отключена (Disabled)",
        OneCHaspServiceState.NotInstalled => "Не установлена",
        _ => "Неизвестно"
    };

    // Remote RAC details
    public string RacFullPresentationText => OrDash(Pool.RacFullPresentation);
    public string RacLicenseFileText => OrDash(Pool.RacLicenseFile);
    public string RacNetText => Pool.RacNet switch
    {
        true => "Сетевая",
        false => "Локальная",
        null => "-"
    };
    public string RacRmngrText => OrDash(Pool.RacRmngr);

    public string SearchBlob => string.Join(' ',
        TitleText,
        SeriesText,
        LicenseKindText,
        CategoryText,
        SourceText,
        ExpirationStatusText,
        Pool.SoftwareDetails?.FileName ?? string.Empty,
        Pool.SoftwareDetails?.ProductNumber ?? string.Empty,
        Pool.SoftwareDetails?.Binding ?? string.Empty,
        Pool.HaspDevice?.VendorId ?? string.Empty,
        Pool.HaspDevice?.HaspName ?? string.Empty,
        Pool.HaspDevice?.Configuration ?? string.Empty,
        Pool.RacFullPresentation ?? string.Empty,
        Pool.RacLicenseFile ?? string.Empty,
        Pool.RacSeries ?? string.Empty,
        Pool.RacRmngr ?? string.Empty);

    private static string OrDash(string? value)
        => string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();

    public override string ToString() => $"{TitleText} · {LicenseKindText} · {SourceText} ({RemainingText}/{TotalText})";

    public bool HasSamePresentation(AvailableLicenseRow? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        if (Expiration != other.Expiration) return false;

        var left = Pool;
        var right = other.Pool;
        return string.Equals(left.PoolKey, right.PoolKey, StringComparison.Ordinal)
            && left.SourceKind == right.SourceKind
            && left.LicenseKind == right.LicenseKind
            && left.Category == right.Category
            && left.IsDeveloperLicense == right.IsDeveloperLicense
            && string.Equals(left.CategoryRaw, right.CategoryRaw, StringComparison.Ordinal)
            && string.Equals(left.SourceLabel, right.SourceLabel, StringComparison.Ordinal)
            && left.ServerId == right.ServerId
            && left.IsLocalSource == right.IsLocalSource
            && string.Equals(left.Title, right.Title, StringComparison.Ordinal)
            && string.Equals(left.Series, right.Series, StringComparison.Ordinal)
            && left.TotalCount == right.TotalCount
            && left.IsStationLicense == right.IsStationLicense
            && left.ClientOccupiedCount == right.ClientOccupiedCount
            && left.ServerOccupiedCount == right.ServerOccupiedCount
            && left.HaspLoginCount == right.HaspLoginCount
            && left.EffectiveOccupiedCount == right.EffectiveOccupiedCount
            && left.RemainingCount == right.RemainingCount
            && left.ExpiresAt == right.ExpiresAt
            && string.Equals(left.ExpiresAtRaw, right.ExpiresAtRaw, StringComparison.Ordinal)
            && left.IsPerpetual == right.IsPerpetual
            && string.Equals(left.StatusOverride, right.StatusOverride, StringComparison.Ordinal)
            && left.StatusOverrideSeverity == right.StatusOverrideSeverity
            && Equals(left.SoftwareDetails, right.SoftwareDetails)
            && Equals(left.HaspDevice, right.HaspDevice)
            && Equals(left.HaspFeature, right.HaspFeature)
            && Equals(left.HaspPnpDevice, right.HaspPnpDevice)
            && left.HaspServiceState == right.HaspServiceState
            && string.Equals(left.RacFullPresentation, right.RacFullPresentation, StringComparison.Ordinal)
            && string.Equals(left.RacLicenseFile, right.RacLicenseFile, StringComparison.Ordinal)
            && left.RacNet == right.RacNet
            && string.Equals(left.RacSeries, right.RacSeries, StringComparison.Ordinal)
            && string.Equals(left.RacRmngr, right.RacRmngr, StringComparison.Ordinal)
            && string.Equals(left.DetailsNote, right.DetailsNote, StringComparison.Ordinal)
            && left.MatchedOccupiedKeys.SequenceEqual(right.MatchedOccupiedKeys, StringComparer.Ordinal);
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

    public override string ToString() => $"{CategoryText} · {OwnerText} · {TargetText} · {LicenseKindText}";

    public bool HasSamePresentation(OccupiedLicenseRow? other)
        => ReferenceEquals(this, other)
            || (other is not null
                && Index == other.Index
                && Profile == other.Profile
                && Cluster.HasSameClusterMetadata(other.Cluster)
                && License.HasSameContent(other.License));
}
