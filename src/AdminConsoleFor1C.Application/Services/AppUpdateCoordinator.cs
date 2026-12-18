using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Application.Services;

public sealed class AppUpdateCoordinator : INotifyPropertyChanged, IDisposable
{
    public static readonly TimeSpan DefaultAutoCheckInterval = TimeSpan.FromHours(4);
    public static readonly TimeSpan DefaultStartupDelay = TimeSpan.FromSeconds(3);

    private readonly IGitHubReleaseChecker releaseChecker;
    private readonly IAppUpdater updater;
    private readonly IAppSettingsStore settingsStore;
    private readonly Version? currentVersion;
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan autoCheckInterval;
    private readonly TimeSpan startupDelay;
    private readonly Action<string>? onInfo;
    private readonly Action<string>? onWarning;

    private CancellationTokenSource? startupCts;
    private CancellationTokenSource? activeCts;
    private Action<Action> dispatchToUi = static action => action();
    private bool startupInitialized;
    private bool disposed;
    private bool bannerDismissed;
    private bool isBannerError;
    private Version? lastNotifiedVersion;

    private AppUpdateStage stage = AppUpdateStage.Idle;
    private GitHubReleaseInfo? availableRelease;
    private AppUpdateAssetSelection? availableSelection;
    private PreparedAppUpdate? preparedUpdate;
    private string statusText = string.Empty;
    private double progressPercent;
    private bool isProgressIndeterminate = true;

