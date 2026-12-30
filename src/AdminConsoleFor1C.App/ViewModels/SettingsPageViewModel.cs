using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;
using AdminConsoleFor1C.Infrastructure.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed record PlatformDirectoryItemViewModel(string Path, bool Exists)
{
    public string StatusText => Exists ? "Каталог доступен" : "Каталог не найден";
    public Visibility OpenButtonVisibility => Exists ? Visibility.Visible : Visibility.Collapsed;
}

public sealed partial class SettingsPageViewModel : ObservableObject
{
    private readonly IAppSettingsStore settingsStore;
    private readonly AppUpdateCoordinator updateCoordinator;
    private readonly RollingFileLogger logger;
    private bool suppressPersist;
    private bool attached;

    public SettingsPageViewModel(
        IAppSettingsStore settingsStore,
        AppUpdateCoordinator updateCoordinator,
        RollingFileLogger logger)
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.updateCoordinator = updateCoordinator ?? throw new ArgumentNullException(nameof(updateCoordinator));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        SyncFromStore();
    }

    internal AppUpdateCoordinator UpdateCoordinator => updateCoordinator;

    public void Attach()
    {
        if (attached) return;
        attached = true;
        updateCoordinator.PropertyChanged += UpdateCoordinator_PropertyChanged;
        NotifyUpdatePropertiesChanged();
    }

    public void Detach()
    {
        if (!attached) return;
        attached = false;
        updateCoordinator.PropertyChanged -= UpdateCoordinator_PropertyChanged;
    }

    public IReadOnlyList<string> ThemeOptions { get; } =
    [
        "Системная",
        "Светлая",
        "Тёмная"
    ];

    public ObservableCollection<PlatformDirectoryItemViewModel> AdditionalDirectories { get; } = [];

    public string LogsDirectoryPath => logger.LogDirectory;
    public string SettingsFilePath => settingsStore.SettingsFilePath;
    public string SettingsDirectoryPath => Path.GetDirectoryName(settingsStore.SettingsFilePath) ?? settingsStore.SettingsFilePath;
    public string VersionText => $"Версия {ApplicationVersion.DisplayVersion}";
    public string AboutDescription => "Обзор, кластеры, базы, резервные копии, сеансы, лицензии, службы и процессы 1С · Лицензия MIT";

    [ObservableProperty]
    public partial int SelectedThemeIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeoutsSummaryText))]
    public partial int DataAutoRefreshIntervalSeconds { get; set; } = AppSettings.DefaultDataAutoRefreshSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeoutsSummaryText))]
    public partial int ProcessesAutoRefreshIntervalSeconds { get; set; } = AppSettings.DefaultProcessesAutoRefreshSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeoutsSummaryText))]
    public partial int RasStartupTimeoutSeconds { get; set; } = AppSettings.DefaultRasStartupTimeoutSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeoutsSummaryText))]
    public partial int RacCommandTimeoutSeconds { get; set; } = AppSettings.DefaultRacCommandTimeoutSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeoutsSummaryText))]
    public partial int RacCreateInfobaseTimeoutSeconds { get; set; } = AppSettings.DefaultRacCreateInfobaseTimeoutSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeoutsSummaryText))]
    public partial int RasPoolIdleTtlMinutes { get; set; } = AppSettings.DefaultRasPoolIdleTtlMinutes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadWarning))]
    [NotifyPropertyChangedFor(nameof(LoadWarningVisibility))]
    public partial string? LoadWarningText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    [NotifyPropertyChangedFor(nameof(StatusMessageVisibility))]
    public partial string? StatusMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity StatusSeverity { get; set; } = InfoBarSeverity.Informational;

    [ObservableProperty]
    public partial bool AutoCheckUpdatesOnStartup { get; set; } = true;

    public bool HasLoadWarning => !string.IsNullOrWhiteSpace(LoadWarningText);
    public Visibility LoadWarningVisibility => HasLoadWarning ? Visibility.Visible : Visibility.Collapsed;

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public Visibility StatusMessageVisibility => HasStatusMessage ? Visibility.Visible : Visibility.Collapsed;

    public bool HasAdditionalDirectories => AdditionalDirectories.Count > 0;
    public Visibility AdditionalDirectoriesVisibility => HasAdditionalDirectories ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyDirectoriesVisibility => HasAdditionalDirectories ? Visibility.Collapsed : Visibility.Visible;

    public bool IsCheckingUpdates => updateCoordinator.IsChecking;
    public bool CanCheckUpdates => updateCoordinator.CanCheckUpdates;
    public bool CanCancelUpdate => updateCoordinator.CanCancel;
    public string UpdateStatusText => updateCoordinator.StatusText;
    public string? UpdateReleaseUrl => updateCoordinator.ReleaseUrl;
    public string UpdateReleaseLinkText => updateCoordinator.ReleaseLinkText;
    public bool HasUpdateReleaseLink => updateCoordinator.HasReleaseLink;
    public double UpdateProgressPercent => updateCoordinator.ProgressPercent;
    public bool IsUpdateProgressIndeterminate => (updateCoordinator.IsDownloadingOrPreparing || updateCoordinator.Stage == AppUpdateStage.Launching)
        && (updateCoordinator.Stage == AppUpdateStage.Launching || updateCoordinator.IsProgressIndeterminate);
    public bool ShowInstallUpdateButton => !updateCoordinator.IsBusy
        && (updateCoordinator.CanInstallPreparedUpdate || updateCoordinator.CanDownloadAndInstall || updateCoordinator.CanRetryDownload);
    public string InstallUpdateButtonText => updateCoordinator.CanInstallPreparedUpdate
        ? "Установить и перезапустить"
        : updateCoordinator.CanRetryDownload
            ? "Повторить загрузку"
            : "Скачать и установить";
    public string CheckUpdatesButtonText => ShowInstallUpdateButton ? "Проверить" : "Проверить обновления";
    public Visibility UpdateCheckProgressVisibility => updateCoordinator.IsChecking ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UpdateDownloadProgressVisibility => (updateCoordinator.IsDownloadingOrPreparing || updateCoordinator.Stage == AppUpdateStage.Launching)
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility UpdateReleaseLinkVisibility => HasUpdateReleaseLink ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InstallUpdateButtonVisibility => ShowInstallUpdateButton ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CancelUpdateButtonVisibility => updateCoordinator.CanCancel ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CheckUpdatesButtonVisibility => !updateCoordinator.IsBusy ? Visibility.Visible : Visibility.Collapsed;

    public string TimeoutsSummaryText =>
        $"Запуск RAS: {RasStartupTimeoutSeconds} с · rac: {RacCommandTimeoutSeconds} с · создание ИБ: {RacCreateInfobaseTimeoutSeconds} с · пул: {RasPoolIdleTtlMinutes} мин";

    public string DirectoriesSummaryText => AdditionalDirectories.Count == 0
        ? "По умолчанию сканируются Program Files\\1cv8, Program Files (x86)\\1cv8 и PATH. Можно указать корневую папку 1cv8, каталог версии или bin."
        : $"Добавлено каталогов: {AdditionalDirectories.Count}. Они сканируются вместе со стандартными путями Program Files\\1cv8 и PATH.";

    public void SyncFromStore()
    {
        suppressPersist = true;
        try
        {
            var current = settingsStore.Current;
            SelectedThemeIndex = current.Theme switch
            {
                AppThemePreference.Light => 1,
                AppThemePreference.Dark => 2,
                _ => 0
            };
            DataAutoRefreshIntervalSeconds = current.DataAutoRefreshIntervalSeconds;
            ProcessesAutoRefreshIntervalSeconds = current.ProcessesAutoRefreshIntervalSeconds;
            RasStartupTimeoutSeconds = current.RasStartupTimeoutSeconds;
            RacCommandTimeoutSeconds = current.RacCommandTimeoutSeconds;
            RacCreateInfobaseTimeoutSeconds = current.RacCreateInfobaseTimeoutSeconds;
            RasPoolIdleTtlMinutes = current.RasPoolIdleTtlMinutes;
            AutoCheckUpdatesOnStartup = current.AutoCheckUpdatesOnStartup;
            LoadWarningText = settingsStore.LastLoadWarning;
            RebuildDirectories(current.AdditionalPlatformDirectories);
        }
        finally
        {
            suppressPersist = false;
        }
        updateCoordinator.RefreshIdleStatus();
        NotifyUpdatePropertiesChanged();
    }

    public void RefreshDirectoryStatus()
    {
        RebuildDirectories(settingsStore.Current.AdditionalPlatformDirectories);
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        if (suppressPersist) return;
        var theme = value switch
        {
            1 => AppThemePreference.Light,
            2 => AppThemePreference.Dark,
            _ => AppThemePreference.System
        };
        PersistUpdate(s => s with { Theme = theme });
    }

    partial void OnAutoCheckUpdatesOnStartupChanged(bool value)
    {
        if (suppressPersist) return;
        PersistUpdate(s => s with { AutoCheckUpdatesOnStartup = value });
        updateCoordinator.RefreshIdleStatus();
    }

    public int ApplyDataAutoRefresh(double rawValue)
    {
        var clamped = NormalizeNumericInput(rawValue, DataAutoRefreshIntervalSeconds, AppSettings.MinDataAutoRefreshSeconds, AppSettings.MaxAutoRefreshSeconds);
        DataAutoRefreshIntervalSeconds = clamped;
        PersistUpdate(s => s with { DataAutoRefreshIntervalSeconds = clamped });
        return clamped;
    }

    public int ApplyProcessesAutoRefresh(double rawValue)
    {
        var clamped = NormalizeNumericInput(rawValue, ProcessesAutoRefreshIntervalSeconds, AppSettings.MinProcessesAutoRefreshSeconds, AppSettings.MaxAutoRefreshSeconds);
        ProcessesAutoRefreshIntervalSeconds = clamped;
        PersistUpdate(s => s with { ProcessesAutoRefreshIntervalSeconds = clamped });
        return clamped;
    }

    public int ApplyRasStartupTimeout(double rawValue)
    {
        var clamped = NormalizeNumericInput(rawValue, RasStartupTimeoutSeconds, AppSettings.MinRasStartupTimeoutSeconds, AppSettings.MaxRasStartupTimeoutSeconds);
        RasStartupTimeoutSeconds = clamped;
        PersistUpdate(s => s with { RasStartupTimeoutSeconds = clamped });
        return clamped;
    }

    public int ApplyRacCommandTimeout(double rawValue)
    {
        var clamped = NormalizeNumericInput(rawValue, RacCommandTimeoutSeconds, AppSettings.MinRacCommandTimeoutSeconds, AppSettings.MaxRacCommandTimeoutSeconds);
        RacCommandTimeoutSeconds = clamped;
        PersistUpdate(s => s with { RacCommandTimeoutSeconds = clamped });
        return clamped;
    }

    public int ApplyRacCreateInfobaseTimeout(double rawValue)
    {
        var clamped = NormalizeNumericInput(rawValue, RacCreateInfobaseTimeoutSeconds, AppSettings.MinRacCreateInfobaseTimeoutSeconds, AppSettings.MaxRacCreateInfobaseTimeoutSeconds);
        RacCreateInfobaseTimeoutSeconds = clamped;
        PersistUpdate(s => s with { RacCreateInfobaseTimeoutSeconds = clamped });
        return clamped;
    }

    public int ApplyRasPoolIdleTtl(double rawValue)
    {
        var clamped = NormalizeNumericInput(rawValue, RasPoolIdleTtlMinutes, AppSettings.MinRasPoolIdleTtlMinutes, AppSettings.MaxRasPoolIdleTtlMinutes);
        RasPoolIdleTtlMinutes = clamped;
        PersistUpdate(s => s with { RasPoolIdleTtlMinutes = clamped });
        return clamped;
    }

    public void AddPlatformDirectory(string? rawPath)
    {
        var normalizedDirectories = AppSettings.NormalizeDirectories([rawPath ?? string.Empty]);
        var normalized = normalizedDirectories.Count > 0 ? normalizedDirectories[0] : null;
        if (string.IsNullOrWhiteSpace(normalized))
        {
            ShowStatus("Укажите корректный путь к каталогу.", InfoBarSeverity.Warning);
            return;
        }

        if (settingsStore.Current.AdditionalPlatformDirectories.Any(d => string.Equals(d, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            ShowStatus($"Каталог «{normalized}» уже добавлен.", InfoBarSeverity.Informational);
            return;
        }

        var updated = PersistUpdate(s => s with
        {
            AdditionalPlatformDirectories = s.AdditionalPlatformDirectories.Append(normalized).ToArray()
        });
        RebuildDirectories(updated.AdditionalPlatformDirectories);
        ShowStatus($"Каталог «{normalized}» добавлен. Новые пути учтутся при следующем обновлении служб и подключений.", InfoBarSeverity.Success);
    }

    public void RemovePlatformDirectory(string path)
    {
        var updated = PersistUpdate(s => s with
        {
            AdditionalPlatformDirectories = s.AdditionalPlatformDirectories
                .Where(d => !string.Equals(d, path, StringComparison.OrdinalIgnoreCase))
                .ToArray()
        });
        RebuildDirectories(updated.AdditionalPlatformDirectories);
    }

    public void ResetToDefaults()
    {
        var defaults = new AppSettings();
        PersistUpdate(s => defaults with
        {
            LastSectionTag = s.LastSectionTag,
            WindowPlacement = s.WindowPlacement
        });
        settingsStore.ClearLoadWarning();
        SyncFromStore();
        ShowStatus("Настройки сброшены по умолчанию. Сохранённые подключения и пароли не изменены.", InfoBarSeverity.Success);
    }

    public void OpenLogsDirectory()
    {
        try
        {
            Directory.CreateDirectory(LogsDirectoryPath);
            OpenShellTarget(LogsDirectoryPath, "каталог логов");
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось открыть каталог логов «{LogsDirectoryPath}»: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    public void OpenSettingsDirectory()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectoryPath);
            OpenShellTarget(SettingsDirectoryPath, "каталог настроек");
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось открыть каталог настроек «{SettingsDirectoryPath}»: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    public void OpenDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            ShowStatus($"Каталог не найден: {path}", InfoBarSeverity.Warning);
            RefreshDirectoryStatus();
            return;
        }
        OpenShellTarget(path, "каталог");
    }

    public void OpenExternalUrl(string? url)
    {
        if (!AdminDialogHelpers.TryOpenHttpsUrl(url, out var error))
            ShowStatus(error ?? "Некорректная ссылка для открытия.", InfoBarSeverity.Warning);
    }

    [RelayCommand(CanExecute = nameof(CanCheckUpdates))]
    public Task CheckUpdatesAsync()
        => updateCoordinator.CheckForUpdatesAsync(isAutomatic: false);

    public Task DownloadUpdateAsync()
        => updateCoordinator.DownloadAndPrepareAsync();

    [RelayCommand(CanExecute = nameof(CanCancelUpdate))]
    public void CancelUpdate()
        => updateCoordinator.CancelActiveOperation();

    public bool CancelUpdateOperation()
        => updateCoordinator.CancelActiveOperation();

    private void UpdateCoordinator_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppUpdateCoordinator.StatusText):
                OnPropertyChanged(nameof(UpdateStatusText));
                break;
            case nameof(AppUpdateCoordinator.ProgressPercent):
                OnPropertyChanged(nameof(UpdateProgressPercent));
                break;
            case nameof(AppUpdateCoordinator.IsProgressIndeterminate):
                OnPropertyChanged(nameof(IsUpdateProgressIndeterminate));
                break;
            case null or "" or nameof(AppUpdateCoordinator.Stage) or nameof(AppUpdateCoordinator.AvailableRelease) or nameof(AppUpdateCoordinator.PreparedUpdate):
                NotifyUpdatePropertiesChanged();
                break;
        }
    }

    private void NotifyUpdatePropertiesChanged()
    {
        OnPropertyChanged(nameof(IsCheckingUpdates));
        OnPropertyChanged(nameof(CanCheckUpdates));
        OnPropertyChanged(nameof(CanCancelUpdate));
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(UpdateReleaseUrl));
        OnPropertyChanged(nameof(UpdateReleaseLinkText));
        OnPropertyChanged(nameof(HasUpdateReleaseLink));
        OnPropertyChanged(nameof(UpdateProgressPercent));
        OnPropertyChanged(nameof(IsUpdateProgressIndeterminate));
        OnPropertyChanged(nameof(ShowInstallUpdateButton));
        OnPropertyChanged(nameof(InstallUpdateButtonText));
        OnPropertyChanged(nameof(CheckUpdatesButtonText));
        OnPropertyChanged(nameof(UpdateCheckProgressVisibility));
        OnPropertyChanged(nameof(UpdateDownloadProgressVisibility));
        OnPropertyChanged(nameof(UpdateReleaseLinkVisibility));
        OnPropertyChanged(nameof(InstallUpdateButtonVisibility));
        OnPropertyChanged(nameof(CancelUpdateButtonVisibility));
        OnPropertyChanged(nameof(CheckUpdatesButtonVisibility));
        CheckUpdatesCommand.NotifyCanExecuteChanged();
        CancelUpdateCommand.NotifyCanExecuteChanged();
    }

    public void ShowStatus(string message, InfoBarSeverity severity)
    {
        StatusSeverity = severity;
        StatusMessage = message;
    }

    public void ClearStatus() => StatusMessage = null;

    public void DismissLoadWarning()
    {
        LoadWarningText = null;
        settingsStore.ClearLoadWarning();
    }

    private AppSettings PersistUpdate(Func<AppSettings, AppSettings> updater)
    {
        if (suppressPersist) return settingsStore.Current;
        try
        {
            var updated = settingsStore.Update(updater);
            LoadWarningText = settingsStore.LastLoadWarning;
            return updated;
        }
        catch (Exception ex)
        {
            logger.Error("Settings", "Failed to save application settings.", ex);
            ShowStatus($"Не удалось сохранить настройки: {ex.Message}", InfoBarSeverity.Error);
            return settingsStore.Current;
        }
    }

    private void RebuildDirectories(IReadOnlyList<string> directories)
    {
        AdditionalDirectories.Clear();
        foreach (var dir in directories)
        {
            var exists = false;
            try { exists = Directory.Exists(dir); }
            catch (Exception) { }
            AdditionalDirectories.Add(new PlatformDirectoryItemViewModel(dir, exists));
        }
        OnPropertyChanged(nameof(HasAdditionalDirectories));
        OnPropertyChanged(nameof(AdditionalDirectoriesVisibility));
        OnPropertyChanged(nameof(EmptyDirectoriesVisibility));
        OnPropertyChanged(nameof(DirectoriesSummaryText));
    }

    private static int NormalizeNumericInput(double rawValue, int fallback, int min, int max)
        => double.IsFinite(rawValue) ? (int)Math.Clamp(Math.Round(rawValue), min, max) : fallback;

    private void OpenShellTarget(string target, string label)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось открыть {label}: {ex.Message}", InfoBarSeverity.Error);
        }
    }
}
