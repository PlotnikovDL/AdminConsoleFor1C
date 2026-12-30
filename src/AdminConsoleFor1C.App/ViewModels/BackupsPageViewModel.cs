using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Collections;
using AdminConsoleFor1C.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class BackupsPageViewModel : ObservableObject, IDisposable
{
    public const string JobsTabTag = "jobs";
    public const string BasesTabTag = "bases";
    public const string HistoryTabTag = "history";
    public const string SettingsTabTag = "settings";

    private readonly InfobasesPageViewModel infobasesViewModel;
    private readonly OneCBackupOrchestrator orchestrator;
    private readonly IBackupHistoryStore historyStore;
    private readonly IBackupJobStore jobStore;
    private readonly IWindowsTaskSchedulerService taskScheduler;
    private readonly IBackupEventLogService eventLogService;
    private readonly IBackupToolLocator toolLocator;
    private readonly IBackupCredentialStore credentialStore;
    private readonly IAppSettingsStore settingsStore;
    private readonly List<BackupHistoryEntry> allHistory = [];
    private readonly List<BackupJobProfile> allJobs = [];
    private readonly Dictionary<string, BackupScheduledTaskState> scheduledTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock watcherSync = new();
    private Action<Action> uiDispatch = static action => action();
    private CancellationTokenSource? activeRunCts;
    private CancellationTokenSource? detailsCts;
    private FileSystemWatcher? historyWatcher;
    private Timer? historyDebounceTimer;
    private bool isActivated;
    private bool restoringSelection;
    private int disposed;

    public BackupsPageViewModel(
        InfobasesPageViewModel infobasesViewModel,
        OneCBackupOrchestrator orchestrator,
        IBackupHistoryStore historyStore,
        IBackupJobStore jobStore,
        IWindowsTaskSchedulerService taskScheduler,
        IBackupEventLogService eventLogService,
        IBackupToolLocator toolLocator,
        IBackupCredentialStore credentialStore,
        IAppSettingsStore settingsStore)
    {
        this.infobasesViewModel = infobasesViewModel ?? throw new ArgumentNullException(nameof(infobasesViewModel));
        this.orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        this.historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));
        this.jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        this.taskScheduler = taskScheduler ?? throw new ArgumentNullException(nameof(taskScheduler));
        this.eventLogService = eventLogService ?? throw new ArgumentNullException(nameof(eventLogService));
        this.toolLocator = toolLocator ?? throw new ArgumentNullException(nameof(toolLocator));
        this.credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));

        this.infobasesViewModel.InfobasesRebuilt += InfobasesViewModel_InfobasesRebuilt;
        this.infobasesViewModel.DetailsUpdated += InfobasesViewModel_DetailsUpdated;
        this.infobasesViewModel.PropertyChanged += InfobasesViewModel_PropertyChanged;

        LoadSettingsIntoProperties(this.settingsStore.Current);
        RefreshEventLogStatus();
        ReloadHistoryFromStore();
        ReloadJobsFromStore();
        UpdateHeaderStatus();
        StartHistoryWatcher();
    }

    private void InfobasesViewModel_InfobasesRebuilt(object? sender, EventArgs e)
    {
        RebuildBaseRows();
        RebuildJobRows();
        UpdateHeaderStatus();
    }

    private void InfobasesViewModel_DetailsUpdated(object? sender, EventArgs e)
    {
        RebuildBaseRows();
        RebuildJobRows();
    }

    public event EventHandler? RowsRebuilding;
    public event EventHandler? RowsRebuilt;

    public InfobasesPageViewModel InfobasesViewModel => infobasesViewModel;
    public OneCBackupOrchestrator Orchestrator => orchestrator;
    public IBackupCredentialStore CredentialStore => credentialStore;
    public IBackupHistoryStore HistoryStore => historyStore;
    public IBackupJobStore JobStore => jobStore;
    public IAppSettingsStore SettingsStore => settingsStore;

    public ObservableCollection<BackupJobRow> JobRows { get; } = [];
    public ObservableCollection<BackupInfobaseRow> InfobaseRows { get; } = [];
    public ObservableCollection<BackupHistoryRow> HistoryRows { get; } = [];
    public ObservableCollection<string> ServerFilterOptions { get; } = ["Все серверы"];
    public ObservableCollection<string> JobServerFilterOptions { get; } = ["Все серверы"];
    public ObservableCollection<BackupStepRow> ActiveRunSteps { get; } = [];
    public ObservableCollection<BackupStepRow> SelectedHistorySteps { get; } = [];
    public ObservableCollection<string> SelectedJobSteps { get; } = [];

    public IReadOnlyList<string> DbmsFilterOptions { get; } = ["Все СУБД", "MS SQL Server", "PostgreSQL", "Прочие"];
    public IReadOnlyList<string> StatusFilterOptions { get; } = ["Любой статус", "Успешно", "С ошибками", "Без копий"];
    public IReadOnlyList<string> JobModeFilterOptions { get; } = ["Все типы", "Только SQL", "Только .dt", "SQL + .dt"];
    public IReadOnlyList<string> JobStatusFilterOptions { get; } = ["Любой статус", "Успешно", "С ошибками", "Запланировано", "На паузе"];
    public IReadOnlyList<string> SchedulerLogonModeOptions { get; } =
    [
        "Вне зависимости от входа в Windows (рекомендуется)",
        "Только когда выполнен вход в Windows (без ввода пароля)"
    ];
    public IReadOnlyList<string> DefaultRetentionKindOptions { get; } =
    [
        "Не удалять автоматически",
        "Хранить N последних копий",
        "Хранить N дней"
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsJobsTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsBasesTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsHistoryTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsTableTabSelected))]
    [NotifyPropertyChangedFor(nameof(ShowServerFilterInBar))]
    [NotifyPropertyChangedFor(nameof(ShowJobsSearchInBar))]
    [NotifyPropertyChangedFor(nameof(ShowFiltersButtonInBar))]
    [NotifyPropertyChangedFor(nameof(ActiveSecondaryFilterCount))]
    [NotifyPropertyChangedFor(nameof(FiltersButtonLabel))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial string SelectedTabTag { get; set; } = JobsTabTag;

    [ObservableProperty] public partial string Status { get; set; } = "SQL-бэкапы (MS SQL / PostgreSQL), выгрузки .dt через ibcmd и Планировщик Windows";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; set; }
    [ObservableProperty] public partial InfoBarSeverity MessageSeverity { get; set; } = InfoBarSeverity.Informational;

    // Jobs tab filters & selection.
    [ObservableProperty] public partial string SelectedJobServerFilter { get; set; } = "Все серверы";
    [ObservableProperty] public partial string SelectedJobModeFilter { get; set; } = "Все типы";
    [ObservableProperty] public partial string SelectedJobStatusFilter { get; set; } = "Любой статус";
    [ObservableProperty] public partial string JobSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedJob))]
    [NotifyPropertyChangedFor(nameof(ShowJobDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    [NotifyPropertyChangedFor(nameof(CanRunSelectedJob))]
    [NotifyPropertyChangedFor(nameof(CanManageSelectedJob))]
    [NotifyPropertyChangedFor(nameof(ToggleJobEnabledLabel))]
    public partial BackupJobRow? SelectedJob { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowJobDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial bool IsJobDetailsPaneOpen { get; set; }

    [ObservableProperty] public partial string SelectedJobCommandPreview { get; set; } = string.Empty;

    // Base tab filters & selection.
    [ObservableProperty] public partial string SelectedServerFilter { get; set; } = "Все серверы";
    [ObservableProperty] public partial string SelectedDbmsFilter { get; set; } = "Все СУБД";
    [ObservableProperty] public partial string SelectedStatusFilter { get; set; } = "Любой статус";
    [ObservableProperty] public partial string BaseSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedBase))]
    [NotifyPropertyChangedFor(nameof(ShowBaseDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    [NotifyPropertyChangedFor(nameof(CanStartBackup))]
    [NotifyPropertyChangedFor(nameof(CanRestoreSelectedBase))]
    public partial BackupInfobaseRow? SelectedBase { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBaseDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial bool IsBaseDetailsPaneOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadedBaseDetails))]
    public partial OneCInfobaseSummaryInfo? SelectedBaseDetails { get; set; }

    [ObservableProperty] public partial string SelectedBaseDetailsHeaderText { get; set; } = "Параметры СУБД (из rac infobase info)";
    [ObservableProperty] public partial bool IsLoadingBaseDetails { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBaseDetailsError))] public partial string? BaseDetailsError { get; set; }

    // History tab filters & selection.
    [ObservableProperty] public partial string HistorySearchText { get; set; } = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHistoryFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsHistoryFilterScheduled))]
    [NotifyPropertyChangedFor(nameof(IsHistoryFilterOk))]
    [NotifyPropertyChangedFor(nameof(IsHistoryFilterError))]
    [NotifyPropertyChangedFor(nameof(IsHistoryFilterVerified))]
    public partial string HistoryFilterMode { get; set; } = "all";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedHistory))]
    [NotifyPropertyChangedFor(nameof(ShowHistoryDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    [NotifyPropertyChangedFor(nameof(CanVerifySelectedHistory))]
    [NotifyPropertyChangedFor(nameof(CanOpenSelectedHistoryFolder))]
    public partial BackupHistoryRow? SelectedHistory { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHistoryDetailsPane))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial bool IsHistoryDetailsPaneOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanVerifySelectedHistory))]
    public partial bool IsVerifying { get; set; }

    // Live active run state.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRunActive))]
    [NotifyPropertyChangedFor(nameof(HasActiveRunBanner))]
    [NotifyPropertyChangedFor(nameof(CanStartBackup))]
    [NotifyPropertyChangedFor(nameof(CanRunSelectedJob))]
    [NotifyPropertyChangedFor(nameof(CanManageSelectedJob))]
    [NotifyPropertyChangedFor(nameof(CanRestoreSelectedBase))]
    [NotifyPropertyChangedFor(nameof(CanCancelActiveRun))]
    [NotifyPropertyChangedFor(nameof(CanDismissActiveRun))]
    public partial bool IsRunActive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRunActive))]
    [NotifyPropertyChangedFor(nameof(HasActiveRunBanner))]
    [NotifyPropertyChangedFor(nameof(CanDismissActiveRun))]
    public partial bool HasRunResultBanner { get; set; }

    [ObservableProperty] public partial string ActiveRunTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ActiveRunStepText { get; set; } = string.Empty;
    [ObservableProperty] public partial int ActiveRunPercent { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActiveRunError))]
    public partial InfoBarSeverity ActiveRunSeverity { get; set; } = InfoBarSeverity.Informational;
    [ObservableProperty] public partial string ActiveRunLog { get; set; } = string.Empty;

    public bool IsActiveRunError => ActiveRunSeverity == InfoBarSeverity.Error;

    // Discovered tools & backup settings.
    [ObservableProperty] public partial BackupToolInventory? DiscoveredTools { get; set; }
    [ObservableProperty] public partial string IbcmdToolsSummary { get; set; } = "Поиск ibcmd.exe…";
    [ObservableProperty] public partial string IbcmdToolsListText { get; set; } = string.Empty;
    [ObservableProperty] public partial string PgToolsStatusText { get; set; } = "Поиск pg_dump.exe…";
    [ObservableProperty] public partial string ToolsKpiText { get; set; } = "-";
    [ObservableProperty] public partial string ToolsKpiSubText { get; set; } = "Поиск утилит…";

    [ObservableProperty] public partial string SettingDefaultRootDirectory { get; set; } = BackupCommandBuilder.DefaultLocalBackupRoot;
    [ObservableProperty] public partial string SettingDefaultSqlDirectory { get; set; } = string.Empty;
    [ObservableProperty] public partial string SettingPgDumpPath { get; set; } = string.Empty;
    [ObservableProperty] public partial bool SettingCopyOnly { get; set; } = true;
    [ObservableProperty] public partial bool SettingCompression { get; set; } = true;
    [ObservableProperty] public partial bool SettingChecksum { get; set; } = true;
    [ObservableProperty] public partial bool SettingVerifyAfter { get; set; } = true;
    [ObservableProperty] public partial bool SettingTrustServerCertificate { get; set; } = true;
    [ObservableProperty] public partial bool SettingUnlockInFinally { get; set; } = true;
    [ObservableProperty] public partial int SettingTimeoutMinutes { get; set; } = AppSettings.DefaultBackupCommandTimeoutMinutes;
    [ObservableProperty] public partial bool SettingEventLogEnabled { get; set; }
    [ObservableProperty] public partial int SettingDefaultSchedulerLogonModeIndex { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingRetentionCountVisible))]
    [NotifyPropertyChangedFor(nameof(IsSettingRetentionDaysVisible))]
    public partial int SettingDefaultRetentionKindIndex { get; set; } = 1;
    [ObservableProperty] public partial int SettingDefaultRetentionCount { get; set; } = BackupRetentionPolicy.DefaultKeepCount;
    [ObservableProperty] public partial int SettingDefaultRetentionDays { get; set; } = BackupRetentionPolicy.DefaultKeepDays;
    [ObservableProperty] public partial bool IsEventLogSourceRegistered { get; set; }
    [ObservableProperty] public partial string EventLogSourceStatusText { get; set; } = "Проверка источника…";

    public bool IsSettingRetentionCountVisible => SettingDefaultRetentionKindIndex == 1;
    public bool IsSettingRetentionDaysVisible => SettingDefaultRetentionKindIndex == 2;

    // Tab labels & calm 2.0 summary metrics.
    public string JobsTabText => $"Задания ({allJobs.Count})";
    public string BasesTabText => $"Базы ({InfobaseRows.Count})";
    public string HistoryTabText => $"Журнал ({allHistory.Count})";
    public string SettingsTabText => "Настройки";

    public bool IsJobsTabSelected => string.Equals(SelectedTabTag, JobsTabTag, StringComparison.Ordinal);
    public bool IsBasesTabSelected => string.Equals(SelectedTabTag, BasesTabTag, StringComparison.Ordinal);
    public bool IsHistoryTabSelected => string.Equals(SelectedTabTag, HistoryTabTag, StringComparison.Ordinal);
    public bool IsSettingsTabSelected => string.Equals(SelectedTabTag, SettingsTabTag, StringComparison.Ordinal);
    public bool IsTableTabSelected => !IsSettingsTabSelected;
    public bool ShowJobsSearchInBar => IsJobsTabSelected && HasAnyJobs;
    public bool ShowServerFilterInBar => ShowJobsSearchInBar || IsBasesTabSelected;
    public bool ShowFiltersButtonInBar => ShowJobsSearchInBar || IsBasesTabSelected || IsHistoryTabSelected;

    public int ActiveSecondaryFilterCount => IsJobsTabSelected
        ? (!string.Equals(SelectedJobModeFilter, "Все типы", StringComparison.Ordinal) ? 1 : 0)
            + (!string.Equals(SelectedJobStatusFilter, "Любой статус", StringComparison.Ordinal) ? 1 : 0)
        : IsBasesTabSelected
            ? (!string.Equals(SelectedDbmsFilter, "Все СУБД", StringComparison.Ordinal) ? 1 : 0)
                + (!string.Equals(SelectedStatusFilter, "Любой статус", StringComparison.Ordinal) ? 1 : 0)
            : IsHistoryTabSelected && !string.Equals(HistoryFilterMode, "all", StringComparison.Ordinal)
                ? 1
                : 0;

    public string FiltersButtonLabel => ActiveSecondaryFilterCount > 0
        ? $"Фильтры ({ActiveSecondaryFilterCount})"
        : "Фильтры";

    public bool HasAttentionBases => AttentionBasesCount > 0;
    public string AttentionPillText => AttentionBasesCount == 1
        ? "1 требует внимания"
        : $"{AttentionBasesCount} требуют внимания";

    public string InlineMetricsSummaryText => allJobs.Count > 0
        ? $"{OverviewHealthEvaluator.FormatCount(allJobs.Count, "задание", "задания", "заданий")} по расписанию · копий за 24 ч: {BackedUp24hCount} · в архиве: {TotalArchiveSizeText}"
        : $"Баз: {TotalBasesCount} · копий за 24 ч: {BackedUp24hCount} · в архиве: {TotalArchiveSizeText}";

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public bool HasAnyJobs => allJobs.Count > 0;
    public bool HasNoJobsAtAll => allJobs.Count == 0;
    public bool HasFilteredEmptyJobs => allJobs.Count > 0 && JobRows.Count == 0;
    public bool HasSelectedJob => SelectedJob is not null;
    public bool ShowJobDetailsPane => IsJobDetailsPaneOpen && SelectedJob is not null;
    public bool HasSelectedBase => SelectedBase is not null;
    public bool ShowBaseDetailsPane => IsBaseDetailsPaneOpen && SelectedBase is not null;
    public bool HasLoadedBaseDetails => SelectedBaseDetails is not null;
    public bool HasBaseDetailsError => !string.IsNullOrWhiteSpace(BaseDetailsError);
    public bool HasSelectedHistory => SelectedHistory is not null;
    public bool ShowHistoryDetailsPane => IsHistoryDetailsPaneOpen && SelectedHistory is not null;
    public bool CanToggleDetailsPane =>
        (IsJobsTabSelected && HasSelectedJob)
        || (IsBasesTabSelected && HasSelectedBase)
        || (IsHistoryTabSelected && HasSelectedHistory);

    public bool IsActiveDetailsPaneOpen
    {
        get => IsJobsTabSelected
            ? ShowJobDetailsPane
            : IsBasesTabSelected
                ? ShowBaseDetailsPane
                : IsHistoryTabSelected && ShowHistoryDetailsPane;
        set
        {
            if (IsJobsTabSelected)
                IsJobDetailsPaneOpen = value && SelectedJob is not null;
            else if (IsBasesTabSelected)
                IsBaseDetailsPaneOpen = value && SelectedBase is not null;
            else if (IsHistoryTabSelected)
                IsHistoryDetailsPaneOpen = value && SelectedHistory is not null;
        }
    }

    public bool IsNotRunActive => !IsRunActive;
    public bool CanStartBackup => !IsRunActive && SelectedBase is not null;
    public bool CanRunSelectedJob => !IsRunActive && SelectedJob is not null;
    public bool CanManageSelectedJob => !IsRunActive && SelectedJob is not null;
    public string ToggleJobEnabledLabel => SelectedJob?.Job.Enabled == true ? "Пауза" : "Включить";
    public bool CanRestoreSelectedBase => !IsRunActive && infobasesViewModel.GetAllDiscoveredRows().Count > 0;
    public bool CanVerifySelectedHistory => !IsVerifying && !IsRunActive && SelectedHistory is { CanVerifyPrimaryArtifact: true };
    public bool CanOpenSelectedHistoryFolder => SelectedHistory is { HasPrimaryArtifact: true };
    public bool HasActiveRunBanner => IsRunActive || HasRunResultBanner;
    public bool CanCancelActiveRun => IsRunActive && activeRunCts is { IsCancellationRequested: false };
    public bool CanDismissActiveRun => !IsRunActive && HasRunResultBanner;
    public bool IsUpdating => infobasesViewModel.IsUpdating;

    public bool IsHistoryFilterAll => HistoryFilterMode == "all";
    public bool IsHistoryFilterScheduled => HistoryFilterMode == "scheduled";
    public bool IsHistoryFilterOk => HistoryFilterMode == "ok";
    public bool IsHistoryFilterError => HistoryFilterMode == "error";
    public bool IsHistoryFilterVerified => HistoryFilterMode == "verified";

    public int TotalJobsCount => allJobs.Count;
    public int EnabledJobsCount => allJobs.Count(static j => j.Enabled);
    public string EnabledJobsSubText => $"активных: {EnabledJobsCount}";
    public int ScheduledTasksCount => allJobs.Count(j =>
        j.Schedule.IsScheduled
        && scheduledTasks.TryGetValue(j.EffectiveTaskName, out var st)
        && st.Exists);

    public int TotalBasesCount => infobasesViewModel.GetAllDiscoveredRows().Count;
    public int BackedUp24hCount
    {
        get
        {
            var threshold = DateTimeOffset.UtcNow.AddHours(-24);
            return allHistory
                .Where(e => e.Status == BackupRunStatus.Succeeded && e.FinishedAtUtc >= threshold && e.Trigger != "Восстановление")
                .Select(static e => e.InfobaseKey)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        }
    }

    public int AttentionBasesCount
    {
        get
        {
            var latestByScope = allHistory
                .Where(static e => e.Trigger != "Восстановление")
                .GroupBy(static e => e.JobId is { } jid && jid != Guid.Empty ? $"job:{jid:N}" : $"ib:{e.InfobaseKey}", StringComparer.OrdinalIgnoreCase)
                .Select(static g => g.First());
            return latestByScope.Count(static e => e.Status == BackupRunStatus.Failed);
        }
    }

    public int VerifiedHistoryCount => allHistory.Count(static e => e.IsVerified);
    public TableCellTone BackedUp24hTone => BackedUp24hCount > 0 ? TableCellTone.Success : TableCellTone.Default;
    public TableCellTone AttentionBasesTone => AttentionBasesCount > 0 ? TableCellTone.Critical : TableCellTone.Default;
    public string TotalArchiveSizeText => BackupCommandBuilder.FormatByteSize(
        allHistory.Where(static e => e.Status == BackupRunStatus.Succeeded && e.Trigger != "Восстановление")
            .Sum(static e => e.TotalSizeBytes));

    public string HistoryAllLabel => $"Все ({allHistory.Count})";
    public string HistoryScheduledLabel => $"По расписанию ({allHistory.Count(static e => string.Equals(e.Trigger, "Расписание", StringComparison.OrdinalIgnoreCase))})";
    public string HistoryOkLabel => $"Успешно ({allHistory.Count(static e => e.Status == BackupRunStatus.Succeeded)})";
    public string HistoryErrorLabel => $"С ошибками ({allHistory.Count(static e => e.Status == BackupRunStatus.Failed)})";
    public string HistoryVerifiedLabel => $"Проверенные ({allHistory.Count(static e => e.IsVerified)})";

    public string BasesEmptyStateText => infobasesViewModel.Connections.Count == 0
        ? "Добавьте сервер 1С в разделе «Информационные базы» или «Службы», чтобы выполнять резервное копирование."
        : TotalBasesCount == 0
            ? "Нажмите «Обновить», чтобы загрузить список информационных баз подключённых серверов."
            : "По выбранным фильтрам информационные базы не найдены.";

    public string HistoryEmptyStateText => allHistory.Count == 0
        ? "Журнал резервного копирования пока пуст. Запустите задание на вкладке «Задания» или разовую копию на вкладке «Базы»."
        : "Записи журнала по выбранным фильтрам не найдены.";

    public string FooterSummaryText => IsJobsTabSelected
        ? $"Показано заданий: {JobRows.Count} из {allJobs.Count} · расписание выполняется автоматически в фоне"
        : IsBasesTabSelected
            ? $"Показано баз: {InfobaseRows.Count} из {TotalBasesCount}"
            : IsHistoryTabSelected
                ? $"Записей в журнале: {HistoryRows.Count}"
                : "Параметры резервного копирования по умолчанию";

    public BackupScheduledTaskState? TryGetScheduledTaskState(string? taskName)
        => !string.IsNullOrWhiteSpace(taskName) && scheduledTasks.TryGetValue(taskName, out var state)
            ? state
            : null;

    public void AttachUiDispatcher(Action<Action> dispatch)
    {
        uiDispatch = dispatch ?? (static action => action());
    }

    public async Task ActivateAsync()
    {
        ReloadHistoryFromStore();
        ReloadJobsFromStore();
        LoadSettingsIntoProperties(settingsStore.Current);
        RefreshEventLogStatus();
        if (!isActivated)
        {
            isActivated = true;
            _ = RediscoverToolsAsync();
        }
        await Task.WhenAll(infobasesViewModel.ActivateAsync(), RefreshScheduledTasksAsync());
        RebuildBaseRows();
        RebuildJobRows();
    }

    public async Task RefreshAllAsync()
    {
        ReloadHistoryFromStore();
        ReloadJobsFromStore();
        RefreshEventLogStatus();
        await Task.WhenAll(infobasesViewModel.RefreshAsync(), RediscoverToolsAsync(), RefreshScheduledTasksAsync());
        RebuildBaseRows();
        RebuildJobRows();
    }

    public async Task RefreshScheduledTasksAsync()
    {
        try
        {
            var map = await taskScheduler.QueryManagedTasksAsync();
            uiDispatch(() =>
            {
                scheduledTasks.Clear();
                foreach (var (key, value) in map)
                    scheduledTasks[key] = value;
                RebuildJobRows();
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            uiDispatch(() => ShowMessage($"Не удалось опросить Планировщик заданий Windows: {ex.Message}", InfoBarSeverity.Warning));
        }
    }

    public async Task RediscoverToolsAsync()
    {
        try
        {
            var tools = await toolLocator.DiscoverAsync(
                preferredPlatformDirectory: null,
                targetPlatformVersion: null,
                configuredPgDumpPath: settingsStore.Current.PgDumpExecutablePath);
            uiDispatch(() => ApplyDiscoveredTools(tools));
        }
        catch (Exception ex)
        {
            uiDispatch(() =>
            {
                IbcmdToolsSummary = $"Ошибка поиска утилит: {ex.Message}";
                ToolsKpiText = "Ошибка";
            });
        }
    }

    private void ApplyDiscoveredTools(BackupToolInventory tools)
    {
        DiscoveredTools = tools;
        if (tools.IbcmdTools.Count == 0)
        {
            IbcmdToolsSummary = "Не найдены (добавьте каталог 1cv8 в разделе «Настройки»)";
            IbcmdToolsListText = "Утилита ibcmd.exe не обнаружена в стандартных каталогах 1cv8.";
        }
        else
        {
            var versions = string.Join(", ", tools.IbcmdTools.Select(static t => t.VersionText).Distinct());
            IbcmdToolsSummary = $"Найдено версий: {tools.IbcmdTools.Count} ({versions})";
            IbcmdToolsListText = string.Join(Environment.NewLine, tools.IbcmdTools.Select(static t => $"{t.VersionText} - {t.FilePath}"));
        }

        if (!string.IsNullOrWhiteSpace(tools.PgDumpPath))
        {
            var ver = string.IsNullOrWhiteSpace(tools.PgVersion) ? string.Empty : $" ({tools.PgVersion})";
            var restoreNote = !string.IsNullOrWhiteSpace(tools.PgRestorePath) ? " · pg_restore найден" : " · pg_restore не найден";
            PgToolsStatusText = $"Найдена: {tools.PgDumpPath}{ver}{restoreNote}";
        }
        else
        {
            PgToolsStatusText = "Не найдена (установите утилиты PostgreSQL или укажите путь к pg_dump.exe вручную)";
        }

        ToolsKpiText = $"{tools.IbcmdTools.Count} / {(string.IsNullOrWhiteSpace(tools.PgDumpPath) ? "нет" : "OK")}";
        ToolsKpiSubText = $"ibcmd: {tools.IbcmdTools.Count} · pg_dump: {(string.IsNullOrWhiteSpace(tools.PgDumpPath) ? "не найден" : "найден")}";
    }

    public ServerInfobaseRow? SelectBaseByScope(BackupNavigationRequest request)
    {
        if (request.OpenHistory)
            SelectedTabTag = HistoryTabTag;
        else if (request.OpenNewJobDialog || request.OpenJobs)
            SelectedTabTag = JobsTabTag;
        else
            SelectedTabTag = BasesTabTag;

        if (!string.IsNullOrWhiteSpace(request.InfobaseUuid))
        {
            var match = InfobaseRows.FirstOrDefault(r =>
                (request.ServerId is null || r.Row.Profile.Id == request.ServerId)
                && (string.IsNullOrWhiteSpace(request.ClusterUuid) || ServerScopeFilterViewModel.UuidEquals(r.Row.Cluster.Uuid, request.ClusterUuid))
                && ServerScopeFilterViewModel.UuidEquals(r.Row.Infobase.Uuid, request.InfobaseUuid));
            if (match is not null)
            {
                SelectedBase = match;
                return match.Row;
            }
        }

        return null;
    }

    public void ShowMessage(string text, InfoBarSeverity severity)
    {
        MessageSeverity = severity;
        Message = text;
    }

    public async Task SaveJobAsync(
        BackupJobProfile job,
        string? dbPasswordToSave,
        bool saveDbPassword,
        string? ibAdminPasswordToSave,
        bool saveIbAdminPassword,
        string? windowsTaskPassword,
        string? previousTaskName,
        bool skipTaskRegistrationIfUnchanged = false)
    {
        ArgumentNullException.ThrowIfNull(job);
        var normalized = job.Normalize();

        if (saveDbPassword && !normalized.UseWindowsAuthentication && !string.IsNullOrEmpty(dbPasswordToSave) && !string.IsNullOrWhiteSpace(normalized.EffectiveDbUser))
        {
            var dbms = normalized.Target.DbmsKind != BackupDbmsKind.Unknown
                ? normalized.Target.DbmsKind
                : BackupCommandBuilder.ParseDbmsKind(normalized.Target.Dbms);
            var key = BackupCommandBuilder.BuildDatabaseCredentialKey(dbms, normalized.Target.DbServer, normalized.Target.DbName, normalized.EffectiveDbUser);
            credentialStore.SavePassword(key, dbPasswordToSave);
        }

        if (saveIbAdminPassword && !string.IsNullOrWhiteSpace(normalized.InfobaseAdminUserName) && !string.IsNullOrEmpty(ibAdminPasswordToSave))
        {
            var ibKey = BackupCommandBuilder.BuildInfobaseAdminCredentialKey(
                normalized.Target.ServerConnectionId,
                normalized.Target.ClusterUuid,
                normalized.Target.InfobaseUuid,
                normalized.InfobaseAdminUserName);
            credentialStore.SavePassword(ibKey, ibAdminPasswordToSave);
        }

        jobStore.Save(normalized);
        ReloadJobsFromStore();

        string? schedulerWarning = null;
        var keptExistingSchedule = false;
        try
        {
            if (!string.IsNullOrWhiteSpace(previousTaskName)
                && !string.Equals(previousTaskName, normalized.EffectiveTaskName, StringComparison.OrdinalIgnoreCase)
                && BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(previousTaskName))
            {
                await taskScheduler.DeleteTaskAsync(previousTaskName);
            }

            if (normalized.Schedule.IsScheduled)
            {
                if (skipTaskRegistrationIfUnchanged
                    && normalized.Schedule.LogonMode == BackupSchedulerLogonMode.StoredPassword
                    && string.IsNullOrEmpty(windowsTaskPassword))
                {
                    var liveState = await taskScheduler.GetTaskStateAsync(normalized.EffectiveTaskName);
                    if (liveState.Exists)
                    {
                        if (liveState.Enabled != normalized.Enabled)
                            await taskScheduler.SetTaskEnabledAsync(normalized.EffectiveTaskName, normalized.Enabled);
                        keptExistingSchedule = true;
                    }
                    else
                    {
                        schedulerWarning = "Задача не найдена в Планировщике Windows. Откройте подробности задания, нажмите «Синхронизировать с Планировщиком» и введите пароль Windows.";
                    }
                }
                else
                {
                    var exePath = ElevatedWorkerPaths.ResolveWorkerPath();
                    var userId = ResolveCurrentWindowsUser();
                    var xml = BackupTaskSchedulerXmlBuilder.BuildTaskXml(
                        normalized,
                        exePath,
                        userId,
                        settingsStore.Current.BackupCommandTimeoutMinutes);

                    var reg = new BackupTaskRegistrationRequest
                    {
                        TaskName = normalized.EffectiveTaskName,
                        TaskXml = xml,
                        UserId = userId,
                        LogonMode = normalized.Schedule.LogonMode
                    };
                    await taskScheduler.RegisterOrUpdateTaskAsync(reg, windowsTaskPassword);
                }
            }
            else if (BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(normalized.EffectiveTaskName))
            {
                await taskScheduler.DeleteTaskAsync(normalized.EffectiveTaskName);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            schedulerWarning = ex.Message;
        }

        await RefreshScheduledTasksAsync();
        uiDispatch(() =>
        {
            SelectedTabTag = JobsTabTag;
            SelectedJob = JobRows.FirstOrDefault(r => r.Job.Id == normalized.Id);
            if (!string.IsNullOrWhiteSpace(schedulerWarning))
            {
                ShowMessage($"Профиль задания «{normalized.Name}» сохранён, но не удалось обновить Планировщик Windows: {schedulerWarning}", InfoBarSeverity.Warning);
            }
            else if (keptExistingSchedule)
            {
                ShowMessage($"Параметры задания «{normalized.Name}» сохранены (расписание в Планировщике Windows не изменялось).", InfoBarSeverity.Success);
            }
            else if (normalized.Schedule.IsScheduled)
            {
                ShowMessage($"Задание «{normalized.Name}» сохранено и зарегистрировано в Планировщике Windows ({normalized.EffectiveTaskName}).", InfoBarSeverity.Success);
            }
            else
            {
                ShowMessage($"Ручное задание «{normalized.Name}» сохранено.", InfoBarSeverity.Success);
            }
        });
    }

    public async Task ToggleSelectedJobEnabledAsync()
    {
        if (SelectedJob is not { } row) return;
        var updated = row.Job with { Enabled = !row.Job.Enabled, UpdatedAtUtc = DateTimeOffset.UtcNow };
        jobStore.Save(updated);
        ReloadJobsFromStore();

        if (updated.Schedule.IsScheduled)
        {
            try
            {
                if (scheduledTasks.TryGetValue(updated.EffectiveTaskName, out var st) && st.Exists)
                {
                    await taskScheduler.SetTaskEnabledAsync(updated.EffectiveTaskName, updated.Enabled);
                }
                else if (updated.Schedule.LogonMode == BackupSchedulerLogonMode.InteractiveToken)
                {
                    var exePath = ElevatedWorkerPaths.ResolveWorkerPath();
                    var userId = ResolveCurrentWindowsUser();
                    var xml = BackupTaskSchedulerXmlBuilder.BuildTaskXml(updated, exePath, userId, settingsStore.Current.BackupCommandTimeoutMinutes);
                    await taskScheduler.RegisterOrUpdateTaskAsync(new BackupTaskRegistrationRequest
                    {
                        TaskName = updated.EffectiveTaskName,
                        TaskXml = xml,
                        UserId = userId,
                        LogonMode = updated.Schedule.LogonMode
                    });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShowMessage($"Статус задания обновлён в профиле, но Планировщик Windows вернул ошибку: {ex.Message}", InfoBarSeverity.Warning);
            }
        }

        await RefreshScheduledTasksAsync();
        uiDispatch(() =>
        {
            SelectedJob = JobRows.FirstOrDefault(r => r.Job.Id == updated.Id);
            ShowMessage(
                updated.Enabled ? $"Задание «{updated.Name}» включено." : $"Задание «{updated.Name}» поставлено на паузу.",
                InfoBarSeverity.Informational);
        });
    }

    public async Task SyncSelectedJobWithTaskSchedulerAsync(string? windowsPassword = null)
    {
        if (SelectedJob is not { } row || !row.Job.Schedule.IsScheduled) return;
        var job = row.Job;
        try
        {
            var exePath = ElevatedWorkerPaths.ResolveWorkerPath();
            var userId = ResolveCurrentWindowsUser();
            var xml = BackupTaskSchedulerXmlBuilder.BuildTaskXml(job, exePath, userId, settingsStore.Current.BackupCommandTimeoutMinutes);
            await taskScheduler.RegisterOrUpdateTaskAsync(new BackupTaskRegistrationRequest
            {
                TaskName = job.EffectiveTaskName,
                TaskXml = xml,
                UserId = userId,
                LogonMode = job.Schedule.LogonMode
            }, windowsPassword);
            await RefreshScheduledTasksAsync();
            ShowMessage($"Задача «{job.EffectiveTaskName}» синхронизирована с Планировщиком Windows.", InfoBarSeverity.Success);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowMessage($"Не удалось синхронизировать задачу с Планировщиком Windows: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    public async Task DeleteSelectedJobAsync()
    {
        if (SelectedJob is not { } row) return;
        var job = row.Job;
        string? schedulerWarning = null;
        if (BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(job.EffectiveTaskName))
        {
            try
            {
                await taskScheduler.DeleteTaskAsync(job.EffectiveTaskName);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                schedulerWarning = ex.Message;
            }
        }

        jobStore.Delete(job.Id);
        ReloadJobsFromStore();
        await RefreshScheduledTasksAsync();
        uiDispatch(() =>
        {
            if (string.IsNullOrWhiteSpace(schedulerWarning))
                ShowMessage($"Задание «{job.Name}» удалено (созданные ранее копии на диске сохранены).", InfoBarSeverity.Informational);
            else
                ShowMessage($"Задание «{job.Name}» удалено из профиля, но задача Планировщика не удалена: {schedulerWarning}", InfoBarSeverity.Warning);
        });
    }

    public BackupExecutionRequest BuildExecutionRequestForJob(BackupJobProfile job, string trigger = "Вручную")
    {
        var liveRow = FindLiveRowForJob(job);
        var profile = liveRow?.Profile ?? job.Target.ToFallbackProfile();
        var cluster = liveRow?.Cluster ?? job.Target.ToFallbackCluster();
        var infobase = liveRow?.KnownDetails is { HasDetailedInfo: true } liveDetails
            ? liveDetails
            : job.Target.ToFallbackInfobase();

        var dbms = BackupCommandBuilder.ParseDbmsKind(infobase.Dbms);
        if (dbms == BackupDbmsKind.Unknown)
            dbms = job.Target.DbmsKind;

        string? dbPwd = null;
        if (!job.UseWindowsAuthentication && !string.IsNullOrWhiteSpace(job.EffectiveDbUser))
        {
            var dbKey = BackupCommandBuilder.BuildDatabaseCredentialKey(dbms, infobase.DbServer, infobase.DbName, job.EffectiveDbUser);
            dbPwd = credentialStore.GetPassword(dbKey);
        }

        OneCInfobaseCredentials? ibCreds = null;
        if (!string.IsNullOrWhiteSpace(job.InfobaseAdminUserName))
        {
            var ibKey = BackupCommandBuilder.BuildInfobaseAdminCredentialKey(profile.Id, cluster.Uuid, infobase.Uuid, job.InfobaseAdminUserName);
            var ibPwd = credentialStore.GetPassword(ibKey);
            if (string.IsNullOrEmpty(ibPwd) && liveRow is not null)
                ibPwd = infobasesViewModel.GetEffectiveCredentials(liveRow)?.Password;
            ibCreds = new OneCInfobaseCredentials(job.InfobaseAdminUserName, ibPwd);
        }

        var settings = settingsStore.Current;
        return OneCBackupOrchestrator.BuildJobExecutionRequest(
            job,
            profile,
            cluster,
            infobase,
            trigger,
            dbPwd,
            infobasesViewModel.Registry.GetPassword(profile.Id),
            ibCreds,
            settings.PgDumpExecutablePath,
            settings.BackupCommandTimeoutMinutes);
    }

    public Task<BackupHistoryEntry> RunSelectedJobNowAsync()
    {
        if (SelectedJob is not { } row)
            throw new InvalidOperationException("Выберите задание резервного копирования.");
        var req = BuildExecutionRequestForJob(row.Job, "Вручную");
        return RunBackupAsync(req);
    }

    public async Task<BackupPreflightResult> RunPreflightForSelectedJobAsync()
    {
        if (SelectedJob is not { } row)
            throw new InvalidOperationException("Выберите задание резервного копирования.");
        var req = BuildExecutionRequestForJob(row.Job, "Проверка");
        return await Task.Run(() => orchestrator.RunPreflightAsync(req));
    }

    public async Task<BackupHistoryEntry> RunBackupAsync(BackupExecutionRequest request)
    {
        if (IsRunActive)
            throw new InvalidOperationException("Другая операция резервного копирования уже выполняется.");

        activeRunCts?.Dispose();
        activeRunCts = new CancellationTokenSource();
        var ct = activeRunCts.Token;

        var titleTarget = string.IsNullOrWhiteSpace(request.JobName) ? request.Infobase.NameText : request.JobName;
        uiDispatch(() =>
        {
            IsRunActive = true;
            HasRunResultBanner = false;
            ActiveRunTitle = $"Резервная копия: {titleTarget}";
            ActiveRunStepText = "Подготовка…";
            ActiveRunPercent = 2;
            ActiveRunSeverity = InfoBarSeverity.Informational;
            ActiveRunLog = string.Empty;
            ActiveRunSteps.Clear();
            CancelActiveRunCommand.NotifyCanExecuteChanged();
        });

        var progress = new Progress<BackupProgressUpdate>(update => uiDispatch(() => ApplyProgressUpdate(update)));
        BackupHistoryEntry entry;
        try
        {
            entry = await Task.Run(() => orchestrator.ExecuteBackupAsync(request, progress, ct), CancellationToken.None);
        }
        finally
        {
            uiDispatch(() =>
            {
                IsRunActive = false;
                HasRunResultBanner = true;
                CancelActiveRunCommand.NotifyCanExecuteChanged();
            });
        }

        uiDispatch(() =>
        {
            ActiveRunPercent = 100;
            ActiveRunLog = entry.LogText;
            ActiveRunSteps.Clear();
            foreach (var s in entry.Steps) ActiveRunSteps.Add(new BackupStepRow(s));

            switch (entry.Status)
            {
                case BackupRunStatus.Succeeded:
                    ActiveRunTitle = $"Готово: {titleTarget}";
                    ActiveRunStepText = entry.TotalSizeBytes > 0
                        ? $"{entry.StatusSummary} · {BackupCommandBuilder.FormatByteSize(entry.TotalSizeBytes)}"
                        : entry.StatusSummary;
                    ActiveRunSeverity = InfoBarSeverity.Success;
                    break;
                case BackupRunStatus.Cancelled:
                    ActiveRunTitle = $"Отменено: {titleTarget}";
                    ActiveRunStepText = entry.StatusSummary;
                    ActiveRunSeverity = InfoBarSeverity.Warning;
                    break;
                default:
                    ActiveRunTitle = $"Ошибка: {titleTarget}";
                    ActiveRunStepText = entry.StatusSummary;
                    ActiveRunSeverity = InfoBarSeverity.Error;
                    break;
            }

            ReloadHistoryFromStore();
            RebuildBaseRows();
            RebuildJobRows();
        });

        return entry;
    }

    public async Task<BackupHistoryEntry> RunRestoreAsync(BackupRestoreRequest request)
    {
        if (IsRunActive)
            throw new InvalidOperationException("Другая операция уже выполняется.");

        activeRunCts?.Dispose();
        activeRunCts = new CancellationTokenSource();
        var ct = activeRunCts.Token;

        uiDispatch(() =>
        {
            IsRunActive = true;
            HasRunResultBanner = false;
            ActiveRunTitle = $"Восстановление: {request.TargetInfobase.NameText}";
            ActiveRunStepText = "Подготовка…";
            ActiveRunPercent = 2;
            ActiveRunSeverity = InfoBarSeverity.Informational;
            ActiveRunLog = string.Empty;
            ActiveRunSteps.Clear();
            CancelActiveRunCommand.NotifyCanExecuteChanged();
        });

        var progress = new Progress<BackupProgressUpdate>(update => uiDispatch(() => ApplyProgressUpdate(update)));
        BackupHistoryEntry entry;
        try
        {
            entry = await Task.Run(() => orchestrator.ExecuteRestoreAsync(request, progress, ct), CancellationToken.None);
        }
        finally
        {
            uiDispatch(() =>
            {
                IsRunActive = false;
                HasRunResultBanner = true;
                CancelActiveRunCommand.NotifyCanExecuteChanged();
            });
        }

        uiDispatch(() =>
        {
            ActiveRunPercent = 100;
            ActiveRunLog = entry.LogText;
            ActiveRunSteps.Clear();
            foreach (var s in entry.Steps) ActiveRunSteps.Add(new BackupStepRow(s));

            ActiveRunTitle = entry.Status == BackupRunStatus.Succeeded
                ? $"Восстановлено: {entry.InfobaseName}"
                : entry.Status == BackupRunStatus.Cancelled
                    ? $"Восстановление отменено: {entry.InfobaseName}"
                    : $"Ошибка восстановления: {entry.InfobaseName}";
            ActiveRunStepText = entry.StatusSummary;
            ActiveRunSeverity = entry.Status == BackupRunStatus.Succeeded
                ? InfoBarSeverity.Success
                : entry.Status == BackupRunStatus.Cancelled ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

            ReloadHistoryFromStore();
            RebuildBaseRows();
            RebuildJobRows();
        });

        return entry;
    }

    public async Task<BackupVerificationResult?> VerifySelectedHistoryAsync(BackupDatabaseAuth? msSqlAuth = null)
    {
        if (SelectedHistory is not { CanVerifyPrimaryArtifact: true } row || IsVerifying || IsRunActive)
            return null;

        IsVerifying = true;
        try
        {
            var request = new BackupVerificationRequest
            {
                HistoryEntry = row.Entry,
                ArtifactPath = row.PrimaryArtifactPath,
                DbAuth = msSqlAuth,
                PreferredPgRestorePath = settingsStore.Current.PgDumpExecutablePath,
                CommandTimeoutSeconds = settingsStore.Current.BackupCommandTimeoutMinutes * 60
            };
            var result = await Task.Run(() => orchestrator.VerifyArtifactAsync(request));
            ReloadHistoryFromStore();
            RebuildBaseRows();
            RebuildJobRows();
            SelectedHistory = HistoryRows.FirstOrDefault(h => h.Entry.Id == row.Entry.Id);
            ShowMessage(result.Summary, result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            return result;
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка проверки копии: {ex.Message}", InfoBarSeverity.Error);
            return null;
        }
        finally
        {
            IsVerifying = false;
        }
    }

    public void DeleteSelectedHistoryEntry()
    {
        if (SelectedHistory is not { } row) return;
        historyStore.Delete(row.Entry.Id);
        ReloadHistoryFromStore();
        RebuildBaseRows();
        RebuildJobRows();
        ShowMessage($"Запись журнала для «{row.InfobaseName}» удалена (файлы на диске не затронуты).", InfoBarSeverity.Informational);
    }

    public void SaveBackupSettings()
    {
        var logonMode = SettingDefaultSchedulerLogonModeIndex == 1
            ? BackupSchedulerLogonMode.InteractiveToken
            : BackupSchedulerLogonMode.StoredPassword;
        var retKind = SettingDefaultRetentionKindIndex switch
        {
            1 => BackupRetentionKind.KeepLastCount,
            2 => BackupRetentionKind.KeepDays,
            _ => BackupRetentionKind.None
        };

        var updated = settingsStore.Update(s => s with
        {
            BackupDefaultRootDirectory = AppSettings.NormalizeOptionalPath(SettingDefaultRootDirectory),
            BackupDefaultSqlDirectory = AppSettings.NormalizeOptionalPath(SettingDefaultSqlDirectory),
            PgDumpExecutablePath = AppSettings.NormalizeOptionalPath(SettingPgDumpPath),
            BackupDefaultCopyOnly = SettingCopyOnly,
            BackupDefaultCompression = SettingCompression,
            BackupDefaultChecksum = SettingChecksum,
            BackupDefaultVerifyAfter = SettingVerifyAfter,
            BackupDefaultTrustServerCertificate = SettingTrustServerCertificate,
            BackupDefaultUnlockInFinally = SettingUnlockInFinally,
            BackupCommandTimeoutMinutes = SettingTimeoutMinutes,
            BackupEventLogEnabled = SettingEventLogEnabled,
            BackupDefaultSchedulerLogonMode = logonMode,
            BackupDefaultRetentionKind = retKind,
            BackupDefaultRetentionCount = SettingDefaultRetentionCount,
            BackupDefaultRetentionDays = SettingDefaultRetentionDays
        });
        LoadSettingsIntoProperties(updated);
        _ = RediscoverToolsAsync();
        ShowMessage("Настройки резервного копирования сохранены.", InfoBarSeverity.Success);
    }

    public void RefreshEventLogStatus()
    {
        IsEventLogSourceRegistered = eventLogService.IsSourceRegistered();
        EventLogSourceStatusText = IsEventLogSourceRegistered
            ? $"Источник «{BackupEventLogFormatter.EventSourceName}» зарегистрирован в журнале Application (Event ID 101-120)."
            : "Источник «AdminConsoleFor1C» ещё не зарегистрирован - при записи используется общий источник Application (можно зарегистрировать одной кнопкой).";
    }

    public async Task RegisterEventLogSourceAsync()
    {
        try
        {
            await eventLogService.EnsureSourceRegisteredAsync();
            RefreshEventLogStatus();
            ShowMessage($"Источник «{BackupEventLogFormatter.EventSourceName}» зарегистрирован в Журнале событий Windows (Application).", InfoBarSeverity.Success);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowMessage($"Не удалось зарегистрировать источник Журнала событий: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    public void WriteTestEventLogEntry()
    {
        var result = eventLogService.WriteTestEntry();
        RefreshEventLogStatus();
        if (result.Written)
        {
            var suffix = string.IsNullOrWhiteSpace(result.Warning) ? string.Empty : $" {result.Warning}";
            ShowMessage($"Тестовая запись отправлена в Журнал событий Windows (Application, источник {result.UsedSource}, Event ID {result.EventId}).{suffix}", InfoBarSeverity.Success);
        }
        else
        {
            ShowMessage(result.Warning ?? "Не удалось записать тестовое событие в Журнал событий Windows.", InfoBarSeverity.Error);
        }
    }

    public void ClearJobFilters()
    {
        SelectedJobServerFilter = "Все серверы";
        SelectedJobModeFilter = "Все типы";
        SelectedJobStatusFilter = "Любой статус";
        JobSearchText = string.Empty;
    }

    public void ClearBaseFilters()
    {
        SelectedServerFilter = "Все серверы";
        SelectedDbmsFilter = "Все СУБД";
        SelectedStatusFilter = "Любой статус";
        BaseSearchText = string.Empty;
    }

    public void ClearHistoryFilters()
    {
        HistoryFilterMode = "all";
        HistorySearchText = string.Empty;
        RebuildHistoryRows();
    }

    [RelayCommand(CanExecute = nameof(CanCancelActiveRun))]
    private void CancelActiveRun()
    {
        var cts = activeRunCts;
        if (cts is null || cts.IsCancellationRequested) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException ex)
        {
            Trace.WriteLine($"Active backup run CTS already disposed: {ex.Message}");
        }
        ActiveRunStepText = "Отмена операции (безопасное снятие блокировок)…";
        CancelActiveRunCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void DismissActiveRun()
    {
        if (IsRunActive) return;
        HasRunResultBanner = false;
    }

    public void OpenJobDetails(BackupJobRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!ReferenceEquals(SelectedJob, row))
            SelectedJob = row;
        IsJobDetailsPaneOpen = true;
    }

    public void OpenBaseDetails(BackupInfobaseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!ReferenceEquals(SelectedBase, row))
            SelectedBase = row;
        IsBaseDetailsPaneOpen = true;
    }

    public void OpenHistoryDetails(BackupHistoryRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!ReferenceEquals(SelectedHistory, row))
            SelectedHistory = row;
        IsHistoryDetailsPaneOpen = true;
    }

    public void SetHistoryFilter(string mode) => HistoryFilterMode = mode;

    private void CancelBaseDetailsLoad()
    {
        detailsCts?.Cancel();
        detailsCts?.Dispose();
        detailsCts = null;
        IsLoadingBaseDetails = false;
    }

    public (OneCInfobaseSummaryInfo Details, string? FallbackSource) ResolveBestKnownInfobaseDetails(ServerInfobaseRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return BackupCommandBuilder.ResolveBestKnownInfobaseDetails(
            row.Profile.Id,
            row.ServerText,
            row.Profile.Host,
            row.KnownDetails ?? row.Infobase,
            allJobs,
            allHistory);
    }

    public (BackupDbmsKind DbmsKind, string DbServer, string? DbUser) SuggestServerDbDefaults(
        OneCServerConnectionProfile profile,
        string? serverDisplayName = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var siblingDetails = infobasesViewModel
            .GetAllDiscoveredRows()
            .Where(r => r.Profile.Id == profile.Id && r.KnownDetails is not null)
            .Select(static r => r.KnownDetails!);
        return BackupCommandBuilder.SuggestServerDbDefaults(
            profile.Id,
            serverDisplayName ?? profile.Name,
            profile.Host,
            siblingDetails,
            allJobs,
            allHistory);
    }

    public async Task LoadSelectedBaseDetailsAsync(bool forceRefresh = false)
    {
        detailsCts?.Cancel();
        detailsCts?.Dispose();
        detailsCts = null;

        if (SelectedBase is not { } selected)
        {
            SelectedBaseDetails = null;
            SelectedBaseDetailsHeaderText = "Параметры СУБД (из rac infobase info)";
            BaseDetailsError = null;
            IsLoadingBaseDetails = false;
            return;
        }

        if (!forceRefresh && selected.Row.KnownDetails is { HasDetailedInfo: true } cached)
        {
            SelectedBaseDetails = cached;
            SelectedBaseDetailsHeaderText = "Параметры СУБД (из rac infobase info)";
            BaseDetailsError = null;
            IsLoadingBaseDetails = false;
            return;
        }

        var cts = new CancellationTokenSource();
        detailsCts = cts;
        IsLoadingBaseDetails = true;
        BaseDetailsError = null;
        try
        {
            var details = await infobasesViewModel.LoadInfobaseDetailsAsync(selected.Row, forceRefresh, cts.Token);
            if (!cts.IsCancellationRequested && SelectedBase?.InfobaseKey == selected.InfobaseKey)
            {
                SelectedBaseDetails = details;
                SelectedBaseDetailsHeaderText = "Параметры СУБД (из rac infobase info)";
                RebuildBaseRows();
            }
        }
        catch (OperationCanceledException ex)
        {
            Trace.WriteLine($"Selected base details load cancelled: {ex.Message}");
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && SelectedBase?.InfobaseKey == selected.InfobaseKey)
            {
                var (fallback, fallbackSource) = ResolveBestKnownInfobaseDetails(selected.Row);
                if (fallbackSource is not null)
                {
                    SelectedBaseDetails = fallback;
                    SelectedBaseDetailsHeaderText = $"Параметры СУБД (из {fallbackSource})";
                    BaseDetailsError = $"{ex.Message} Показаны параметры из {fallbackSource}.";
                }
                else
                {
                    SelectedBaseDetails = null;
                    SelectedBaseDetailsHeaderText = "Параметры СУБД (из rac infobase info)";
                    BaseDetailsError = ex.Message;
                }
            }
        }
        finally
        {
            if (ReferenceEquals(detailsCts, cts))
                IsLoadingBaseDetails = false;
        }
    }

    private void ApplyProgressUpdate(BackupProgressUpdate update)
    {
        ActiveRunPercent = update.Percent;
        ActiveRunStepText = update.CurrentStep;
        ObservableCollectionReconciler.SyncSequence(
            ActiveRunSteps,
            update.Steps.Select(static s => new BackupStepRow(s)).ToArray());
        if (!string.IsNullOrWhiteSpace(update.LogLine))
        {
            ActiveRunLog = string.IsNullOrEmpty(ActiveRunLog)
                ? update.LogLine
                : ActiveRunLog + Environment.NewLine + update.LogLine;
        }
    }

    private void LoadSettingsIntoProperties(AppSettings settings)
    {
        SettingDefaultRootDirectory = settings.BackupDefaultRootDirectory ?? BackupCommandBuilder.DefaultLocalBackupRoot;
        SettingDefaultSqlDirectory = settings.BackupDefaultSqlDirectory ?? string.Empty;
        SettingPgDumpPath = settings.PgDumpExecutablePath ?? string.Empty;
        SettingCopyOnly = settings.BackupDefaultCopyOnly;
        SettingCompression = settings.BackupDefaultCompression;
        SettingChecksum = settings.BackupDefaultChecksum;
        SettingVerifyAfter = settings.BackupDefaultVerifyAfter;
        SettingTrustServerCertificate = settings.BackupDefaultTrustServerCertificate;
        SettingUnlockInFinally = settings.BackupDefaultUnlockInFinally;
        SettingTimeoutMinutes = settings.BackupCommandTimeoutMinutes;
        SettingEventLogEnabled = settings.BackupEventLogEnabled;
        SettingDefaultSchedulerLogonModeIndex = settings.BackupDefaultSchedulerLogonMode == BackupSchedulerLogonMode.InteractiveToken ? 1 : 0;
        SettingDefaultRetentionKindIndex = settings.BackupDefaultRetentionKind switch
        {
            BackupRetentionKind.KeepLastCount => 1,
            BackupRetentionKind.KeepDays => 2,
            _ => 0
        };
        SettingDefaultRetentionCount = settings.BackupDefaultRetentionCount;
        SettingDefaultRetentionDays = settings.BackupDefaultRetentionDays;
    }

    public void ReloadHistoryFromStore()
    {
        allHistory.Clear();
        allHistory.AddRange(historyStore.Load());
        RebuildHistoryRows();
        NotifyKpiAndTabProperties();
    }

    public void ReloadJobsFromStore()
    {
        allJobs.Clear();
        allJobs.AddRange(jobStore.Load());
        RebuildJobRows();
        NotifyKpiAndTabProperties();
    }

    private void RebuildJobRows()
    {
        var previousJobId = SelectedJob?.Job.Id;
        var servers = allJobs.Select(static j => j.Target.ServerName).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(static s => s, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var keepServer = SelectedJobServerFilter;
        var desiredServerOptions = new List<string>(servers.Length + 1) { "Все серверы" };
        desiredServerOptions.AddRange(servers);
        ObservableCollectionReconciler.SyncByKey(
            JobServerFilterOptions,
            desiredServerOptions,
            static s => s,
            StringComparer.Ordinal.Equals,
            StringComparer.CurrentCultureIgnoreCase);
        var nextJobServerFilter = JobServerFilterOptions.Contains(keepServer) ? keepServer : "Все серверы";
        if (!string.Equals(SelectedJobServerFilter, nextJobServerFilter, StringComparison.Ordinal))
            SelectedJobServerFilter = nextJobServerFilter;

        var latestByJobId = allHistory
            .Where(static e => e.JobId is { } id && id != Guid.Empty && e.Trigger != "Восстановление")
            .GroupBy(static e => e.JobId!.Value)
            .ToDictionary(static g => g.Key, static g => g.First());

        var search = JobSearchText.Trim();
        var filtered = new List<BackupJobRow>();
        foreach (var job in allJobs)
        {
            latestByJobId.TryGetValue(job.Id, out var lastEntry);
            scheduledTasks.TryGetValue(job.EffectiveTaskName, out var taskState);
            var row = new BackupJobRow(job, lastEntry, taskState);

            if (SelectedJobServerFilter != "Все серверы"
                && !string.Equals(row.ServerText, SelectedJobServerFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (SelectedJobModeFilter == "Только SQL" && job.Mode != BackupMode.SqlOnly)
                continue;
            if (SelectedJobModeFilter == "Только .dt" && job.Mode != BackupMode.DtOnly)
                continue;
            if (SelectedJobModeFilter == "SQL + .dt" && job.Mode != BackupMode.SqlAndDt)
                continue;
            if (SelectedJobStatusFilter == "Успешно" && lastEntry?.Status != BackupRunStatus.Succeeded)
                continue;
            if (SelectedJobStatusFilter == "С ошибками" && lastEntry?.Status != BackupRunStatus.Failed)
                continue;
            if (SelectedJobStatusFilter == "Запланировано" && (!job.Enabled || lastEntry is not null))
                continue;
            if (SelectedJobStatusFilter == "На паузе" && job.Enabled)
                continue;
            if (!string.IsNullOrEmpty(search)
                && !row.NameText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !row.InfobaseNameText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !row.ServerText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !row.DbmsText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !row.ScheduleText.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            filtered.Add(row);
        }

        restoringSelection = true;
        RowsRebuilding?.Invoke(this, EventArgs.Empty);
        try
        {
            ObservableCollectionReconciler.SyncByKey(
                JobRows,
                filtered,
                static r => r.Job.Id,
                static (a, b) => a.HasSamePresentation(b));

            var nextJob = previousJobId is { } id
                ? JobRows.FirstOrDefault(r => r.Job.Id == id)
                : null;
            SelectedJob = nextJob;
            if (nextJob is null)
                IsJobDetailsPaneOpen = false;
            else
                UpdateSelectedJobDetails(nextJob);
        }
        finally
        {
            restoringSelection = false;
            RowsRebuilt?.Invoke(this, EventArgs.Empty);
        }

        NotifyKpiAndTabProperties();
    }

    private void UpdateSelectedJobDetails(BackupJobRow? row)
    {
        if (row is null)
        {
            ObservableCollectionReconciler.SyncSequence(SelectedJobSteps, []);
            SelectedJobCommandPreview = string.Empty;
            return;
        }

        var job = row.Job;
        var dbms = job.Target.DbmsKind;
        var desiredSteps = new List<string>();
        if (job.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
        {
            desiredSteps.Add(dbms == BackupDbmsKind.PostgreSql
                ? "1. PostgreSQL pg_dump -Fc (PGPASSWORD env)"
                : $"1. MS SQL BACKUP ({(job.CopyOnly ? "COPY_ONLY" : "FULL")}{(job.Compression ? ", COMPRESSION" : string.Empty)}{(job.Checksum ? ", CHECKSUM" : string.Empty)})");
            if (job.VerifyAfter)
                desiredSteps.Add($"{desiredSteps.Count + 1}. Проверка целостности ({(dbms == BackupDbmsKind.PostgreSql ? "pg_restore --list" : "RESTORE VERIFYONLY")})");
        }
        if (job.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt)
        {
            if (job.LockInfobaseBeforeDt)
            {
                desiredSteps.Add(job.TerminateSessionsBeforeDt
                    ? $"{desiredSteps.Count + 1}. Блокировка ИБ и завершение сеансов (rac)"
                    : $"{desiredSteps.Count + 1}. Блокировка новых сеансов и регл. заданий (rac)");
            }
            desiredSteps.Add($"{desiredSteps.Count + 1}. Выгрузка .dt через ibcmd ({job.Target.PlatformVersion})");
            if (job.LockInfobaseBeforeDt)
                desiredSteps.Add($"{desiredSteps.Count + 1}. Гарантированное снятие блокировки ИБ (finally)");
        }
        if (job.Retention.IsEnabled)
            desiredSteps.Add($"{desiredSteps.Count + 1}. Ротация старых копий ({job.Retention.DisplayText})");
        var eventLogActive = job.WriteEventLog ?? settingsStore.Current.BackupEventLogEnabled;
        if (eventLogActive)
            desiredSteps.Add($"{desiredSteps.Count + 1}. Запись итога в Журнал событий Windows (Event Log)");

        ObservableCollectionReconciler.SyncSequence(SelectedJobSteps, desiredSteps, StringComparer.Ordinal.Equals);

        try
        {
            var req = BuildExecutionRequestForJob(job, job.Schedule.IsScheduled ? "Расписание" : "Вручную");
            var masked = BackupCommandBuilder.BuildMaskedPreview(
                req,
                DiscoveredTools?.MatchedIbcmd?.FilePath,
                settingsStore.Current.PgDumpExecutablePath ?? DiscoveredTools?.PgDumpPath);
            if (job.Schedule.IsScheduled)
            {
                var exe = ElevatedWorkerPaths.ResolveWorkerPath();
                SelectedJobCommandPreview = $"\"{exe}\" {BackupTaskSchedulerXmlBuilder.BuildArguments(job.Id, "scheduled")}{Environment.NewLine}{Environment.NewLine}{masked}";
            }
            else
            {
                SelectedJobCommandPreview = masked;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            SelectedJobCommandPreview = $"# Не удалось построить предпросмотр: {ex.Message}";
        }
    }

    private ServerInfobaseRow? FindLiveRowForJob(BackupJobProfile job)
    {
        var all = infobasesViewModel.GetAllDiscoveredRows();
        return all.FirstOrDefault(r => string.Equals(r.InfobaseKey, job.Target.InfobaseKey, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(r =>
                string.Equals(r.Infobase.Name, job.Target.InfobaseName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Profile.Host, job.Target.Host, StringComparison.OrdinalIgnoreCase));
    }

    private void RebuildBaseRows()
    {
        var previousKey = SelectedBase?.InfobaseKey;
        var discovered = infobasesViewModel.GetAllDiscoveredRows();

        var servers = discovered.Select(static r => r.ServerText).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(static s => s, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var keepServer = SelectedServerFilter;
        var desiredServerOptions = new List<string>(servers.Length + 1) { "Все серверы" };
        desiredServerOptions.AddRange(servers);
        ObservableCollectionReconciler.SyncByKey(
            ServerFilterOptions,
            desiredServerOptions,
            static s => s,
            StringComparer.Ordinal.Equals,
            StringComparer.CurrentCultureIgnoreCase);
        var nextServerFilter = ServerFilterOptions.Contains(keepServer) ? keepServer : "Все серверы";
        if (!string.Equals(SelectedServerFilter, nextServerFilter, StringComparison.Ordinal))
            SelectedServerFilter = nextServerFilter;

        var latestByBase = allHistory
            .Where(static e => e.Trigger != "Восстановление")
            .GroupBy(static e => e.InfobaseKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

        var search = BaseSearchText.Trim();
        var filtered = new List<BackupInfobaseRow>();
        foreach (var row in discovered)
        {
            latestByBase.TryGetValue(row.InfobaseKey, out var lastEntry);
            var item = new BackupInfobaseRow(row, lastEntry);

            if (SelectedServerFilter != "Все серверы" && !string.Equals(item.ServerText, SelectedServerFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            if (SelectedDbmsFilter == "MS SQL Server" && item.DbmsKind != BackupDbmsKind.MsSqlServer)
                continue;
            if (SelectedDbmsFilter == "PostgreSQL" && item.DbmsKind != BackupDbmsKind.PostgreSql)
                continue;
            if (SelectedDbmsFilter == "Прочие" && item.DbmsKind is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql)
                continue;
            if (SelectedStatusFilter == "Успешно" && lastEntry?.Status != BackupRunStatus.Succeeded)
                continue;
            if (SelectedStatusFilter == "С ошибками" && lastEntry?.Status != BackupRunStatus.Failed)
                continue;
            if (SelectedStatusFilter == "Без копий" && lastEntry is not null)
                continue;
            if (!string.IsNullOrEmpty(search)
                && !item.NameText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !item.DescriptionText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !item.ServerText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !item.DbmsText.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !(item.Row.KnownDetails?.DbName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true))
            {
                continue;
            }

            filtered.Add(item);
        }

        restoringSelection = true;
        RowsRebuilding?.Invoke(this, EventArgs.Empty);
        try
        {
            ObservableCollectionReconciler.SyncByKey(
                InfobaseRows,
                filtered,
                static r => r.InfobaseKey,
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.OrdinalIgnoreCase);

            var nextBase = previousKey is not null
                ? InfobaseRows.FirstOrDefault(r => r.InfobaseKey == previousKey)
                : null;
            SelectedBase = nextBase;
            if (nextBase is null)
            {
                IsBaseDetailsPaneOpen = false;
                CancelBaseDetailsLoad();
                SelectedBaseDetails = null;
                BaseDetailsError = null;
            }
            else if (nextBase.Row.KnownDetails is { HasDetailedInfo: true } enrichedDetails)
            {
                if (!OneCInfobaseSummaryInfo.NullableHasSameContent(SelectedBaseDetails, enrichedDetails))
                    SelectedBaseDetails = enrichedDetails;
                BaseDetailsError = null;
            }
        }
        finally
        {
            restoringSelection = false;
            RowsRebuilt?.Invoke(this, EventArgs.Empty);
        }

        NotifyKpiAndTabProperties();
    }

    private void RebuildHistoryRows()
    {
        var previousId = SelectedHistory?.Entry.Id;
        var search = HistorySearchText.Trim();
        var filteredHistory = new List<BackupHistoryRow>();

        foreach (var entry in allHistory)
        {
            if (HistoryFilterMode == "scheduled" && !string.Equals(entry.Trigger, "Расписание", StringComparison.OrdinalIgnoreCase)) continue;
            if (HistoryFilterMode == "ok" && entry.Status != BackupRunStatus.Succeeded) continue;
            if (HistoryFilterMode == "error" && entry.Status != BackupRunStatus.Failed) continue;
            if (HistoryFilterMode == "verified" && !entry.IsVerified) continue;
            if (!string.IsNullOrEmpty(search)
                && !entry.InfobaseName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !(entry.JobName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true)
                && !entry.ServerName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !entry.StatusSummary.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && !entry.PrimaryArtifactPath.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            filteredHistory.Add(new BackupHistoryRow(entry));
        }

        restoringSelection = true;
        RowsRebuilding?.Invoke(this, EventArgs.Empty);
        try
        {
            ObservableCollectionReconciler.SyncByKey(
                HistoryRows,
                filteredHistory,
                static r => r.Entry.Id,
                static (a, b) => a.HasSamePresentation(b));

            var nextHistory = previousId is { } id
                ? HistoryRows.FirstOrDefault(h => h.Entry.Id == id)
                : null;
            SelectedHistory = nextHistory;
            if (nextHistory is null)
                IsHistoryDetailsPaneOpen = false;
        }
        finally
        {
            restoringSelection = false;
            RowsRebuilt?.Invoke(this, EventArgs.Empty);
        }

        OnPropertyChanged(nameof(HistoryEmptyStateText));
        OnPropertyChanged(nameof(FooterSummaryText));
    }

    private void NotifyKpiAndTabProperties()
    {
        OnPropertyChanged(nameof(JobsTabText));
        OnPropertyChanged(nameof(BasesTabText));
        OnPropertyChanged(nameof(HistoryTabText));
        OnPropertyChanged(nameof(HasAnyJobs));
        OnPropertyChanged(nameof(HasNoJobsAtAll));
        OnPropertyChanged(nameof(HasFilteredEmptyJobs));
        OnPropertyChanged(nameof(ShowJobsSearchInBar));
        OnPropertyChanged(nameof(ShowServerFilterInBar));
        OnPropertyChanged(nameof(ShowFiltersButtonInBar));
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
        OnPropertyChanged(nameof(TotalJobsCount));
        OnPropertyChanged(nameof(EnabledJobsCount));
        OnPropertyChanged(nameof(EnabledJobsSubText));
        OnPropertyChanged(nameof(ScheduledTasksCount));
        OnPropertyChanged(nameof(TotalBasesCount));
        OnPropertyChanged(nameof(BackedUp24hCount));
        OnPropertyChanged(nameof(BackedUp24hTone));
        OnPropertyChanged(nameof(AttentionBasesCount));
        OnPropertyChanged(nameof(AttentionBasesTone));
        OnPropertyChanged(nameof(HasAttentionBases));
        OnPropertyChanged(nameof(AttentionPillText));
        OnPropertyChanged(nameof(InlineMetricsSummaryText));
        OnPropertyChanged(nameof(VerifiedHistoryCount));
        OnPropertyChanged(nameof(TotalArchiveSizeText));
        OnPropertyChanged(nameof(HistoryAllLabel));
        OnPropertyChanged(nameof(HistoryScheduledLabel));
        OnPropertyChanged(nameof(HistoryOkLabel));
        OnPropertyChanged(nameof(HistoryErrorLabel));
        OnPropertyChanged(nameof(HistoryVerifiedLabel));
        OnPropertyChanged(nameof(BasesEmptyStateText));
        OnPropertyChanged(nameof(HistoryEmptyStateText));
        OnPropertyChanged(nameof(FooterSummaryText));
        OnPropertyChanged(nameof(CanRestoreSelectedBase));
        UpdateHeaderStatus();
    }

    private void StartHistoryWatcher()
    {
        try
        {
            var dir = Path.GetDirectoryName(historyStore.HistoryFilePath);
            var fileName = Path.GetFileName(historyStore.HistoryFilePath);
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(fileName))
                return;

            Directory.CreateDirectory(dir);
            var watcher = new FileSystemWatcher(dir, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            watcher.Changed += OnHistoryFileChanged;
            watcher.Created += OnHistoryFileChanged;
            watcher.Renamed += OnHistoryFileChanged;
            historyWatcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-critical: F5 and page activation still reload history from disk.
            App.Logger.Warning("BackupsPageViewModel", $"Не удалось запустить отслеживание backup-history.json: {ex.Message}");
        }
    }

    private void OnHistoryFileChanged(object sender, FileSystemEventArgs e)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;

        lock (watcherSync)
        {
            if (Volatile.Read(ref disposed) != 0)
                return;
            historyDebounceTimer ??= new Timer(OnHistoryWatcherTick, null, Timeout.Infinite, Timeout.Infinite);
            historyDebounceTimer.Change(500, Timeout.Infinite);
        }
    }

    private void OnHistoryWatcherTick(object? state)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        uiDispatch(() =>
        {
            if (Volatile.Read(ref disposed) != 0)
                return;
            ReloadHistoryFromStore();
            RebuildBaseRows();
            RebuildJobRows();
            _ = RefreshScheduledTasksAsync();
        });
    }

    private void InfobasesViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InfobasesPageViewModel.IsUpdating) or nameof(InfobasesPageViewModel.Status))
        {
            OnPropertyChanged(nameof(IsUpdating));
            UpdateHeaderStatus();
        }
    }

    private void UpdateHeaderStatus()
    {
        if (infobasesViewModel.IsUpdating)
        {
            Status = "SQL-бэкапы, выгрузки .dt (ibcmd) и Планировщик Windows · обновление списка баз…";
            return;
        }

        var connectedServers = infobasesViewModel.GetAllDiscoveredRows()
            .Select(static r => r.Profile.Id)
            .Distinct()
            .Count();
        Status = $"SQL-бэкапы, выгрузки .dt (ibcmd) и Планировщик Windows · заданий: {allJobs.Count} · подключено серверов 1С: {connectedServers} · баз: {TotalBasesCount}";
    }

    partial void OnSelectedTabTagChanged(string value)
    {
        OnPropertyChanged(nameof(FooterSummaryText));
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
    }

    partial void OnSelectedJobServerFilterChanged(string value) => RebuildJobRows();
    partial void OnSelectedJobModeFilterChanged(string value)
    {
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
        RebuildJobRows();
    }

    partial void OnSelectedJobStatusFilterChanged(string value)
    {
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
        RebuildJobRows();
    }

    partial void OnJobSearchTextChanged(string value) => RebuildJobRows();
    partial void OnSelectedServerFilterChanged(string value) => RebuildBaseRows();
    partial void OnSelectedDbmsFilterChanged(string value)
    {
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
        RebuildBaseRows();
    }

    partial void OnSelectedStatusFilterChanged(string value)
    {
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
        RebuildBaseRows();
    }

    partial void OnBaseSearchTextChanged(string value) => RebuildBaseRows();
    partial void OnHistorySearchTextChanged(string value) => RebuildHistoryRows();
    partial void OnHistoryFilterModeChanged(string value)
    {
        OnPropertyChanged(nameof(ActiveSecondaryFilterCount));
        OnPropertyChanged(nameof(FiltersButtonLabel));
        RebuildHistoryRows();
    }

    partial void OnSelectedJobChanged(BackupJobRow? value)
    {
        if (restoringSelection) return;
        if (value is null)
            IsJobDetailsPaneOpen = false;
        UpdateSelectedJobDetails(value);
    }

    partial void OnIsJobDetailsPaneOpenChanged(bool value)
    {
        if (value && SelectedJob is null)
            IsJobDetailsPaneOpen = false;
    }

    partial void OnSelectedBaseChanged(BackupInfobaseRow? value)
    {
        if (restoringSelection) return;
        if (value is null)
        {
            IsBaseDetailsPaneOpen = false;
            CancelBaseDetailsLoad();
            SelectedBaseDetails = null;
            BaseDetailsError = null;
            return;
        }

        if (IsBaseDetailsPaneOpen)
        {
            _ = LoadSelectedBaseDetailsAsync(forceRefresh: false);
        }
        else
        {
            CancelBaseDetailsLoad();
            BaseDetailsError = null;
            SelectedBaseDetails = value.Row.KnownDetails is { HasDetailedInfo: true } cached ? cached : null;
        }
    }

    partial void OnIsBaseDetailsPaneOpenChanged(bool value)
    {
        if (value)
        {
            if (SelectedBase is null)
            {
                IsBaseDetailsPaneOpen = false;
                return;
            }
            _ = LoadSelectedBaseDetailsAsync(forceRefresh: false);
        }
        else
        {
            CancelBaseDetailsLoad();
        }
    }

    partial void OnSelectedHistoryChanged(BackupHistoryRow? value)
    {
        if (value is not null)
        {
            ObservableCollectionReconciler.SyncSequence(
                SelectedHistorySteps,
                value.Entry.Steps.Select(static s => new BackupStepRow(s)).ToArray());
        }
        else
        {
            ObservableCollectionReconciler.SyncSequence(SelectedHistorySteps, []);
            if (!restoringSelection)
                IsHistoryDetailsPaneOpen = false;
        }
    }

    partial void OnIsHistoryDetailsPaneOpenChanged(bool value)
    {
        if (value && SelectedHistory is null)
            IsHistoryDetailsPaneOpen = false;
    }

    private static string ResolveCurrentWindowsUser()
    {
        try
        {
            return WindowsIdentity.GetCurrent().Name;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return $"{Environment.UserDomainName}\\{Environment.UserName}";
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        infobasesViewModel.InfobasesRebuilt -= InfobasesViewModel_InfobasesRebuilt;
        infobasesViewModel.DetailsUpdated -= InfobasesViewModel_DetailsUpdated;
        infobasesViewModel.PropertyChanged -= InfobasesViewModel_PropertyChanged;

        lock (watcherSync)
        {
            if (historyWatcher is not null)
            {
                historyWatcher.EnableRaisingEvents = false;
                historyWatcher.Changed -= OnHistoryFileChanged;
                historyWatcher.Created -= OnHistoryFileChanged;
                historyWatcher.Renamed -= OnHistoryFileChanged;
                historyWatcher.Dispose();
                historyWatcher = null;
            }

            historyDebounceTimer?.Dispose();
            historyDebounceTimer = null;
        }

        var runCts = Interlocked.Exchange(ref activeRunCts, null);
        if (runCts is not null)
        {
            try { runCts.Cancel(); }
            catch (ObjectDisposedException ex) { Trace.WriteLine($"BackupsPageViewModel activeRunCts already disposed: {ex.Message}"); }
            runCts.Dispose();
        }

        var detCts = Interlocked.Exchange(ref detailsCts, null);
        if (detCts is not null)
        {
            try { detCts.Cancel(); }
            catch (ObjectDisposedException ex) { Trace.WriteLine($"BackupsPageViewModel detailsCts already disposed: {ex.Message}"); }
            detCts.Dispose();
        }
    }
}

public sealed record BackupJobRow(BackupJobProfile Job, BackupHistoryEntry? LastEntry, BackupScheduledTaskState? TaskState)
{
    public string NameText => Job.Name;
    public string InfobaseNameText => Job.Target.InfobaseName;
    public string ServerText => Job.Target.ServerName;
    public string DbmsText => BackupCommandBuilder.FormatDbmsDisplayName(Job.Target.DbmsKind, Job.Target.Dbms);
    public string SubtitleText => $"{Job.Target.ServerName} · {DbmsText} ({Job.Target.DbName ?? Job.Target.InfobaseName})";

    public string ModeText => Job.Mode switch
    {
        BackupMode.SqlOnly => Job.Target.DbmsKind == BackupDbmsKind.PostgreSql ? "SQL (.dump)" : "SQL (.bak)",
        BackupMode.DtOnly => "ibcmd (.dt)",
        BackupMode.SqlAndDt => "SQL + .dt",
        _ => "-"
    };

    public string ScheduleText => Job.Schedule.SummaryText;
    public string RetentionText => Job.Retention.DisplayText;
    public string ModeAndRetentionSummaryText => $"{ModeText} · {RetentionText}";
    public string LastRunAndSizeSummaryText => LastEntry is null ? "Ещё не запускалось" : $"{LastRunText} · {LastSizeText}";
    public string EventLogText => Job.WriteEventLog switch
    {
        true => "Всегда записывать",
        false => "Выключен",
        _ => "Как в настройках бэкапов"
    };

    public string TaskPathText => Job.Schedule.IsScheduled
        ? Job.EffectiveTaskName
        : "Не регистрируется (ручной запуск)";

    public string LogonAccountText => !Job.Schedule.IsScheduled
        ? "Запуск вручную из программы"
        : Job.Schedule.LogonMode == BackupSchedulerLogonMode.StoredPassword
            ? $"{TaskState?.UserId ?? "Текущий пользователь"} · вне зависимости от входа"
            : $"{TaskState?.UserId ?? "Текущий пользователь"} · только когда выполнен вход";

    public string SchedulerStateText
    {
        get
        {
            if (!Job.Schedule.IsScheduled)
                return "Ручной профиль";
            if (TaskState is null || !TaskState.Exists)
                return "Не зарегистрирована в Планировщике";
            return TaskState.Status switch
            {
                BackupScheduledTaskStatus.Ready => "Готова к запуску",
                BackupScheduledTaskStatus.Running => "Выполняется сейчас",
                BackupScheduledTaskStatus.Disabled => "На паузе (отключена)",
                BackupScheduledTaskStatus.Queued => "В очереди",
                _ => TaskState.Enabled ? "Активна" : "Отключена"
            };
        }
    }

    public bool NeedsSchedulerSync => Job.Schedule.IsScheduled
        && (TaskState is null || !TaskState.Exists || TaskState.Enabled != Job.Enabled);

    public string NextRunText
    {
        get
        {
            if (!Job.Schedule.IsScheduled)
                return "Только вручную";
            if (!Job.Enabled)
                return "На паузе";
            if (TaskState?.NextRunTime is { } next)
                return next.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
            return TaskState is { Exists: true } ? "-" : "Требует синхронизации";
        }
    }

    public string LastRunText => LastEntry is null
        ? "Не запускалось"
        : LastEntry.FinishedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));

    public string LastTaskResultText => TaskState?.LastTaskResult switch
    {
        null => "-",
        0 => "0 (успешно)",
        1 => "1 (ошибка копирования)",
        2 => "2 (пропущено / на паузе)",
        3 => "3 (уже выполняется)",
        0x00041301 => "Выполняется",
        0x00041303 => "Ещё не запускалась",
        0x00041306 => "Прервана (0x41306)",
        var code => $"0x{code:X} ({code})"
    };

    public string StatusText
    {
        get
        {
            if (!Job.Enabled)
                return "На паузе";
            if (LastEntry is null)
                return Job.Schedule.IsScheduled ? "Запланировано" : "Готово к запуску";
            return LastEntry.Status switch
            {
                BackupRunStatus.Succeeded => LastEntry.IsVerified ? "Успешно · Проверен" : "Успешно",
                BackupRunStatus.Cancelled => "Отменено",
                BackupRunStatus.Failed => "Ошибка",
                _ => "Выполняется"
            };
        }
    }

    public TableCellTone StatusTone
    {
        get
        {
            if (!Job.Enabled)
                return TableCellTone.Neutral;
            if (LastEntry is null)
                return Job.Schedule.IsScheduled ? TableCellTone.Accent : TableCellTone.Neutral;
            return LastEntry.Status switch
            {
                BackupRunStatus.Succeeded => TableCellTone.Success,
                BackupRunStatus.Cancelled => TableCellTone.Attention,
                BackupRunStatus.Failed => TableCellTone.Critical,
                _ => TableCellTone.Accent
            };
        }
    }

    public string LastSizeText => LastEntry is { TotalSizeBytes: > 0 }
        ? BackupCommandBuilder.FormatByteSize(LastEntry.TotalSizeBytes)
        : "-";

    public bool HasLastError => LastEntry?.Status == BackupRunStatus.Failed;
    public string LastErrorSummary => LastEntry?.StatusSummary ?? string.Empty;

    public override string ToString() => $"{NameText} · {InfobaseNameText} · {StatusText}";

    public bool HasSamePresentation(BackupJobRow? other)
        => ReferenceEquals(this, other)
            || (other is not null
                && Job == other.Job
                && TaskState == other.TaskState
                && BackupHistoryEntry.NullableHasSameContent(LastEntry, other.LastEntry));
}

public sealed record BackupInfobaseRow(ServerInfobaseRow Row, BackupHistoryEntry? LastEntry)
{
    public string InfobaseKey => Row.InfobaseKey;
    public string NameText => Row.NameText;
    public string DescriptionText => Row.DescriptionText;
    public string ServerText => Row.ServerText;
    public string ClusterText => Row.ClusterDisplayText;
    public string PlatformText => Row.PlatformText;
    public bool HasKnownLock => Row.HasKnownLock;
    public TableCellTone LockIconTone => Row.LockIconTone;
    public string? LockStatusTooltip => Row.LockStatusTooltip;

    public BackupDbmsKind DbmsKind
    {
        get
        {
            var raw = Row.KnownDetails?.Dbms ?? Row.Infobase.Dbms;
            if (!string.IsNullOrWhiteSpace(raw))
                return BackupCommandBuilder.ParseDbmsKind(raw);
            return LastEntry?.DbmsKind ?? BackupDbmsKind.Unknown;
        }
    }

    public string DbmsText
    {
        get
        {
            var raw = Row.KnownDetails?.Dbms ?? Row.Infobase.Dbms;
            if (!string.IsNullOrWhiteSpace(raw))
                return BackupCommandBuilder.FormatDbmsDisplayName(BackupCommandBuilder.ParseDbmsKind(raw), raw);
            return LastEntry is not null ? BackupCommandBuilder.FormatDbmsDisplayName(LastEntry.DbmsKind) : "-";
        }
    }

    public string LastBackupTimeText => LastEntry is null
        ? "Не выполнялась"
        : LastEntry.FinishedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));

    public string LastModeText => LastEntry is null
        ? "-"
        : LastEntry.Mode switch
        {
            BackupMode.SqlOnly => LastEntry.DbmsKind == BackupDbmsKind.PostgreSql ? "SQL (.dump)" : "SQL (.bak)",
            BackupMode.DtOnly => "ibcmd (.dt)",
            BackupMode.SqlAndDt => "SQL + .dt",
            _ => "-"
        };

    public string LastStatusText => LastEntry is null
        ? "Нет копий"
        : LastEntry.Status switch
        {
            BackupRunStatus.Succeeded => LastEntry.IsVerified ? "Успешно · Проверен" : "Успешно",
            BackupRunStatus.Cancelled => "Отменено",
            BackupRunStatus.Failed => "Ошибка",
            _ => "Выполняется"
        };

    public TableCellTone LastStatusTone => LastEntry?.Status switch
    {
        BackupRunStatus.Succeeded => TableCellTone.Success,
        BackupRunStatus.Cancelled => TableCellTone.Attention,
        BackupRunStatus.Failed => TableCellTone.Critical,
        _ => TableCellTone.Neutral
    };

    public string LastSizeText => LastEntry is { TotalSizeBytes: > 0 }
        ? BackupCommandBuilder.FormatByteSize(LastEntry.TotalSizeBytes)
        : "-";

    public bool HasLastError => LastEntry?.Status == BackupRunStatus.Failed;
    public string LastErrorSummary => LastEntry?.StatusSummary ?? string.Empty;

    public override string ToString() => $"{NameText} · {ServerText} · {LastStatusText}";

    public bool HasSamePresentation(BackupInfobaseRow? other)
        => ReferenceEquals(this, other)
            || (other is not null
                && Row.HasSamePresentation(other.Row)
                && BackupHistoryEntry.NullableHasSameContent(LastEntry, other.LastEntry));
}

public sealed record BackupHistoryRow(BackupHistoryEntry Entry)
{
    public string TimeText => Entry.StartedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
    public string InfobaseName => Entry.InfobaseName;
    public string ServerName => Entry.ServerName;
    public string SubtitleText => string.IsNullOrWhiteSpace(Entry.JobName)
        ? $"{TimeText} · {Entry.Trigger} · {DurationText}"
        : $"{Entry.JobName} · {TimeText} · {Entry.Trigger} · {DurationText}";
    public string TriggerText => Entry.Trigger;
    public string ModeText => Entry.Trigger == "Восстановление"
        ? (Entry.Artifacts.Count > 0 ? Entry.Artifacts[0].FormatLabel : "Восстановление")
        : Entry.Mode switch
        {
            BackupMode.SqlOnly => Entry.DbmsKind == BackupDbmsKind.PostgreSql ? "SQL (.dump)" : "SQL (.bak)",
            BackupMode.DtOnly => "ibcmd (.dt)",
            BackupMode.SqlAndDt => "SQL + .dt",
            _ => "-"
        };

    public string DurationText
    {
        get
        {
            var d = Entry.Duration;
            if (d.TotalHours >= 1) return $"{(int)d.TotalHours} ч {d.Minutes} мин";
            if (d.TotalMinutes >= 1) return $"{(int)d.TotalMinutes} мин {d.Seconds} с";
            return $"{Math.Max(1, (int)Math.Round(d.TotalSeconds))} с";
        }
    }

    public string SizeText => Entry.TotalSizeBytes > 0 ? BackupCommandBuilder.FormatByteSize(Entry.TotalSizeBytes) : "-";
    public string VerifiedText => Entry.IsVerified ? "Проверен" : "Не проверялся";
    public TableCellTone VerifiedTone => Entry.IsVerified ? TableCellTone.Success : TableCellTone.Neutral;

    public string StatusText => Entry.Status switch
    {
        BackupRunStatus.Succeeded => "Успешно",
        BackupRunStatus.Cancelled => "Отменено",
        BackupRunStatus.Failed => "Ошибка",
        _ => "Выполняется"
    };

    public TableCellTone StatusTone => Entry.Status switch
    {
        BackupRunStatus.Succeeded => TableCellTone.Success,
        BackupRunStatus.Cancelled => TableCellTone.Attention,
        BackupRunStatus.Failed => TableCellTone.Critical,
        _ => TableCellTone.Neutral
    };

    public string PrimaryArtifactPath => Entry.PrimaryArtifactPath;
    public bool HasPrimaryArtifact => !string.IsNullOrWhiteSpace(PrimaryArtifactPath);
    public bool CanVerifyPrimaryArtifact => Entry.Artifacts.Count > 0 && !Entry.Artifacts[0].DeletedByRetention && !string.IsNullOrWhiteSpace(Entry.Artifacts[0].FilePath);
    public string AllArtifactsText => Entry.Artifacts.Count == 0
        ? "Файлы не созданы"
        : string.Join(Environment.NewLine, Entry.Artifacts.Select(static a =>
            $"{a.FormatLabel}: {a.FilePath} ({a.SizeText}{(a.DeletedByRetention ? ", удалён ротацией" : string.Empty)})"));

    public bool HasRetentionSummary => Entry.Retention is not null && (Entry.Retention.DeletedCount > 0 || Entry.Retention.HasWarnings);
    public string RetentionSummaryText => Entry.Retention is not { } r
        ? string.Empty
        : r.HasWarnings
            ? $"Удалено файлов: {r.DeletedCount} ({BackupCommandBuilder.FormatByteSize(r.FreedBytes)}). Предупреждения: {string.Join(" ", r.Warnings)}"
            : $"Удалено устаревших файлов: {r.DeletedCount}, освобождено {BackupCommandBuilder.FormatByteSize(r.FreedBytes)}.";

    public string LogText => string.IsNullOrWhiteSpace(Entry.LogText) ? "Журнал пуст." : Entry.LogText;
    public string VerificationSummaryText => string.IsNullOrWhiteSpace(Entry.VerificationSummary) ? "-" : Entry.VerificationSummary;

    public override string ToString() => $"{InfobaseName} · {TimeText} · {StatusText}";

    public bool HasSamePresentation(BackupHistoryRow? other)
        => ReferenceEquals(this, other)
            || (other is not null && Entry.HasSameContent(other.Entry));
}

public sealed record BackupStepRow(BackupStepRecord Step)
{
    public string Name => Step.Name;
    public string Detail => string.IsNullOrWhiteSpace(Step.Detail) ? string.Empty : Step.Detail;
    public bool HasDetail => !string.IsNullOrWhiteSpace(Step.Detail);
    public string DurationText => Step.DurationText;

    public string Marker => Step.Status switch
    {
        BackupStepStatus.Succeeded => "✓",
        BackupStepStatus.Warning => "!",
        BackupStepStatus.Failed => "✕",
        BackupStepStatus.Running => "…",
        BackupStepStatus.Skipped => "-",
        _ => "•"
    };

    public TableCellTone Tone => Step.Status switch
    {
        BackupStepStatus.Succeeded => TableCellTone.Success,
        BackupStepStatus.Warning => TableCellTone.Attention,
        BackupStepStatus.Failed => TableCellTone.Critical,
        BackupStepStatus.Running => TableCellTone.Accent,
        _ => TableCellTone.Neutral
    };

    public override string ToString() => $"{Name} ({DurationText})";
}
