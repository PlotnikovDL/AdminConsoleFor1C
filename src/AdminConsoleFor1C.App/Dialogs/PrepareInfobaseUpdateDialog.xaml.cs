using System.Collections.ObjectModel;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class PrepareInfobaseUpdateDialog : ContentDialog, IDisposable
{
    private readonly InfobasesPageViewModel owner;
    private readonly BackupsPageViewModel backupsVm;
    private readonly IOneCServerSessionClient sessionClient;
    private readonly ServerInfobaseRow row;
    private readonly ObservableCollection<ServerSessionRow> activeSessions = [];
    private OneCInfobaseSummaryInfo? currentInfo;
    private CancellationTokenSource? inlineBackupCts;
    private string? savedBackupDbPassword;
    private bool isBusy;
    private bool pendingTerminateConfirm;

    public bool DidMutate { get; private set; }

    public PrepareInfobaseUpdateDialog(
        InfobasesPageViewModel owner,
        BackupsPageViewModel backupsVm,
        IOneCServerSessionClient sessionClient,
        ServerInfobaseRow row,
        XamlRoot root)
    {
        this.owner = owner;
        this.backupsVm = backupsVm;
        this.sessionClient = sessionClient;
        this.row = row;
        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogRoot.Width = Math.Max(320, Math.Min(720, root.Size.Width - 96));
        TargetSubtitle.Text = $"{row.NameText} · {row.ServerText} · {row.ClusterDisplayText}";
        ActiveSessionsList.ItemsSource = activeSessions;
        TerminatePresetBox.ItemsSource = AdminDialogHelpers.TerminationReasonPresets;
        TerminatePresetBox.SelectedIndex = 1;
        Closed += (_, _) =>
        {
            InlineAuthPassword.Password = string.Empty;
            BackupDbPasswordBox.Password = string.Empty;
            Dispose();
        };
        Loaded += async (_, _) => await RefreshAllAsync();
    }

    private void SetBusy(bool busy)
    {
        isBusy = busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ApplyLockButton.IsEnabled = !busy;
        ReleaseLockButton.IsEnabled = !busy;
        RefreshSessionsButton.IsEnabled = !busy;
        AuthButton.IsEnabled = !busy;
        SyncBackupControlsState();
        UpdateSessionSelectionState();
    }

    private void ShowStatus(string message, InfoBarSeverity severity, bool showAuth = false)
    {
        StatusInfoBar.Severity = severity;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(message);
        AuthButton.Visibility = showAuth ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshAllAsync()
    {
        SetBusy(true);
        try
        {
            await LoadInfoCoreAsync();
            await LoadSessionsCoreAsync();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task<bool> LoadInfoCoreAsync()
    {
        try
        {
            var clusterPwd = owner.Registry.GetPassword(row.Profile.Id);
            var creds = owner.GetEffectiveCredentials(row);
            currentInfo = await owner.Client.ReadInfoAsync(row.Profile, row.Target, clusterPwd, creds);
            CurrentLockStateText.Text = $"Вход пользователей: {currentInfo.SessionsAccessText} · Регламентные задания: {currentInfo.ScheduledJobsAccessText}"
                + (string.IsNullOrWhiteSpace(currentInfo.PermissionCode) ? string.Empty : $" · Код: {currentInfo.PermissionCode}");
            if (!string.IsNullOrWhiteSpace(currentInfo.PermissionCode) && string.IsNullOrWhiteSpace(PermissionCodeBox.Text))
                PermissionCodeBox.Text = currentInfo.PermissionCode;
            if (!string.IsNullOrWhiteSpace(currentInfo.DeniedMessage))
                DeniedMessageBox.Text = currentInfo.DeniedMessage;
            InitializeBackupSectionFromInfo(currentInfo);
            AuthButton.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception ex)
        {
            CurrentLockStateText.Text = "Текущее состояние блокировок неизвестно.";
            var (fallback, fallbackSource) = backupsVm.ResolveBestKnownInfobaseDetails(row);
            if (fallback.HasDetailedInfo)
            {
                currentInfo = fallback;
                InitializeBackupSectionFromInfo(fallback);
                var note = string.IsNullOrWhiteSpace(fallbackSource)
                    ? string.Empty
                    : $" Параметры СУБД для копии подставлены из {fallbackSource}.";
                ShowStatus($"{ex.Message}{note}", InfoBarSeverity.Warning, InfobasesPageViewModel.LooksLikeAuthError(ex.Message));
            }
            else
            {
                ShowStatus(ex.Message, InfoBarSeverity.Warning, InfobasesPageViewModel.LooksLikeAuthError(ex.Message));
            }
            return false;
        }
    }

    private async Task LoadSessionsCoreAsync()
    {
        try
        {
            var clusterPwd = owner.Registry.GetPassword(row.Profile.Id);
            var sessions = await sessionClient.ReadInfobaseSessionsAsync(row.Profile, row.Cluster.Uuid, row.Infobase.Uuid, clusterPwd);
            activeSessions.Clear();
            foreach (var session in sessions.OrderBy(static s => s.UserText, StringComparer.CurrentCultureIgnoreCase))
            {
                activeSessions.Add(new ServerSessionRow(row.Profile, row.Cluster.Uuid, row.Cluster.NameText, row.NameText, session));
            }
            SessionsHeaderText.Text = $"2. Активные сеансы этой базы ({activeSessions.Count})";
            NoSessionsText.Visibility = activeSessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ActiveSessionsList.Visibility = activeSessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            SelectAllSessionsCheck.Visibility = activeSessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            pendingTerminateConfirm = false;
            ConfirmTerminateInlineText.Visibility = Visibility.Collapsed;
            if (activeSessions.Count == 0 && currentInfo?.AreSessionsDenied == true)
            {
                ShowStatus("Новые сеансы заблокированы, активных сеансов нет. Можно приступать к обновлению.", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось получить активные сеансы: {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            UpdateSessionSelectionState();
        }
    }

    private async void ApplyLock_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var denySessions = DenySessionsCheck.IsChecked == true;
        var denyJobs = DenyJobsCheck.IsChecked == true;
        if (!denySessions && !denyJobs)
        {
            ShowStatus("Выберите хотя бы один вид блокировки.", InfoBarSeverity.Warning);
            return;
        }

        SetBusy(true);
        try
        {
            // Only enable checked locks so unchecking scheduled jobs does not re-enable previously disabled jobs.
            // Clear any prior denied-from/denied-to window when locking sessions so the lock applies immediately.
            var options = new OneCInfobaseUpdateOptions
            {
                SessionsDeny = denySessions ? true : null,
                ScheduledJobsDeny = denyJobs ? true : null,
                DeniedFrom = denySessions && currentInfo?.DeniedFromInput is not null ? string.Empty : null,
                DeniedTo = denySessions && currentInfo?.DeniedToInput is not null ? string.Empty : null,
                PermissionCode = PermissionCodeBox.Text.Trim(),
                DeniedMessage = DeniedMessageBox.Text.Trim()
            };
            var clusterPwd = owner.Registry.GetPassword(row.Profile.Id);
            await owner.Client.UpdateAsync(row.Profile, row.Target, options, clusterPwd, owner.GetEffectiveCredentials(row));
            DidMutate = true;
            var reloaded = await LoadInfoCoreAsync();
            if (reloaded)
                ShowStatus("Блокировка установлена.", InfoBarSeverity.Success);
            await LoadSessionsCoreAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, InfobasesPageViewModel.LooksLikeAuthError(ex.Message));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ReleaseLock_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        SetBusy(true);
        try
        {
            var options = new OneCInfobaseUpdateOptions
            {
                SessionsDeny = false,
                ScheduledJobsDeny = false,
                DeniedFrom = string.Empty,
                DeniedTo = string.Empty,
                DeniedMessage = string.Empty,
                PermissionCode = string.Empty
            };
            var clusterPwd = owner.Registry.GetPassword(row.Profile.Id);
            await owner.Client.UpdateAsync(row.Profile, row.Target, options, clusterPwd, owner.GetEffectiveCredentials(row));
            DidMutate = true;
            var reloaded = await LoadInfoCoreAsync();
            if (reloaded)
                ShowStatus("Блокировка сеансов и регламентных заданий снята.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, InfobasesPageViewModel.LooksLikeAuthError(ex.Message));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void RefreshSessions_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        SetBusy(true);
        try { await LoadSessionsCoreAsync(); }
        finally { SetBusy(false); }
    }

    private void Auth_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        InlineAuthUser.Text = owner.GetEffectiveCredentials(row)?.UserName ?? string.Empty;
        InlineAuthPassword.Password = string.Empty;
        InlineAuthPanel.Visibility = Visibility.Visible;
        AuthButton.Visibility = Visibility.Collapsed;
    }

    private async void InlineAuthApply_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || string.IsNullOrWhiteSpace(InlineAuthUser.Text)) return;
        var password = InlineAuthPassword.Password;
        InlineAuthPassword.Password = string.Empty;
        owner.SetInfobaseCredentials(row.Profile.Id, row.Infobase.Uuid, InlineAuthUser.Text.Trim(), password);
        InlineAuthPanel.Visibility = Visibility.Collapsed;
        StatusInfoBar.IsOpen = false;
        await RefreshAllAsync();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        pendingTerminateConfirm = false;
        ConfirmTerminateInlineText.Visibility = Visibility.Collapsed;
        if (SelectAllSessionsCheck.IsChecked == true)
        {
            ActiveSessionsList.SelectAll();
        }
        else
        {
            ActiveSessionsList.SelectedItems.Clear();
            SelectAllSessionsCheck.IsChecked = false;
        }
        UpdateSessionSelectionState();
    }

    private void Sessions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        pendingTerminateConfirm = false;
        ConfirmTerminateInlineText.Visibility = Visibility.Collapsed;
        UpdateSessionSelectionState();
    }

    private void TerminatePreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TerminatePresetBox.SelectedItem is string preset && TerminateReasonBox is not null)
            TerminateReasonBox.Text = preset;
    }

    private void UpdateSessionSelectionState()
    {
        if (ActiveSessionsList is null) return;
        var selected = ActiveSessionsList.SelectedItems.OfType<ServerSessionRow>().ToArray();
        var count = selected.Length;
        TerminateSelectedButton.IsEnabled = !isBusy && count > 0;
        TerminateSelectedButton.Content = pendingTerminateConfirm
            ? $"Подтвердить завершение ({count})"
            : count == 0 ? "Завершить выбранные" : $"Завершить выбранные ({count})";

        if (activeSessions.Count == 0 || count == 0)
            SelectAllSessionsCheck.IsChecked = false;
        else if (count == activeSessions.Count)
            SelectAllSessionsCheck.IsChecked = true;
        else
            SelectAllSessionsCheck.IsChecked = null;

        var designers = selected.Count(static r => r.IsDesigner);
        var bg = selected.Count(static r => r.IsBackgroundJob);
        if (designers > 0 || bg > 0)
        {
            var parts = new List<string>();
            if (designers > 0) parts.Add($"Конфигуратор: {designers}");
            if (bg > 0) parts.Add($"Фоновые задания: {bg}");
            SensitiveWarningBar.Message = $"Выбраны: {string.Join(", ", parts)}. Прерывание может привести к потере несохранённых данных.";
            SensitiveWarningBar.IsOpen = true;
        }
        else
        {
            SensitiveWarningBar.IsOpen = false;
        }
    }

    private async void TerminateSelected_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var selected = ActiveSessionsList.SelectedItems.OfType<ServerSessionRow>().ToArray();
        if (selected.Length == 0) return;

        // Inline two-click confirmation because WinUI permits only one open ContentDialog.
        if (!pendingTerminateConfirm)
        {
            pendingTerminateConfirm = true;
            ConfirmTerminateInlineText.Text = $"Нажмите ещё раз, чтобы завершить {selected.Length} сеанс(ов).";
            ConfirmTerminateInlineText.Visibility = Visibility.Visible;
            UpdateSessionSelectionState();
            return;
        }

        pendingTerminateConfirm = false;
        ConfirmTerminateInlineText.Visibility = Visibility.Collapsed;
        SetBusy(true);
        try
        {
            var clusterPwd = owner.Registry.GetPassword(row.Profile.Id);
            var results = await sessionClient.TerminateAsync(
                row.Profile,
                clusterPwd,
                selected.Select(static r => r.Target).ToArray(),
                TerminateReasonBox.Text);
            var ok = results.Count(static r => r.Success);
            var errors = results.Where(static r => !r.Success).Select(static r => $"{r.SessionUuid}: {r.Message}").ToArray();
            DidMutate = true;
            ShowStatus(
                $"Завершено сеансов: {ok}." + (errors.Length > 0 ? "\n" + string.Join("\n", errors) : string.Empty),
                errors.Length > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
            await LoadSessionsCoreAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void InitializeBackupSectionFromInfo(OneCInfobaseSummaryInfo info)
    {
        var dbms = BackupCommandBuilder.ParseDbmsKind(info.Dbms);
        var settings = backupsVm.SettingsStore.Current;
        var localRoot = settings.BackupDefaultRootDirectory ?? BackupCommandBuilder.DefaultLocalBackupRoot;

        BackupDbSummaryText.Text = $"{BackupCommandBuilder.FormatDbmsDisplayName(dbms, info.Dbms)} · {info.DbServerText} / {info.DbNameText}";
        if (string.IsNullOrWhiteSpace(BackupSqlFolderBox.Text))
        {
            BackupSqlFolderBox.Text = dbms == BackupDbmsKind.MsSqlServer && !string.IsNullOrWhiteSpace(settings.BackupDefaultSqlDirectory)
                ? Path.Combine(settings.BackupDefaultSqlDirectory, BackupCommandBuilder.SanitizeFileNamePart(row.NameText))
                : BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, dbms == BackupDbmsKind.PostgreSql ? "pg" : "sql", row.NameText);
        }

        if (string.IsNullOrWhiteSpace(BackupDtFolderBox.Text))
            BackupDtFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "dt", row.NameText);

        if (dbms == BackupDbmsKind.Unknown)
        {
            BackupSqlCheck.IsChecked = false;
            BackupSqlCheck.IsEnabled = false;
        }
        else
        {
            BackupSqlCheck.IsEnabled = true;
        }

        BackupWindowsAuthCheck.Visibility = dbms == BackupDbmsKind.MsSqlServer ? Visibility.Visible : Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(BackupDbUserBox.Text))
        {
            BackupDbUserBox.Text = info.DbUser ?? string.Empty;
            BackupWindowsAuthCheck.IsChecked = dbms == BackupDbmsKind.MsSqlServer && string.IsNullOrWhiteSpace(info.DbUser);
        }

        var credKey = BackupCommandBuilder.BuildDatabaseCredentialKey(dbms, info.DbServer, info.DbName, BackupDbUserBox.Text);
        savedBackupDbPassword = backupsVm.CredentialStore.GetPassword(credKey);
        if (!string.IsNullOrEmpty(savedBackupDbPassword))
            BackupDbPasswordBox.PlaceholderText = "Уже сохранён в Windows";

        SyncBackupControlsState();
    }

    private void SyncBackupControlsState()
    {
        if (RunInlineBackupButton is null) return;
        var doSql = BackupSqlCheck.IsChecked == true;
        var doDt = BackupDtCheck.IsChecked == true;
        var dbms = BackupCommandBuilder.ParseDbmsKind(currentInfo?.Dbms);
        var useWinAuth = dbms == BackupDbmsKind.MsSqlServer && BackupWindowsAuthCheck.IsChecked == true;

        BackupSqlFolderBox.IsEnabled = !isBusy && doSql;
        BackupDtFolderBox.IsEnabled = !isBusy && doDt;
        BackupDbCredsGrid.Visibility = useWinAuth ? Visibility.Collapsed : Visibility.Visible;
        BackupDbUserBox.IsEnabled = !isBusy;
        BackupDbPasswordBox.IsEnabled = !isBusy;
        BackupWindowsAuthCheck.IsEnabled = !isBusy;
        BackupSqlCheck.IsEnabled = !isBusy && dbms != BackupDbmsKind.Unknown;
        BackupDtCheck.IsEnabled = !isBusy;
        RunInlineBackupButton.IsEnabled = !isBusy && currentInfo is not null && (doSql || doDt) && !backupsVm.IsRunActive;
    }

    private void BackupOption_Click(object sender, RoutedEventArgs e) => SyncBackupControlsState();

    private async void RunInlineBackup_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || currentInfo is null) return;
        var doSql = BackupSqlCheck.IsChecked == true;
        var doDt = BackupDtCheck.IsChecked == true;
        if (!doSql && !doDt) return;

        var mode = doSql && doDt ? BackupMode.SqlAndDt : doSql ? BackupMode.SqlOnly : BackupMode.DtOnly;
        var dbms = BackupCommandBuilder.ParseDbmsKind(currentInfo.Dbms);
        var useWinAuth = dbms == BackupDbmsKind.MsSqlServer && BackupWindowsAuthCheck.IsChecked == true;
        var pwd = !string.IsNullOrEmpty(BackupDbPasswordBox.Password) ? BackupDbPasswordBox.Password : savedBackupDbPassword;
        var settings = backupsVm.SettingsStore.Current;

        var request = new BackupExecutionRequest
        {
            Profile = row.Profile,
            Cluster = row.Cluster,
            Infobase = currentInfo,
            Mode = mode,
            Trigger = "Подготовка к обновлению",
            SqlDestinationDirectory = BackupSqlFolderBox.Text.Trim(),
            DtDestinationDirectory = BackupDtFolderBox.Text.Trim(),
            CopyOnly = settings.BackupDefaultCopyOnly,
            Compression = settings.BackupDefaultCompression,
            Checksum = settings.BackupDefaultChecksum,
            VerifyAfter = settings.BackupDefaultVerifyAfter,
            LockInfobaseBeforeDt = !currentInfo.AreSessionsDenied,
            TerminateSessionsBeforeDt = false,
            KeepLockAfterBackup = true,
            PermissionCode = string.IsNullOrWhiteSpace(PermissionCodeBox.Text) ? "update" : PermissionCodeBox.Text.Trim(),
            LockMessage = DeniedMessageBox.Text.Trim(),
            DbAuth = new BackupDatabaseAuth
            {
                UseWindowsAuthentication = useWinAuth,
                UserName = BackupDbUserBox.Text.Trim(),
                Password = useWinAuth ? null : pwd,
                TrustServerCertificate = settings.BackupDefaultTrustServerCertificate
            },
            ClusterAdminPassword = owner.Registry.GetPassword(row.Profile.Id),
            InfobaseAdminCredentials = owner.GetEffectiveCredentials(row),
            PreferredPgDumpPath = settings.PgDumpExecutablePath,
            CommandTimeoutSeconds = settings.BackupCommandTimeoutMinutes * 60
        };

        inlineBackupCts?.Dispose();
        inlineBackupCts = new CancellationTokenSource();
        var ct = inlineBackupCts.Token;

        SetBusy(true);
        InlineBackupProgressBar.Value = 2;
        InlineBackupProgressBar.Visibility = Visibility.Visible;
        InlineBackupStatusText.Text = "Запуск резервного копирования перед обновлением…";
        InlineBackupStatusText.Visibility = Visibility.Visible;
        CancelInlineBackupButton.Visibility = Visibility.Visible;

        var progress = new Progress<BackupProgressUpdate>(u =>
        {
            InlineBackupProgressBar.Value = u.Percent;
            InlineBackupStatusText.Text = $"{u.CurrentStep} ({u.Percent}%)";
        });

        try
        {
            var entry = await Task.Run(() => backupsVm.Orchestrator.ExecuteBackupAsync(request, progress, ct), CancellationToken.None);
            backupsVm.ReloadHistoryFromStore();
            DidMutate = true;
            await LoadInfoCoreAsync();
            InlineBackupProgressBar.Value = 100;
            InlineBackupStatusText.Text = entry.Status == BackupRunStatus.Succeeded
                ? $"Готово: {BackupCommandBuilder.FormatByteSize(entry.TotalSizeBytes)}. Блокировка ИБ сохранена для обновления."
                : entry.StatusSummary;
            ShowStatus(
                entry.Status == BackupRunStatus.Succeeded
                    ? "Резервная копия перед обновлением создана. Блокировка ИБ сохранена."
                    : entry.StatusSummary,
                entry.Status == BackupRunStatus.Succeeded
                    ? InfoBarSeverity.Success
                    : entry.Status == BackupRunStatus.Cancelled ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            InlineBackupOptionsExpander.IsExpanded = true;
            InlineBackupStatusText.Text = $"Ошибка: {ex.Message}";
            ShowStatus($"Ошибка резервного копирования: {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            CancelInlineBackupButton.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }

    private void CancelInlineBackup_Click(object sender, RoutedEventArgs e)
    {
        try { inlineBackupCts?.Cancel(); }
        catch (ObjectDisposedException ex) { App.Logger.Warning("PrepareInfobaseUpdateDialog", $"Inline backup CTS already disposed: {ex.Message}"); }
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = isBusy;
    }

    public void Dispose()
    {
        var cts = Interlocked.Exchange(ref inlineBackupCts, null);
        cts?.Dispose();
    }
}