    public AppUpdateCoordinator(
        IGitHubReleaseChecker releaseChecker,
        IAppUpdater updater,
        IAppSettingsStore settingsStore,
        Version? currentVersion,
        TimeProvider? timeProvider = null,
        TimeSpan? autoCheckInterval = null,
        TimeSpan? startupDelay = null,
        Action<string>? onInfo = null,
        Action<string>? onWarning = null)
    {
        this.releaseChecker = releaseChecker ?? throw new ArgumentNullException(nameof(releaseChecker));
        this.updater = updater ?? throw new ArgumentNullException(nameof(updater));
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.currentVersion = currentVersion;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.autoCheckInterval = autoCheckInterval ?? DefaultAutoCheckInterval;
        this.startupDelay = startupDelay ?? DefaultStartupDelay;
        this.onInfo = onInfo;
        this.onWarning = onWarning;
        statusText = BuildIdleStatusText();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler<PreparedAppUpdate>? ReadyToInstallFromUserAction;

    public AppInstallKind InstallKind => updater.InstallKind;
    public string ApplicationDirectory => updater.ApplicationDirectory;
    public Version? CurrentVersion => currentVersion;

    public AppUpdateStage Stage
    {
        get => stage;
        private set
        {
            if (stage == value) return;
            stage = value;
            NotifyStateChanged();
        }
    }

    public GitHubReleaseInfo? AvailableRelease
    {
        get => availableRelease;
        private set
        {
            if (Equals(availableRelease, value)) return;
            availableRelease = value;
            NotifyStateChanged();
        }
    }

    public AppUpdateAssetSelection? AvailableSelection
    {
        get => availableSelection;
        private set
        {
            if (Equals(availableSelection, value)) return;
            availableSelection = value;
            NotifyStateChanged();
        }
    }

    public PreparedAppUpdate? PreparedUpdate
    {
        get => preparedUpdate;
        private set
        {
            if (Equals(preparedUpdate, value)) return;
            preparedUpdate = value;
            NotifyStateChanged();
        }
    }

    public string StatusText
    {
        get => statusText;
        private set
        {
            if (string.Equals(statusText, value, StringComparison.Ordinal)) return;
            statusText = value;
            OnPropertyChanged();
            if (stage is not (AppUpdateStage.UpdateAvailable or AppUpdateStage.ReadyToInstall))
                OnPropertyChanged(nameof(BannerMessage));
        }
    }

    public double ProgressPercent
    {
        get => progressPercent;
        private set
        {
            if (Math.Abs(progressPercent - value) < 0.1) return;
            progressPercent = value;
            OnPropertyChanged();
        }
    }

    public bool IsProgressIndeterminate
    {
        get => isProgressIndeterminate;
        private set
        {
            if (isProgressIndeterminate == value) return;
            isProgressIndeterminate = value;
            OnPropertyChanged();
        }
    }

    public bool IsChecking => Stage == AppUpdateStage.Checking;
    public bool IsDownloadingOrPreparing => Stage is AppUpdateStage.Downloading or AppUpdateStage.Verifying or AppUpdateStage.Preparing;
    public bool IsBusy => IsChecking || IsDownloadingOrPreparing || Stage == AppUpdateStage.Launching;
    public bool IsReadyToInstall => Stage == AppUpdateStage.ReadyToInstall && PreparedUpdate is not null;
    public bool CanInstallPreparedUpdate => !IsBusy
        && PreparedUpdate is not null
        && (Stage == AppUpdateStage.ReadyToInstall || (Stage == AppUpdateStage.Error && !isBannerError));
    public bool CanCheckUpdates => !IsBusy;
    public bool CanCancel => IsChecking || IsDownloadingOrPreparing;
    public bool IsAutoInstallSupported => AvailableSelection is { CanVerifyChecksum: true };
    public bool CanDownloadAndInstall => (Stage == AppUpdateStage.UpdateAvailable
            || (Stage == AppUpdateStage.Error && !isBannerError))
        && AvailableRelease is not null
        && IsAutoInstallSupported
        && !IsBusy;
    public bool CanRetryDownload => Stage == AppUpdateStage.Error
        && isBannerError
        && AvailableRelease is not null
        && IsAutoInstallSupported
        && !IsBusy;
    public bool HasReleaseLink => !string.IsNullOrWhiteSpace(AvailableRelease?.ReleaseUrl);
    public string? ReleaseUrl => AvailableRelease?.ReleaseUrl;
    public string ReleaseLinkText => AvailableRelease is { } rel ? $"Релиз {rel.TagName}" : "Открыть релиз";
    public bool HasUpdateBadge => Stage is AppUpdateStage.UpdateAvailable or AppUpdateStage.ReadyToInstall;
    public bool CanDismissBanner => !IsDownloadingOrPreparing && Stage != AppUpdateStage.Launching;

    public bool IsBannerVisible
    {
        get
        {
            if (bannerDismissed)
                return false;

            return Stage switch
            {
                AppUpdateStage.UpdateAvailable => true,
                AppUpdateStage.Downloading => true,
                AppUpdateStage.Verifying => true,
                AppUpdateStage.Preparing => true,
                AppUpdateStage.ReadyToInstall => PreparedUpdate is not null,
                AppUpdateStage.Launching => true,
                AppUpdateStage.Error => isBannerError,
                _ => false
            };
        }
    }

    public string InstallModeLabel => InstallKind switch
    {
        AppInstallKind.Installer => "Установленная версия",
        AppInstallKind.Portable => "Портативная версия",
        AppInstallKind.Packaged => "Пакет MSIX",
        _ => "Режим не определён"
    };

    public string BannerMessage => Stage switch
    {
        AppUpdateStage.UpdateAvailable => BuildBannerAvailableMessage(),
        AppUpdateStage.ReadyToInstall => "Файл загружен и проверен по SHA-256.",
        _ => StatusText
    };

    public string BannerTitle
    {
        get
        {
            var version = AvailableRelease is { } rel ? ReleaseVersionParser.FormatShort(rel.Version) : string.Empty;
            return Stage switch
            {
                AppUpdateStage.UpdateAvailable => string.IsNullOrEmpty(version) ? "Доступно обновление" : $"Доступно обновление {version}",
                AppUpdateStage.Downloading => string.IsNullOrEmpty(version) ? "Загрузка обновления" : $"Загрузка обновления {version}",
                AppUpdateStage.Verifying => "Проверка контрольной суммы",
                AppUpdateStage.Preparing => "Подготовка обновления",
                AppUpdateStage.ReadyToInstall => string.IsNullOrEmpty(version) ? "Обновление готово к установке" : $"Обновление {version} готово к установке",
                AppUpdateStage.Launching => "Запуск установки",
                AppUpdateStage.Error => "Не удалось обновить приложение",
                _ => string.Empty
            };
        }
    }

    public string? BannerActionText => Stage switch
    {
        AppUpdateStage.UpdateAvailable when IsAutoInstallSupported => "Скачать и установить",
        AppUpdateStage.UpdateAvailable when HasReleaseLink => "Открыть релиз",
        AppUpdateStage.Downloading or AppUpdateStage.Verifying or AppUpdateStage.Preparing => "Отмена",
        AppUpdateStage.ReadyToInstall => "Установить и перезапустить",
        AppUpdateStage.Error when CanRetryDownload => "Повторить",
        AppUpdateStage.Error when HasReleaseLink => "Открыть релиз",
        _ => null
    };

    public bool IsAutoCheckDue()
    {
        var current = settingsStore.Current;
        if (!current.AutoCheckUpdatesOnStartup || currentVersion is null)
            return false;

        if (current.LastUpdateCheckUtc is not { } lastCheck)
            return true;

        var elapsed = timeProvider.GetUtcNow() - lastCheck;
        return elapsed >= autoCheckInterval || elapsed < TimeSpan.Zero;
    }

    public void InitializeOnStartup(Action<Action>? uiDispatcher = null)
    {
        if (disposed || startupInitialized)
            return;

        startupInitialized = true;
        if (uiDispatcher is not null)
            dispatchToUi = uiDispatcher;

        _ = Task.Run(() => updater.CleanupStaleUpdates(currentVersion));

        var pendingError = updater.ConsumePendingUpdateError();
        if (!string.IsNullOrWhiteSpace(pendingError))
        {
            isBannerError = true;
            bannerDismissed = false;
            StatusText = pendingError;
            Stage = AppUpdateStage.Error;
            onWarning?.Invoke(pendingError);
            return;
        }

        if (!IsAutoCheckDue())
        {
            RefreshIdleStatus();
            return;
        }

        var cts = new CancellationTokenSource();
        startupCts = cts;
        _ = RunDelayedAutoCheckAsync(cts.Token);
    }

    public void RefreshIdleStatus()
    {
        if (Stage is AppUpdateStage.Idle)
            StatusText = BuildIdleStatusText();
    }

    public async Task CheckForUpdatesAsync(bool isAutomatic)
    {
        if (disposed)
            return;

        if (isAutomatic && IsBusy)
            return;

        if (!isAutomatic && (IsDownloadingOrPreparing || Stage == AppUpdateStage.Launching))
            return;

        if (!isAutomatic)
        {
            CancelStartupAutoCheck();
            CancelActiveOperation();
        }

        var cts = new CancellationTokenSource();
        activeCts = cts;
        isBannerError = false;

        Stage = AppUpdateStage.Checking;
        if (!isAutomatic || AvailableRelease is null)
            StatusText = "Проверка последнего релиза на GitHub…";

        try
        {
            var result = await releaseChecker.CheckLatestAsync(currentVersion, cts.Token);
            if (cts.IsCancellationRequested || disposed || !ReferenceEquals(activeCts, cts))
                return;

            if (result.Status is GitHubReleaseCheckStatus.UpToDate or GitHubReleaseCheckStatus.UpdateAvailable or GitHubReleaseCheckStatus.NotFound)
                PersistLastCheckTimestamp();

            if (result.IsUpdateAvailable && result.LatestRelease is { } release)
            {
                var selection = AppUpdateAssetSelector.Select(release, updater.InstallKind);
                var isSamePrepared = PreparedUpdate is { } existing
                    && ReleaseVersionParser.Compare(existing.Release.Version, release.Version) == 0
                    && IsPreparedUpdatePresent(existing);

                var isNewVersion = lastNotifiedVersion is null
                    || ReleaseVersionParser.Compare(release.Version, lastNotifiedVersion) != 0;

                AvailableRelease = release;
                AvailableSelection = selection;
                lastNotifiedVersion = release.Version;

                if (!isAutomatic || isNewVersion)
                    bannerDismissed = false;

                if (isSamePrepared)
                {
                    StatusText = $"Обновление {ReleaseVersionParser.FormatShort(release.Version)} уже загружено и проверено по SHA-256.";
                    Stage = AppUpdateStage.ReadyToInstall;
                }
                else
                {
                    PreparedUpdate = null;
                    StatusText = BuildAvailableStatusText(result.Message, selection);
                    Stage = AppUpdateStage.UpdateAvailable;
                }

                onInfo?.Invoke($"Update available: {release.TagName} (mode: {updater.InstallKind}).");
                return;
            }

            if (result.Status is GitHubReleaseCheckStatus.UpToDate or GitHubReleaseCheckStatus.NotFound)
            {
                AvailableRelease = null;
                AvailableSelection = null;
                PreparedUpdate = null;
                StatusText = result.Message;
                Stage = result.Status == GitHubReleaseCheckStatus.UpToDate ? AppUpdateStage.UpToDate : AppUpdateStage.Idle;
                return;
            }

            // Error status
            onWarning?.Invoke($"Release check failed (automatic={isAutomatic}): {result.Message}");
            if (isAutomatic)
            {
                isBannerError = false;
                StatusText = $"Фоновая проверка не выполнена: {result.Message}";
                Stage = RestoreNonErrorStage();
            }
            else
            {
                isBannerError = false;
                StatusText = result.Message;
                Stage = AppUpdateStage.Error;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (disposed || !ReferenceEquals(activeCts, cts)) return;
            StatusText = "Проверка обновлений отменена.";
            Stage = RestoreNonErrorStage();
        }
        catch (Exception ex)
        {
            if (disposed || !ReferenceEquals(activeCts, cts)) return;
            onWarning?.Invoke($"Release check error (automatic={isAutomatic}): {ex.Message}");
            if (isAutomatic)
            {
                isBannerError = false;
                StatusText = $"Фоновая проверка не выполнена: {ex.Message}";
                Stage = RestoreNonErrorStage();
            }
            else
            {
                isBannerError = false;
                StatusText = $"Не удалось проверить обновления: {ex.Message}";
                Stage = AppUpdateStage.Error;
            }
        }
        finally
        {
            ReleaseActiveCts(cts);
        }
    }

    public async Task DownloadAndPrepareAsync()
    {
        if (disposed || IsBusy)
            return;

        if (AvailableRelease is not { } release || AvailableSelection is not { CanVerifyChecksum: true } selection)
            return;

        CancelStartupAutoCheck();

        if (PreparedUpdate is { } existing
            && ReleaseVersionParser.Compare(existing.Release.Version, release.Version) == 0
            && IsPreparedUpdatePresent(existing))
        {
            Stage = AppUpdateStage.ReadyToInstall;
            ReadyToInstallFromUserAction?.Invoke(this, existing);
            return;
        }

        var cts = new CancellationTokenSource();
        activeCts = cts;
        isBannerError = false;
        bannerDismissed = false;
        PreparedUpdate = null;
        ProgressPercent = 0;
        IsProgressIndeterminate = true;
        StatusText = "Подготовка загрузки обновления…";
        Stage = AppUpdateStage.Downloading;

        var progress = new InlineProgress<AppUpdateDownloadProgress>(report =>
        {
            dispatchToUi(() =>
            {
                if (!ReferenceEquals(activeCts, cts) || cts.IsCancellationRequested || disposed || !IsDownloadingOrPreparing)
                    return;
                ApplyDownloadProgress(report);
            });
        });

        try
        {
            var prepared = await updater.DownloadAndPrepareAsync(release, selection, progress, cts.Token);
            if (cts.IsCancellationRequested || disposed || !ReferenceEquals(activeCts, cts))
                return;

            PreparedUpdate = prepared;
            ProgressPercent = 100;
            IsProgressIndeterminate = false;
            bannerDismissed = false;
            StatusText = $"Обновление {ReleaseVersionParser.FormatShort(release.Version)} загружено и проверено по SHA-256.";
            Stage = AppUpdateStage.ReadyToInstall;
            onInfo?.Invoke($"Update {release.TagName} prepared at '{prepared.PackagePath}' (sha256: {prepared.Sha256}).");
            ReadyToInstallFromUserAction?.Invoke(this, prepared);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (disposed || !ReferenceEquals(activeCts, cts)) return;
            IsProgressIndeterminate = false;
            ProgressPercent = 0;
            StatusText = "Загрузка обновления отменена.";
            Stage = AppUpdateStage.UpdateAvailable;
        }
        catch (Exception ex)
        {
            if (disposed || !ReferenceEquals(activeCts, cts)) return;
            onWarning?.Invoke($"Update download/prepare failed: {ex.Message}");
            isBannerError = true;
            bannerDismissed = false;
            IsProgressIndeterminate = false;
            ProgressPercent = 0;
            StatusText = ex.Message;
            Stage = AppUpdateStage.Error;
        }
        finally
        {
            ReleaseActiveCts(cts);
        }
    }

    public async Task<AppUpdateLaunchResult> LaunchPreparedUpdateAsync(bool relaunch = true)
    {
        if (disposed || IsBusy || PreparedUpdate is not { } prepared)
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, "Подготовленное обновление недоступно.");

        isBannerError = false;
        bannerDismissed = false;
        IsProgressIndeterminate = true;
        StatusText = prepared.InstallKind == AppInstallKind.Installer
            ? "Проверка файла и запуск установщика…"
            : "Проверка файлов и запуск обновления…";
        Stage = AppUpdateStage.Launching;

        AppUpdateLaunchResult result;
        try
        {
            result = await Task.Run(() => updater.LaunchPreparedUpdate(prepared, relaunch));
        }
        catch (Exception ex)
        {
            result = new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, $"Не удалось запустить установку: {ex.Message}");
        }

        if (disposed)
            return result;

        if (result.Status == AppUpdateLaunchStatus.Launched)
        {
            onInfo?.Invoke($"Launched update {prepared.Release.TagName} ({prepared.InstallKind}).");
            StatusText = "Установка запущена. Приложение закрывается…";
            return result;
        }

        if (result.Status == AppUpdateLaunchStatus.CancelledByUser)
        {
            IsProgressIndeterminate = false;
            StatusText = "Установка отменена. Файл обновления сохранён - можно запустить установку позже.";
            Stage = AppUpdateStage.ReadyToInstall;
            return result;
        }

        onWarning?.Invoke($"Update launch failed: {result.ErrorMessage}");
        PreparedUpdate = null;
        isBannerError = true;
        bannerDismissed = false;
        IsProgressIndeterminate = false;
        StatusText = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? "Не удалось запустить установку обновления."
            : result.ErrorMessage;
        Stage = AppUpdateStage.Error;
        return result;
    }

