using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Collections;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class OverviewPageViewModel : ObservableObject, IDisposable
{
    private readonly ClustersPageViewModel clustersViewModel;
    private readonly InfobasesPageViewModel infobasesViewModel;
    private readonly BackupsPageViewModel backupsViewModel;
    private readonly SessionsPageViewModel sessionsViewModel;
    private readonly LicensesPageViewModel licensesViewModel;
    private readonly IOneCServiceInventory serviceInventory;
    private readonly IOneCProcessInventory processInventory;
    private readonly ServerConnectionRegistry registry;

    private Action<Action> uiDispatch = static action => action();
    private bool initialized;
    private bool hasLocalServicesLoaded;
    private int localServiceCount;
    private int runningLocalServiceCount;
    private int localProcessCount;
    private string? localProcessRamText;
    private int disposed;

    public OverviewPageViewModel(
        ClustersPageViewModel clustersViewModel,
        InfobasesPageViewModel infobasesViewModel,
        BackupsPageViewModel backupsViewModel,
        SessionsPageViewModel sessionsViewModel,
        LicensesPageViewModel licensesViewModel,
        IOneCServiceInventory serviceInventory,
        IOneCProcessInventory processInventory,
        ServerConnectionRegistry registry)
    {
        this.clustersViewModel = clustersViewModel ?? throw new ArgumentNullException(nameof(clustersViewModel));
        this.infobasesViewModel = infobasesViewModel ?? throw new ArgumentNullException(nameof(infobasesViewModel));
        this.backupsViewModel = backupsViewModel ?? throw new ArgumentNullException(nameof(backupsViewModel));
        this.sessionsViewModel = sessionsViewModel ?? throw new ArgumentNullException(nameof(sessionsViewModel));
        this.licensesViewModel = licensesViewModel ?? throw new ArgumentNullException(nameof(licensesViewModel));
        this.serviceInventory = serviceInventory ?? throw new ArgumentNullException(nameof(serviceInventory));
        this.processInventory = processInventory ?? throw new ArgumentNullException(nameof(processInventory));
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));

        this.clustersViewModel.ClustersRebuilt += OnDependentDataChanged;
        this.clustersViewModel.PropertyChanged += OnDependentPropertyChanged;
        this.infobasesViewModel.InfobasesRebuilt += OnDependentDataChanged;
        this.infobasesViewModel.PropertyChanged += OnDependentPropertyChanged;
        this.backupsViewModel.RowsRebuilt += OnDependentDataChanged;
        this.backupsViewModel.PropertyChanged += OnDependentPropertyChanged;
        this.sessionsViewModel.SessionsRebuilt += OnDependentDataChanged;
        this.sessionsViewModel.PropertyChanged += OnDependentPropertyChanged;
        this.licensesViewModel.AvailableLicensesRebuilt += OnDependentDataChanged;
        this.licensesViewModel.LicensesRebuilt += OnDependentDataChanged;
        this.licensesViewModel.PropertyChanged += OnDependentPropertyChanged;

        RebuildSnapshotCore();
    }

    public ServerConnectionRegistry Registry => registry;
    public ClustersPageViewModel ClustersViewModel => clustersViewModel;

    public ObservableCollection<OverviewAttentionItem> AttentionItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroIconUri))]
    public partial OverviewHealthLevel HealthLevel { get; set; } = OverviewHealthLevel.Healthy;

    [ObservableProperty] public partial bool IsRefreshing { get; set; }
    [ObservableProperty] public partial string HeaderSubtitle { get; set; } = "Состояние подключённых серверов 1С";
    [ObservableProperty] public partial string HeroTitle { get; set; } = "Проверяем состояние серверов 1С…";
    [ObservableProperty] public partial string HeroSubtitle { get; set; } = "Считываем службы, базы, бэкапы и лицензии";
    [ObservableProperty] public partial string PrimaryStatValue { get; set; } = "0";
    [ObservableProperty] public partial string PrimaryStatLabel { get; set; } = "серверов в сети";
    [ObservableProperty] public partial string SecondaryStatValue { get; set; } = "0";
    [ObservableProperty] public partial string SecondaryStatLabel { get; set; } = "информационных баз";
    [ObservableProperty] public partial bool IsEmptyOnboarding { get; set; }
    [ObservableProperty] public partial bool HasAttentionItems { get; set; }

    [ObservableProperty] public partial OverviewCardSummary ServersCard { get; set; } = new("Проверка…", TableCellTone.Neutral, string.Empty, string.Empty, string.Empty);
    [ObservableProperty] public partial OverviewCardSummary BackupsCard { get; set; } = new("Проверка…", TableCellTone.Neutral, string.Empty, string.Empty, string.Empty);
    [ObservableProperty] public partial OverviewCardSummary SessionsCard { get; set; } = new("Проверка…", TableCellTone.Neutral, string.Empty, string.Empty, string.Empty);
    [ObservableProperty] public partial OverviewCardSummary LicensesCard { get; set; } = new("Проверка…", TableCellTone.Neutral, string.Empty, string.Empty, string.Empty);

    public string HeroIconUri => HealthLevel switch
    {
        OverviewHealthLevel.Critical => "ms-appx:///Assets/StatusHero-Critical.png",
        OverviewHealthLevel.Warning => "ms-appx:///Assets/StatusHero-Warning.png",
        _ => "ms-appx:///Assets/StatusHero-Ok.png"
    };

    public void AttachUiDispatcher(Action<Action> dispatch)
    {
        uiDispatch = dispatch ?? (static action => action());
    }

    public Task EnsureInitializedAsync()
    {
        if (initialized)
            return Task.CompletedTask;
        initialized = true;
        return RefreshCoreAsync(forceRefreshRemote: false);
    }

    public Task RefreshAllAsync()
    {
        initialized = true;
        return RefreshCoreAsync(forceRefreshRemote: true);
    }

    private async Task RefreshCoreAsync(bool forceRefreshRemote)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;

        uiDispatch(() => IsRefreshing = true);
        try
        {
            var localTask = RefreshLocalServicesAndProcessesAsync();
            Task backupsTask = forceRefreshRemote ? backupsViewModel.RefreshAllAsync() : backupsViewModel.ActivateAsync();
            Task clustersTask = forceRefreshRemote && clustersViewModel.RefreshScopeCommand.CanExecute(null)
                ? clustersViewModel.RefreshScopeCommand.ExecuteAsync(null)
                : clustersViewModel.ActivateAsync();
            Task sessionsTask = forceRefreshRemote && sessionsViewModel.RefreshScopeCommand.CanExecute(null)
                ? sessionsViewModel.RefreshScopeCommand.ExecuteAsync(null)
                : sessionsViewModel.ActivateAsync();
            Task licensesTask = forceRefreshRemote && licensesViewModel.RefreshScopeCommand.CanExecute(null)
                ? licensesViewModel.RefreshScopeCommand.ExecuteAsync(null)
                : licensesViewModel.ActivateAsync();

            await Task.WhenAll(localTask, backupsTask, clustersTask, sessionsTask, licensesTask);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger.Warning("OverviewPageViewModel", $"Partial refresh issue on Overview: {ex.Message}");
        }
        finally
        {
            uiDispatch(() =>
            {
                IsRefreshing = false;
                var nowText = DateTime.Now.ToString("HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
                HeaderSubtitle = $"Состояние подключённых серверов 1С · обновлено в {nowText}";
                RebuildSnapshotCore();
            });
        }
    }

    private async Task RefreshLocalServicesAndProcessesAsync()
    {
        try
        {
            var servicesTask = serviceInventory.GetServicesAsync();
            var processesTask = processInventory.GetProcessesAsync();
            await Task.WhenAll(servicesTask, processesTask);

            var services = await servicesTask;
            var processes = await processesTask;

            var running = services.Count(static s => string.Equals(s.State, "Running", StringComparison.OrdinalIgnoreCase));
            var totalRam = processes.Sum(static p => Math.Max(0L, p.WorkingSetBytes ?? 0L));
            var ramText = totalRam > 0 ? BackupCommandBuilder.FormatByteSize(totalRam) : null;

            uiDispatch(() =>
            {
                hasLocalServicesLoaded = true;
                localServiceCount = services.Count;
                runningLocalServiceCount = running;
                localProcessCount = processes.Count;
                localProcessRamText = ramText;
                RebuildSnapshotCore();
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger.Warning("OverviewPageViewModel", $"Failed to read local services/processes: {ex.Message}");
            uiDispatch(() =>
            {
                hasLocalServicesLoaded = true;
                RebuildSnapshotCore();
            });
        }
    }

    private void OnDependentDataChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        uiDispatch(RebuildSnapshotCore);
    }

    private void OnDependentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;

        if (e.PropertyName is null or ""
            or nameof(ClustersPageViewModel.ConnectionErrorCount)
            or nameof(ClustersPageViewModel.ConnectionWarningCount)
            or nameof(ClustersPageViewModel.IsBusy)
            or nameof(BackupsPageViewModel.AttentionBasesCount)
            or nameof(BackupsPageViewModel.TotalJobsCount)
            or nameof(BackupsPageViewModel.BackedUp24hCount)
            or nameof(BackupsPageViewModel.TotalArchiveSizeText)
            or nameof(SessionsPageViewModel.BlockedCount)
            or nameof(SessionsPageViewModel.DesignerCount)
            or nameof(SessionsPageViewModel.HibernateCount)
            or nameof(LicensesPageViewModel.AvailableSummary))
        {
            uiDispatch(RebuildSnapshotCore);
        }
    }

    private void RebuildSnapshotCore()
    {
        if (Volatile.Read(ref disposed) != 0)
            return;

        var totalServers = clustersViewModel.Connections.Count;
        var connectedServers = clustersViewModel.Connections.Count(static c => c.IsConnected);
        var serverErrors = clustersViewModel.Connections.Count(static c => !string.IsNullOrWhiteSpace(c.Error));
        var serverWarnings = clustersViewModel.Connections.Count(static c => !string.IsNullOrWhiteSpace(c.Warning));

        var unsyncedJobs = backupsViewModel.JobRows.Count(static j => j.NeedsSchedulerSync);
        var nextScheduled = backupsViewModel.JobRows
            .Where(static j => j.Job.Enabled && j.Job.Schedule.IsScheduled && j.TaskState?.NextRunTime is not null)
            .OrderBy(static j => j.TaskState!.NextRunTime!.Value)
            .Select(static j => j.NextRunText)
            .FirstOrDefault();

        var licSummary = licensesViewModel.AvailableSummary;
        var isLoadingAny = IsRefreshing
            || clustersViewModel.IsBusy
            || infobasesViewModel.IsUpdating
            || sessionsViewModel.IsBusy
            || licensesViewModel.IsBusy;

        var input = new OverviewHealthInput
        {
            TotalServers = totalServers,
            ConnectedServers = connectedServers,
            ServerErrorCount = serverErrors,
            ServerWarningCount = serverWarnings,
            ClusterCount = clustersViewModel.Clusters.Count,
            InfobaseCount = infobasesViewModel.GetAllDiscoveredRows().Count,
            HasLocalServicesLoaded = hasLocalServicesLoaded,
            LocalServiceCount = localServiceCount,
            RunningLocalServiceCount = runningLocalServiceCount,
            BackupJobsCount = backupsViewModel.TotalJobsCount,
            EnabledBackupJobsCount = backupsViewModel.EnabledJobsCount,
            BackedUp24hCount = backupsViewModel.BackedUp24hCount,
            FailedBackupsAttentionCount = backupsViewModel.AttentionBasesCount,
            UnsyncedScheduledJobsCount = unsyncedJobs,
            TotalBackupArchiveSizeText = backupsViewModel.TotalArchiveSizeText,
            NextScheduledBackupText = nextScheduled,
            ActiveSessionCount = sessionsViewModel.Sessions.Count,
            BlockedSessionCount = sessionsViewModel.BlockedCount,
            DesignerSessionCount = sessionsViewModel.DesignerCount,
            HibernateSessionCount = sessionsViewModel.HibernateCount,
            LocalProcessCount = localProcessCount,
            LocalProcessRamText = localProcessRamText,
            HasLicensesLoaded = licensesViewModel.IsLoaded,
            LicenseHasKnownSeats = licSummary.HasKnownSeats,
            LicenseTotalKnownSeats = licSummary.TotalKnownSeats,
            LicenseOccupiedCount = licSummary.OccupiedTotalCount,
            LicenseRemainingKnownSeats = licSummary.RemainingKnownSeats,
            LicensePoolCount = licSummary.PoolCount,
            LicenseSoftCount = licSummary.SoftPoolCount,
            LicenseHaspCount = licSummary.HaspPoolCount,
            LicenseExpiredCount = licSummary.ExpiredCount,
            LicenseExpiringSoonCount = licSummary.ExpiringSoonCount,
            IsLoadingAny = isLoadingAny
        };

        var snapshot = OverviewHealthEvaluator.Evaluate(input);
        HealthLevel = snapshot.Level;
        HeroTitle = snapshot.HeroTitle;
        HeroSubtitle = snapshot.HeroSubtitle;
        PrimaryStatValue = snapshot.PrimaryStatValue;
        PrimaryStatLabel = snapshot.PrimaryStatLabel;
        SecondaryStatValue = snapshot.SecondaryStatValue;
        SecondaryStatLabel = snapshot.SecondaryStatLabel;
        IsEmptyOnboarding = snapshot.IsEmptyOnboarding;
        ServersCard = snapshot.ServersCard;
        BackupsCard = snapshot.BackupsCard;
        SessionsCard = snapshot.SessionsCard;
        LicensesCard = snapshot.LicensesCard;

        ObservableCollectionReconciler.SyncSequence(AttentionItems, snapshot.AttentionItems);
        HasAttentionItems = AttentionItems.Count > 0;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        clustersViewModel.ClustersRebuilt -= OnDependentDataChanged;
        clustersViewModel.PropertyChanged -= OnDependentPropertyChanged;
        infobasesViewModel.InfobasesRebuilt -= OnDependentDataChanged;
        infobasesViewModel.PropertyChanged -= OnDependentPropertyChanged;
        backupsViewModel.RowsRebuilt -= OnDependentDataChanged;
        backupsViewModel.PropertyChanged -= OnDependentPropertyChanged;
        sessionsViewModel.SessionsRebuilt -= OnDependentDataChanged;
        sessionsViewModel.PropertyChanged -= OnDependentPropertyChanged;
        licensesViewModel.AvailableLicensesRebuilt -= OnDependentDataChanged;
        licensesViewModel.LicensesRebuilt -= OnDependentDataChanged;
        licensesViewModel.PropertyChanged -= OnDependentPropertyChanged;
    }
}
