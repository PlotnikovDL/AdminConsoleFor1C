using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class BackupsPageViewModel : ObservableObject, IDisposable
{
    public const string BasesTabTag = "bases";
    public const string HistoryTabTag = "history";
    public const string SettingsTabTag = "settings";

    private readonly InfobasesPageViewModel infobasesViewModel;
    private readonly OneCBackupOrchestrator orchestrator;
    private readonly IBackupHistoryStore historyStore;
    private readonly IBackupToolLocator toolLocator;
    private readonly IBackupCredentialStore credentialStore;
    private readonly IAppSettingsStore settingsStore;
    private readonly List<BackupHistoryEntry> allHistory = [];
    private Action<Action> uiDispatch = static action => action();
    private CancellationTokenSource? activeRunCts;
    private CancellationTokenSource? detailsCts;
    private bool isActivated;
    private bool restoringSelection;

    public BackupsPageViewModel(
        InfobasesPageViewModel infobasesViewModel,
        OneCBackupOrchestrator orchestrator,
        IBackupHistoryStore historyStore,
        IBackupToolLocator toolLocator,
        IBackupCredentialStore credentialStore,
        IAppSettingsStore settingsStore)
    {
        this.infobasesViewModel = infobasesViewModel ?? throw new ArgumentNullException(nameof(infobasesViewModel));
        this.orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        this.historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));
        this.toolLocator = toolLocator ?? throw new ArgumentNullException(nameof(toolLocator));
        this.credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));

        this.infobasesViewModel.InfobasesRebuilt += (_, _) => RebuildBaseRows();
        this.infobasesViewModel.DetailsUpdated += (_, _) => RebuildBaseRows();
        this.infobasesViewModel.PropertyChanged += InfobasesViewModel_PropertyChanged;

        LoadSettingsIntoProperties(this.settingsStore.Current);
        ReloadHistoryFromStore();
    }

    public event EventHandler? RowsRebuilding;
    public event EventHandler? RowsRebuilt;

    public InfobasesPageViewModel InfobasesViewModel => infobasesViewModel;
    public OneCBackupOrchestrator Orchestrator => orchestrator;
    public IBackupCredentialStore CredentialStore => credentialStore;
    public IBackupHistoryStore HistoryStore => historyStore;
    public IAppSettingsStore SettingsStore => settingsStore;

    public ObservableCollection<BackupInfobaseRow> InfobaseRows { get; } = [];
    public ObservableCollection<BackupHistoryRow> HistoryRows { get; } = [];
    public ObservableCollection<string> ServerFilterOptions { get; } = ["Все серверы"];
    public ObservableCollection<BackupStepRow> ActiveRunSteps { get; } = [];
    public ObservableCollection<BackupStepRow> SelectedHistorySteps { get; } = [];

    public IReadOnlyList<string> DbmsFilterOptions { get; } = ["Все СУБД", "MS SQL Server", "PostgreSQL", "Прочие"];
    public IReadOnlyList<string> StatusFilterOptions { get; } = ["Любой статус", "Успешно", "С ошибками", "Без копий"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBasesTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsHistoryTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsActiveDetailsPaneOpen))]
    [NotifyPropertyChangedFor(nameof(CanToggleDetailsPane))]
    public partial string SelectedTabTag { get; set; } = BasesTabTag;

    [ObservableProperty] public partial string Status { get; set; } = "SQL-бэкапы (MS SQL / PostgreSQL) и выгрузки .dt через ibcmd";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))] public partial string? Message { get; set; }
    [ObservableProperty] public partial InfoBarSeverity MessageSeverity { get; set; } = InfoBarSeverity.Informational;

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

    [ObservableProperty] public partial bool IsLoadingBaseDetails { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBaseDetailsError))] public partial string? BaseDetailsError { get; set; }

    // History tab filters & selection.
    [ObservableProperty] public partial string HistorySearchText { get; set; } = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHistoryFilterAll))]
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
    [NotifyPropertyChangedFor(nameof(HasActiveRunBanner))]
    [NotifyPropertyChangedFor(nameof(CanStartBackup))]
    [NotifyPropertyChangedFor(nameof(CanCancelActiveRun))]
    [NotifyPropertyChangedFor(nameof(CanDismissActiveRun))]
    public partial bool IsRunActive { get; set; }

    [ObservableProperty]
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

    // Tab labels & KPI metrics.
    public string BasesTabText => $"Базы и запуск ({InfobaseRows.Count})";
    public string HistoryTabText => $"История и файлы ({allHistory.Count})";
    public string SettingsTabText => "Настройки бэкапов";

    public bool IsBasesTabSelected => string.Equals(SelectedTabTag, BasesTabTag, StringComparison.Ordinal);
    public bool IsHistoryTabSelected => string.Equals(SelectedTabTag, HistoryTabTag, StringComparison.Ordinal);
    public bool IsSettingsTabSelected => string.Equals(SelectedTabTag, SettingsTabTag, StringComparison.Ordinal);

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public bool HasSelectedBase => SelectedBase is not null;
    public bool ShowBaseDetailsPane => IsBaseDetailsPaneOpen && SelectedBase is not null;
    public bool HasLoadedBaseDetails => SelectedBaseDetails is not null;
    public bool HasBaseDetailsError => !string.IsNullOrWhiteSpace(BaseDetailsError);
    public bool HasSelectedHistory => SelectedHistory is not null;
    public bool ShowHistoryDetailsPane => IsHistoryDetailsPaneOpen && SelectedHistory is not null;
    public bool CanToggleDetailsPane => (IsBasesTabSelected && HasSelectedBase) || (IsHistoryTabSelected && HasSelectedHistory);
    public bool IsActiveDetailsPaneOpen
    {
        get => IsBasesTabSelected ? ShowBaseDetailsPane : IsHistoryTabSelected && ShowHistoryDetailsPane;
        set
        {
            if (IsBasesTabSelected)
                IsBaseDetailsPaneOpen = value && SelectedBase is not null;
            else if (IsHistoryTabSelected)
                IsHistoryDetailsPaneOpen = value && SelectedHistory is not null;
        }
    }
    public bool CanStartBackup => !IsRunActive && SelectedBase is not null;
    public bool CanRestoreSelectedBase => !IsRunActive && infobasesViewModel.GetAllDiscoveredRows().Count > 0;
    public bool CanVerifySelectedHistory => !IsVerifying && !IsRunActive && SelectedHistory is { HasPrimaryArtifact: true };
    public bool CanOpenSelectedHistoryFolder => SelectedHistory is { HasPrimaryArtifact: true };
    public bool HasActiveRunBanner => IsRunActive || HasRunResultBanner;
    public bool CanCancelActiveRun => IsRunActive && activeRunCts is { IsCancellationRequested: false };
    public bool CanDismissActiveRun => !IsRunActive && HasRunResultBanner;
    public bool IsUpdating => infobasesViewModel.IsUpdating;

    public bool IsHistoryFilterAll => HistoryFilterMode == "all";
    public bool IsHistoryFilterOk => HistoryFilterMode == "ok";
    public bool IsHistoryFilterError => HistoryFilterMode == "error";
    public bool IsHistoryFilterVerified => HistoryFilterMode == "verified";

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
            var latestByBase = allHistory
                .Where(static e => e.Trigger != "Восстановление")
                .GroupBy(static e => e.InfobaseKey, StringComparer.OrdinalIgnoreCase)
                .Select(static g => g.First());
            return latestByBase.Count(static e => e.Status == BackupRunStatus.Failed);
        }
    }

    public int VerifiedHistoryCount => allHistory.Count(static e => e.IsVerified);
    public TableCellTone BackedUp24hTone => BackedUp24hCount > 0 ? TableCellTone.Success : TableCellTone.Default;
    public TableCellTone AttentionBasesTone => AttentionBasesCount > 0 ? TableCellTone.Critical : TableCellTone.Default;
    public string TotalArchiveSizeText => BackupCommandBuilder.FormatByteSize(
        allHistory.Where(static e => e.Status == BackupRunStatus.Succeeded && e.Trigger != "Восстановление")
            .Sum(static e => e.TotalSizeBytes));

    public string HistoryAllLabel => $"Все ({allHistory.Count})";
    public string HistoryOkLabel => $"Успешно ({allHistory.Count(static e => e.Status == BackupRunStatus.Succeeded)})";
    public string HistoryErrorLabel => $"С ошибками ({allHistory.Count(static e => e.Status == BackupRunStatus.Failed)})";
    public string HistoryVerifiedLabel => $"Проверенные ({allHistory.Count(static e => e.IsVerified)})";

    public string BasesEmptyStateText => infobasesViewModel.Connections.Count == 0
        ? "Добавьте сервер 1С в разделе «Информационные базы» или «Службы», чтобы выполнять резервное копирование."
        : TotalBasesCount == 0
            ? "Нажмите «Обновить», чтобы загрузить список информационных баз подключённых серверов."
            : "По выбранным фильтрам информационные базы не найдены.";

    public string HistoryEmptyStateText => allHistory.Count == 0
        ? "Журнал резервного копирования пока пуст. Запустите первую копию на вкладке «Базы и запуск» или из раздела «Информационные базы»."
        : "Записи журнала по выбранным фильтрам не найдены.";

    public string FooterSummaryText => IsBasesTabSelected
        ? $"Показано баз: {InfobaseRows.Count} из {TotalBasesCount}. Параметры СУБД подставляются из rac infobase info, пароли шифруются в Windows DPAPI."
        : IsHistoryTabSelected
            ? $"Журнал: {historyStore.HistoryFilePath} (все пароли замаскированы). Записей: {HistoryRows.Count}."
            : "Настройки сохраняются в settings.json. Пароли СУБД хранятся отдельно в Windows DPAPI (CurrentUser).";

    public void AttachUiDispatcher(Action<Action> dispatch)
    {
        uiDispatch = dispatch ?? (static action => action());
    }

    public async Task ActivateAsync()
    {
        ReloadHistoryFromStore();
        LoadSettingsIntoProperties(settingsStore.Current);
        if (!isActivated)
        {
            isActivated = true;
            _ = RediscoverToolsAsync();
        }
        await infobasesViewModel.ActivateAsync();
        RebuildBaseRows();
    }

    public async Task RefreshAllAsync()
    {
        ReloadHistoryFromStore();
        await Task.WhenAll(infobasesViewModel.RefreshAsync(), RediscoverToolsAsync());
        RebuildBaseRows();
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

    public void SelectBaseByScope(BackupNavigationRequest request)
    {
        if (request.OpenHistory)
        {
            SelectedTabTag = HistoryTabTag;
        }
        else
        {
            SelectedTabTag = BasesTabTag;
        }

        if (!string.IsNullOrWhiteSpace(request.InfobaseUuid))
        {
            var match = InfobaseRows.FirstOrDefault(r =>
                (request.ServerId is null || r.Row.Profile.Id == request.ServerId)
                && (string.IsNullOrWhiteSpace(request.ClusterUuid) || ServerScopeFilterViewModel.UuidEquals(r.Row.Cluster.Uuid, request.ClusterUuid))
                && ServerScopeFilterViewModel.UuidEquals(r.Row.Infobase.Uuid, request.InfobaseUuid));
            if (match is not null)
                SelectedBase = match;
        }
    }

    public void ShowMessage(string text, InfoBarSeverity severity)
    {
        MessageSeverity = severity;
        Message = text;
    }

    public async Task<BackupHistoryEntry> RunBackupAsync(BackupExecutionRequest request)
    {
        if (IsRunActive)
            throw new InvalidOperationException("Другая операция резервного копирования уже выполняется.");

        activeRunCts?.Dispose();
        activeRunCts = new CancellationTokenSource();
        var ct = activeRunCts.Token;

        uiDispatch(() =>
        {
            IsRunActive = true;
            HasRunResultBanner = false;
            ActiveRunTitle = $"Резервная копия: {request.Infobase.NameText}";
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
                    ActiveRunTitle = $"Готово: {entry.InfobaseName}";
                    ActiveRunStepText = entry.TotalSizeBytes > 0
                        ? $"{entry.StatusSummary} · {BackupCommandBuilder.FormatByteSize(entry.TotalSizeBytes)}"
                        : entry.StatusSummary;
                    ActiveRunSeverity = InfoBarSeverity.Success;
                    break;
                case BackupRunStatus.Cancelled:
                    ActiveRunTitle = $"Отменено: {entry.InfobaseName}";
                    ActiveRunStepText = entry.StatusSummary;
                    ActiveRunSeverity = InfoBarSeverity.Warning;
                    break;
                default:
                    ActiveRunTitle = $"Ошибка: {entry.InfobaseName}";
                    ActiveRunStepText = entry.StatusSummary;
                    ActiveRunSeverity = InfoBarSeverity.Error;
                    break;
            }

            ReloadHistoryFromStore();
            RebuildBaseRows();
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
        });

        return entry;
    }

    public async Task<BackupVerificationResult?> VerifySelectedHistoryAsync(BackupDatabaseAuth? msSqlAuth = null)
    {
        if (SelectedHistory is not { HasPrimaryArtifact: true } row || IsVerifying || IsRunActive)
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
        ShowMessage($"Запись журнала для «{row.InfobaseName}» удалена (файлы на диске не затронуты).", InfoBarSeverity.Informational);
    }

    public void SaveBackupSettings()
    {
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
            BackupCommandTimeoutMinutes = SettingTimeoutMinutes
        });
        LoadSettingsIntoProperties(updated);
        _ = RediscoverToolsAsync();
        ShowMessage("Настройки резервного копирования сохранены.", InfoBarSeverity.Success);
    }

    [RelayCommand(CanExecute = nameof(CanCancelActiveRun))]
    private void CancelActiveRun()
    {
        var cts = activeRunCts;
        if (cts is null || cts.IsCancellationRequested) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        ActiveRunStepText = "Отмена операции (безопасное снятие блокировок)…";
        CancelActiveRunCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void DismissActiveRun()
    {
        if (IsRunActive) return;
        HasRunResultBanner = false;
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

    public async Task LoadSelectedBaseDetailsAsync(bool forceRefresh = false)
    {
        detailsCts?.Cancel();
        detailsCts?.Dispose();
        detailsCts = null;

        if (SelectedBase is not { } selected)
        {
            SelectedBaseDetails = null;
            BaseDetailsError = null;
            IsLoadingBaseDetails = false;
            return;
        }

        if (!forceRefresh && selected.Row.KnownDetails is { HasDetailedInfo: true } cached)
        {
            SelectedBaseDetails = cached;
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
                RebuildBaseRows();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && SelectedBase?.InfobaseKey == selected.InfobaseKey)
            {
                SelectedBaseDetails = null;
                BaseDetailsError = ex.Message;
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
        ActiveRunSteps.Clear();
        foreach (var s in update.Steps) ActiveRunSteps.Add(new BackupStepRow(s));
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
    }

    public void ReloadHistoryFromStore()
    {
        allHistory.Clear();
        allHistory.AddRange(historyStore.Load());
        RebuildHistoryRows();
        NotifyKpiAndTabProperties();
    }

    private void RebuildBaseRows()
    {
        var previousKey = SelectedBase?.InfobaseKey;
        var discovered = infobasesViewModel.GetAllDiscoveredRows();

        var servers = discovered.Select(static r => r.ServerText).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(static s => s, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var keepServer = SelectedServerFilter;
        ServerFilterOptions.Clear();
        ServerFilterOptions.Add("Все серверы");
        foreach (var s in servers) ServerFilterOptions.Add(s);
        SelectedServerFilter = ServerFilterOptions.Contains(keepServer) ? keepServer : "Все серверы";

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
            InfobaseRows.Clear();
            foreach (var item in filtered) InfobaseRows.Add(item);

            // Do not auto-select the first row on initial load.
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
            if (HistoryFilterMode == "ok" && entry.Status != BackupRunStatus.Succeeded) continue;
            if (HistoryFilterMode == "error" && entry.Status != BackupRunStatus.Failed) continue;
            if (HistoryFilterMode == "verified" && !entry.IsVerified) continue;
            if (!string.IsNullOrEmpty(search)
                && !entry.InfobaseName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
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
            HistoryRows.Clear();
            foreach (var row in filteredHistory) HistoryRows.Add(row);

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
        OnPropertyChanged(nameof(BasesTabText));
        OnPropertyChanged(nameof(HistoryTabText));
        OnPropertyChanged(nameof(TotalBasesCount));
        OnPropertyChanged(nameof(BackedUp24hCount));
        OnPropertyChanged(nameof(BackedUp24hTone));
        OnPropertyChanged(nameof(AttentionBasesCount));
        OnPropertyChanged(nameof(AttentionBasesTone));
        OnPropertyChanged(nameof(VerifiedHistoryCount));
        OnPropertyChanged(nameof(TotalArchiveSizeText));
        OnPropertyChanged(nameof(HistoryAllLabel));
        OnPropertyChanged(nameof(HistoryOkLabel));
        OnPropertyChanged(nameof(HistoryErrorLabel));
        OnPropertyChanged(nameof(HistoryVerifiedLabel));
        OnPropertyChanged(nameof(BasesEmptyStateText));
        OnPropertyChanged(nameof(HistoryEmptyStateText));
        OnPropertyChanged(nameof(FooterSummaryText));
        OnPropertyChanged(nameof(CanRestoreSelectedBase));
    }

    private void InfobasesViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InfobasesPageViewModel.IsUpdating) or nameof(InfobasesPageViewModel.Status))
        {
            OnPropertyChanged(nameof(IsUpdating));
            Status = $"SQL-бэкапы (MS SQL / PostgreSQL) и выгрузки .dt через ibcmd · {infobasesViewModel.Status}";
        }
    }

    partial void OnSelectedTabTagChanged(string value) => OnPropertyChanged(nameof(FooterSummaryText));
    partial void OnSelectedServerFilterChanged(string value) => RebuildBaseRows();
    partial void OnSelectedDbmsFilterChanged(string value) => RebuildBaseRows();
    partial void OnSelectedStatusFilterChanged(string value) => RebuildBaseRows();
    partial void OnBaseSearchTextChanged(string value) => RebuildBaseRows();
    partial void OnHistorySearchTextChanged(string value) => RebuildHistoryRows();
    partial void OnHistoryFilterModeChanged(string value) => RebuildHistoryRows();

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
        SelectedHistorySteps.Clear();
        if (value is not null)
        {
            foreach (var step in value.Entry.Steps)
                SelectedHistorySteps.Add(new BackupStepRow(step));
        }
        else if (!restoringSelection)
        {
            IsHistoryDetailsPaneOpen = false;
        }
    }

    partial void OnIsHistoryDetailsPaneOpenChanged(bool value)
    {
        if (value && SelectedHistory is null)
            IsHistoryDetailsPaneOpen = false;
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref activeRunCts, null)?.Dispose();
        Interlocked.Exchange(ref detailsCts, null)?.Dispose();
    }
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
}

public sealed record BackupHistoryRow(BackupHistoryEntry Entry)
{
    public string TimeText => Entry.StartedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
    public string InfobaseName => Entry.InfobaseName;
    public string ServerName => Entry.ServerName;
    public string SubtitleText => $"{TimeText} · {Entry.Trigger} · {DurationText}";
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
    public string AllArtifactsText => Entry.Artifacts.Count == 0
        ? "Файлы не созданы"
        : string.Join(Environment.NewLine, Entry.Artifacts.Select(static a => $"{a.FormatLabel}: {a.FilePath} ({a.SizeText})"));
    public string LogText => string.IsNullOrWhiteSpace(Entry.LogText) ? "Журнал пуст." : Entry.LogText;
    public string VerificationSummaryText => string.IsNullOrWhiteSpace(Entry.VerificationSummary) ? "-" : Entry.VerificationSummary;

    public override string ToString() => $"{InfobaseName} · {TimeText} · {StatusText}";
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