    public bool CancelActiveOperation()
    {
        var cts = activeCts;
        if (cts is null || cts.IsCancellationRequested)
            return false;

        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        return true;
    }

    public void DismissBanner()
    {
        if (bannerDismissed)
            return;
        bannerDismissed = true;
        OnPropertyChanged(nameof(IsBannerVisible));
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        try { startupCts?.Cancel(); } catch (ObjectDisposedException) { }
        startupCts?.Dispose();
        startupCts = null;

        try { activeCts?.Cancel(); } catch (ObjectDisposedException) { }
        activeCts?.Dispose();
        activeCts = null;
    }

    private async Task RunDelayedAutoCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (startupDelay > TimeSpan.Zero)
                await Task.Delay(startupDelay, timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (disposed || cancellationToken.IsCancellationRequested)
            return;

        dispatchToUi(() =>
        {
            if (!disposed && !cancellationToken.IsCancellationRequested && IsAutoCheckDue())
                _ = CheckForUpdatesAsync(isAutomatic: true);
        });
    }

    private void CancelStartupAutoCheck()
    {
        var cts = startupCts;
        startupCts = null;
        if (cts is null)
            return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private AppUpdateStage RestoreNonErrorStage()
        => AvailableRelease is not null
            ? (PreparedUpdate is not null ? AppUpdateStage.ReadyToInstall : AppUpdateStage.UpdateAvailable)
            : AppUpdateStage.Idle;

    private void ApplyDownloadProgress(AppUpdateDownloadProgress report)
    {
        if (report.Stage == AppUpdateStage.Downloading)
        {
            Stage = AppUpdateStage.Downloading;
            if (report.Percent is { } pct && report.TotalBytes is { } total)
            {
                IsProgressIndeterminate = false;
                ProgressPercent = pct;
                StatusText = $"Скачивание: {FormatMegabytes(report.BytesReceived)} из {FormatMegabytes(total)} ({Math.Round(pct).ToString("0", CultureInfo.InvariantCulture)}%)…";
            }
            else
            {
                IsProgressIndeterminate = true;
                StatusText = report.BytesReceived > 0
                    ? $"Скачивание: {FormatMegabytes(report.BytesReceived)}…"
                    : "Подключение к серверу загрузки…";
            }
            return;
        }

        if (report.Stage == AppUpdateStage.Verifying)
        {
            Stage = AppUpdateStage.Verifying;
            IsProgressIndeterminate = true;
            StatusText = "Проверка контрольной суммы SHA-256…";
            return;
        }

        if (report.Stage == AppUpdateStage.Preparing)
        {
            Stage = AppUpdateStage.Preparing;
            IsProgressIndeterminate = true;
            StatusText = "Распаковка и проверка файлов обновления…";
        }
    }

    private string BuildIdleStatusText()
    {
        var current = settingsStore.Current;
        var modeSuffix = $"Режим: {InstallModeLabel}.";
        if (!current.AutoCheckUpdatesOnStartup)
            return $"Автоматическая проверка отключена. {modeSuffix}";

        if (current.LastUpdateCheckUtc is { } last)
        {
            var local = TimeZoneInfo.ConvertTime(last, timeProvider.LocalTimeZone);
            return $"Последняя проверка: {local:dd.MM.yyyy HH:mm}. {modeSuffix}";
        }

        return $"Новые релизы проверяются при запуске. {modeSuffix}";
    }

    private string BuildAvailableStatusText(string baseMessage, AppUpdateAssetSelection? selection)
    {
        if (InstallKind == AppInstallKind.Packaged)
            return $"{baseMessage} Для пакета MSIX откройте страницу релиза вручную.";

        if (selection is null)
            return $"{baseMessage} В релизе не найден пакет для автоматической установки ({InstallModeLabel}). Откройте страницу релиза.";

        if (!selection.CanVerifyChecksum)
            return $"{baseMessage} В релизе нет контрольной суммы SHA-256 - установите обновление вручную со страницы релиза.";

        var sizeSuffix = selection.PackageAsset.SizeBytes > 0
            ? $", {FormatMegabytes(selection.PackageAsset.SizeBytes)}"
            : string.Empty;
        var kindText = InstallKind == AppInstallKind.Installer ? "Установщик EXE" : InstallModeLabel;
        return $"{baseMessage} {kindText}{sizeSuffix}.";
    }

    private string BuildBannerAvailableMessage()
    {
        var currentLabel = currentVersion is { } cv ? $"Установлена {ReleaseVersionParser.FormatShort(cv)}. " : string.Empty;
        if (InstallKind == AppInstallKind.Packaged)
            return $"{currentLabel}Для MSIX откройте страницу релиза.";
        if (AvailableSelection is null)
            return $"{currentLabel}Откройте страницу релиза на GitHub.";
        if (!AvailableSelection.CanVerifyChecksum)
            return $"{currentLabel}Нет SHA-256 - установите вручную со страницы релиза.";

        var kindText = InstallKind == AppInstallKind.Installer ? "Установщик EXE" : "Портативный архив";
        var sizeSuffix = AvailableSelection.PackageAsset.SizeBytes > 0
            ? $", {FormatMegabytes(AvailableSelection.PackageAsset.SizeBytes)}"
            : string.Empty;
        return $"{currentLabel}{kindText}{sizeSuffix}.";
    }

    private void PersistLastCheckTimestamp()
    {
        var now = timeProvider.GetUtcNow();
        _ = Task.Run(() =>
        {
            try
            {
                settingsStore.Update(s => s with { LastUpdateCheckUtc = now });
            }
            catch (Exception ex)
            {
                onWarning?.Invoke($"Failed to persist last update check timestamp: {ex.Message}");
            }
        });
    }

    private static bool IsPreparedUpdatePresent(PreparedAppUpdate prepared)
    {
        if (!File.Exists(prepared.PackagePath))
            return false;
        if (prepared.InstallKind == AppInstallKind.Portable)
            return !string.IsNullOrWhiteSpace(prepared.StagingDirectory) && Directory.Exists(prepared.StagingDirectory);
        return true;
    }

    private void ReleaseActiveCts(CancellationTokenSource cts)
    {
        if (ReferenceEquals(activeCts, cts))
            activeCts = null;
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(Stage));
        OnPropertyChanged(nameof(AvailableRelease));
        OnPropertyChanged(nameof(AvailableSelection));
        OnPropertyChanged(nameof(PreparedUpdate));
        OnPropertyChanged(nameof(IsChecking));
        OnPropertyChanged(nameof(IsDownloadingOrPreparing));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsReadyToInstall));
        OnPropertyChanged(nameof(CanInstallPreparedUpdate));
        OnPropertyChanged(nameof(CanCheckUpdates));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(IsAutoInstallSupported));
        OnPropertyChanged(nameof(CanDownloadAndInstall));
        OnPropertyChanged(nameof(CanRetryDownload));
        OnPropertyChanged(nameof(HasReleaseLink));
        OnPropertyChanged(nameof(ReleaseUrl));
        OnPropertyChanged(nameof(ReleaseLinkText));
        OnPropertyChanged(nameof(HasUpdateBadge));
        OnPropertyChanged(nameof(CanDismissBanner));
        OnPropertyChanged(nameof(IsBannerVisible));
        OnPropertyChanged(nameof(BannerTitle));
        OnPropertyChanged(nameof(BannerMessage));
        OnPropertyChanged(nameof(BannerActionText));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static string FormatMegabytes(long bytes)
    {
        var culture = CultureInfo.CurrentCulture;
        var mb = bytes / (1024.0 * 1024.0);
        var kilobytes = bytes <= 0 ? 0 : Math.Max(1, bytes / 1024);
        return mb < 1.0
            ? $"{kilobytes.ToString("0", culture)}\u00A0КБ"
            : $"{mb.ToString("0.0", culture)}\u00A0МБ";
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
