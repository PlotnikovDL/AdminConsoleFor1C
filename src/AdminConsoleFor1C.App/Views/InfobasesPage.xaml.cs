using System.Diagnostics;
using AdminConsoleFor1C.App.Controls;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class InfobasesPage : Page, ISectionShortcutHandler
{
    private const string ColumnsTableKey = "infobases";
    private readonly InfobasesPageViewModel viewModel = App.Services.GetRequiredService<InfobasesPageViewModel>();
    private readonly BackupsPageViewModel backupsViewModel = App.Services.GetRequiredService<BackupsPageViewModel>();
    private readonly IOneCServerSessionClient sessionClient = App.Services.GetRequiredService<IOneCServerSessionClient>();
    private readonly IOneCClientExecutableResolver clientResolver = App.Services.GetRequiredService<IOneCClientExecutableResolver>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(AppSettings.DefaultDataAutoRefreshSeconds) };
    private readonly HashSet<string> defaultVisibleColumns;
    private ScopeNavigationRequest? pendingSelectRequest;
    private bool dialogOpen;
    private bool isPageActive;
    private bool syncingSelection;
    private bool syncingLockControls;
    private int activationGeneration;

    public InfobasesPage()
    {
        InitializeComponent();
        defaultVisibleColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(InfobasesTable);
        DataContext = viewModel;
        ApplySettings(settingsStore.Current);
        Loaded += async (_, _) =>
        {
            if (isPageActive) return;
            isPageActive = true;
            var generation = ++activationGeneration;
            settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
            settingsStore.SettingsChanged += SettingsStore_SettingsChanged;
            ApplySettings(settingsStore.Current);
            viewModel.PropertyChanged += ViewModel_Changed;
            viewModel.InfobasesRebuilding += ViewModel_InfobasesRebuilding;
            viewModel.InfobasesRebuilt += ViewModel_InfobasesRebuilt;
            SyncMessageInfoBar();
            UpdateResponsiveWorkspace();
            await viewModel.ActivateAsync();
            if (!isPageActive || generation != activationGeneration) return;
            if (!viewModel.IsUpdating)
                pendingSelectRequest = null;
            SyncTableSelectionFromViewModel();
            SyncLockControlsFromDetails();
            timer.Start();
            UpdateEmptyState();
            UpdateWorkspaceHeight();
        };
        Unloaded += (_, _) =>
        {
            isPageActive = false;
            activationGeneration++;
            pendingSelectRequest = null;
            timer.Stop();
            settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
            viewModel.PropertyChanged -= ViewModel_Changed;
            viewModel.InfobasesRebuilding -= ViewModel_InfobasesRebuilding;
            viewModel.InfobasesRebuilt -= ViewModel_InfobasesRebuilt;
        };
        timer.Tick += async (_, _) =>
        {
            if (isPageActive && viewModel.IsAutoRefreshEnabled && !dialogOpen && viewModel.CanEdit)
                await viewModel.RefreshAsync();
        };
    }

    private void ApplySettings(AppSettings settings)
    {
        var seconds = settings.DataAutoRefreshIntervalSeconds;
        timer.Interval = TimeSpan.FromSeconds(seconds);
        if (AutoRefresh is not null)
            ToolTipService.SetToolTip(AutoRefresh, $"Обновлять выбранную область каждые {seconds} с, пока раздел открыт. При входе данные обновляются всегда.");
        if (InfobasesTable is not null)
            TableViewColumnChooser.Apply(InfobasesTable, settings, ColumnsTableKey, defaultVisibleColumns);
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
        => DispatcherQueue?.TryEnqueue(() => ApplySettings(settings));

    private void WorkspaceScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateResponsiveWorkspace();

    private void WorkspaceHeaderStack_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    private void UpdateResponsiveWorkspace()
    {
        if (WorkspaceScroll is not null && DetailsPane is not null && WorkspaceScroll.ActualWidth > 0)
        {
            var width = WorkspaceScroll.ActualWidth;
            var desiredPaneWidth = width < 880
                ? Math.Max(280d, Math.Min(330d, Math.Floor(width * 0.45)))
                : 356d;
            if (Math.Abs(DetailsPane.Width - desiredPaneWidth) >= 1d)
                DetailsPane.Width = desiredPaneWidth;
        }
        UpdateWorkspaceHeight();
    }

    // Keep a finite height inside ScrollViewer so WinUI.TableView stays virtualized on normal windows,
    // while compact windows (e.g. 800x600) or expanded error bars scroll instead of collapsing the table.
    private void UpdateWorkspaceHeight()
    {
        if (WorkspaceScroll is null || WorkspaceContentGrid is null || WorkspaceHeaderStack is null) return;
        var viewport = WorkspaceScroll.ViewportHeight > 0 ? WorkspaceScroll.ViewportHeight : WorkspaceScroll.ActualHeight;
        if (viewport <= 0 || !double.IsFinite(viewport)) return;
        var footerHeight = WorkspaceFooter is { ActualHeight: > 0 } ? WorkspaceFooter.ActualHeight : 38d;
        var minBodyHeight = viewModel.ShowDetailsPane ? 280d : 180d;
        var target = Math.Max(viewport, WorkspaceHeaderStack.ActualHeight + footerHeight + minBodyHeight);
        if (double.IsNaN(WorkspaceContentGrid.Height) || Math.Abs(WorkspaceContentGrid.Height - target) >= 1d)
            WorkspaceContentGrid.Height = target;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is ScopeNavigationRequest request)
        {
            pendingSelectRequest = !string.IsNullOrWhiteSpace(request.InfobaseUuid) ? request : null;
            viewModel.SelectScope(request.ServerId, request.ClusterUuid, request.InfobaseUuid);
            TryApplyPendingSelection();
        }
    }

    private void ViewModel_InfobasesRebuilding(object? sender, EventArgs e) => syncingSelection = true;

    private void ViewModel_InfobasesRebuilt(object? sender, EventArgs e)
    {
        TryApplyPendingSelection();
        SyncTableSelectionFromViewModel();
        syncingSelection = false;
        UpdateEmptyState();
    }

    private void TryApplyPendingSelection()
    {
        if (pendingSelectRequest is not { InfobaseUuid: { Length: > 0 } targetUuid } request)
            return;
        var targetCluster = string.IsNullOrWhiteSpace(request.ClusterUuid) ? null : request.ClusterUuid.Trim();
        var trimmedUuid = targetUuid.Trim();
        var match = viewModel.Infobases.FirstOrDefault(r =>
            (request.ServerId is null || r.Profile.Id == request.ServerId)
            && (targetCluster is null || ServerScopeFilterViewModel.UuidEquals(r.Cluster.Uuid, targetCluster))
            && ServerScopeFilterViewModel.UuidEquals(r.Infobase.Uuid, trimmedUuid));
        if (match is null)
            return;
        pendingSelectRequest = null;
        viewModel.SelectedInfobase = match;
    }

    private void SyncTableSelectionFromViewModel()
    {
        if (InfobasesTable is null) return;
        var previous = syncingSelection;
        syncingSelection = true;
        try
        {
            var desired = viewModel.SelectedInfobase is { } row
                ? viewModel.Infobases.FirstOrDefault(r => r.InfobaseKey == row.InfobaseKey)
                : null;
            if (!Equals(InfobasesTable.SelectedItem, desired))
                InfobasesTable.SelectedItem = desired;
        }
        finally
        {
            syncingSelection = previous;
        }
    }

    private void InfobasesTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection) return;
        pendingSelectRequest = null;
        viewModel.SelectedInfobase = InfobasesTable.SelectedItem as ServerInfobaseRow;
    }

    private void InfobasesTable_RowDoubleTapped(object? sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
    {
        if (e.Item is not ServerInfobaseRow row) return;
        pendingSelectRequest = null;
        if (!Equals(InfobasesTable.SelectedItem, row))
            InfobasesTable.SelectedItem = row;
        viewModel.OpenDetails(row);
    }

    private void OpenDetails_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedInfobase is { } row)
            viewModel.OpenDetails(row);
    }

    private void InfobasesTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not ServerInfobaseRow row)
        {
            e.Handled = true;
            return;
        }
        if (!Equals(InfobasesTable.SelectedItem, row))
            InfobasesTable.SelectedItem = row;
        if (!ReferenceEquals(viewModel.SelectedInfobase, row))
            viewModel.SelectedInfobase = row;
        var canMutate = viewModel.CanMutateSelectedInfobase;
        ContextEditInfobaseItem.IsEnabled = canMutate;
        ContextMigrateInfobaseItem.IsEnabled = viewModel.CanEdit;
        ContextPrepareUpdateItem.IsEnabled = canMutate;
        ContextDropInfobaseItem.IsEnabled = canMutate;
    }

    private void MoreActionsFlyout_Opening(object? sender, object e)
    {
        if (ServerConnectionsSubMenu is not null)
        {
            AdminDialogHelpers.PopulateServerConnectionMenuItems(
                ServerConnectionsSubMenu.Items,
                viewModel.Connections,
                viewModel.SelectedServer,
                viewModel.CanEdit,
                () => viewModel.RefreshAllCommand.ExecuteAsync(null),
                EditServerAsync,
                RemoveConnectionAsync,
                serviceName => navigationService.NavigateToAgents(serviceName));
        }

        if (ColumnsSubMenu is not null && InfobasesTable is not null)
            TableViewColumnChooser.PopulateItems(ColumnsSubMenu.Items, InfobasesTable, settingsStore, ColumnsTableKey, defaultVisibleColumns);
    }

    private void InfobasesTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(InfobasesTable, e);

    private void ViewModel_Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(InfobasesPageViewModel.EmptyStateText) or nameof(InfobasesPageViewModel.IsUpdating))
            UpdateEmptyState();
        if (e.PropertyName is null or "" or nameof(InfobasesPageViewModel.IsUpdating) && !viewModel.IsUpdating)
            pendingSelectRequest = null;
        if (e.PropertyName is null or nameof(InfobasesPageViewModel.SelectedInfobaseDetails))
            SyncLockControlsFromDetails();
        if (e.PropertyName is nameof(InfobasesPageViewModel.SelectedInfobase) && !syncingSelection)
            SyncTableSelectionFromViewModel();
        if (e.PropertyName is null or nameof(InfobasesPageViewModel.HasMessage))
            SyncMessageInfoBar();
        if (e.PropertyName is null or nameof(InfobasesPageViewModel.ShowDetailsPane))
            UpdateWorkspaceHeight();
    }

    private void SyncMessageInfoBar()
    {
        if (MessageInfoBar is not null && MessageInfoBar.IsOpen != viewModel.HasMessage)
            MessageInfoBar.IsOpen = viewModel.HasMessage;
    }

    private void SyncLockControlsFromDetails()
    {
        if (SessionsDenyToggle is null) return;
        syncingLockControls = true;
        try
        {
            var details = viewModel.SelectedInfobaseDetails;
            SessionsDenyToggle.IsOn = details?.AreSessionsDenied == true;
            ScheduledJobsDenyToggle.IsOn = details?.AreScheduledJobsDenied == true;
            LockPermissionCodeBox.Text = details?.PermissionCode ?? string.Empty;
            LockMessageBox.Text = details?.DeniedMessage ?? string.Empty;
            LockParameterBox.Text = details?.DeniedParameter ?? string.Empty;
            LockFromBox.Text = details?.DeniedFromInput ?? string.Empty;
            LockToBox.Text = details?.DeniedToInput ?? string.Empty;
        }
        finally
        {
            syncingLockControls = false;
        }
    }

    private void UpdateEmptyState()
    {
        if (EmptyState is null) return;
        var visibility = viewModel.Infobases.Count == 0 && !viewModel.IsUpdating ? Visibility.Visible : Visibility.Collapsed;
        if (EmptyStatePanel is not null && EmptyStatePanel.Visibility != visibility)
            EmptyStatePanel.Visibility = visibility;
        if (EmptyState.Visibility != visibility) EmptyState.Visibility = visibility;
        if (visibility == Visibility.Visible)
        {
            var text = viewModel.EmptyStateText;
            if (!string.Equals(EmptyState.Text, text, StringComparison.Ordinal)) EmptyState.Text = text;
        }
    }

    private async void RefreshDetails_Click(object sender, RoutedEventArgs e)
        => await viewModel.OpenDetailsAndRefreshAsync();

    private void CloseDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.IsDetailsPaneOpen = false;

    private void MessageInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.Message = null;
    }

    private async void PromptInfobaseAuth_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || viewModel.SelectedInfobase is not { } row) return;
        dialogOpen = true;
        try
        {
            var creds = await AdminDialogHelpers.PromptInfobaseCredentialsAsync(
                XamlRoot, row.NameText, viewModel.GetEffectiveCredentials(row)?.UserName);
            if (creds is not null)
            {
                viewModel.SetInfobaseCredentials(row.Profile.Id, row.Infobase.Uuid, creds.UserName, creds.Password);
                await viewModel.LoadSelectedDetailsAsync(forceRefresh: true);
            }
        }
        finally { dialogOpen = false; }
    }

    private async void SessionsDenyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (syncingLockControls || viewModel.SelectedInfobase is not { } row || viewModel.SelectedInfobaseDetails is null)
            return;
        var deny = SessionsDenyToggle.IsOn;
        if (deny == viewModel.SelectedInfobaseDetails.AreSessionsDenied) return;
        var ok = await viewModel.UpdateInfobaseAsync(
            row,
            new OneCInfobaseUpdateOptions { SessionsDeny = deny },
            deny ? $"Начало новых сеансов для «{row.NameText}» заблокировано." : $"Блокировка сеансов для «{row.NameText}» снята.");
        if (!ok) SyncLockControlsFromDetails();
    }

    private async void ScheduledJobsDenyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (syncingLockControls || viewModel.SelectedInfobase is not { } row || viewModel.SelectedInfobaseDetails is null)
            return;
        var deny = ScheduledJobsDenyToggle.IsOn;
        if (deny == viewModel.SelectedInfobaseDetails.AreScheduledJobsDenied) return;
        var ok = await viewModel.UpdateInfobaseAsync(
            row,
            new OneCInfobaseUpdateOptions { ScheduledJobsDeny = deny },
            deny ? $"Регламентные задания для «{row.NameText}» заблокированы." : $"Регламентные задания для «{row.NameText}» разрешены.");
        if (!ok) SyncLockControlsFromDetails();
    }

    private async void ApplyLockParameters_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedInfobase is not { } row) return;
        var options = new OneCInfobaseUpdateOptions
        {
            SessionsDeny = SessionsDenyToggle.IsOn,
            ScheduledJobsDeny = ScheduledJobsDenyToggle.IsOn,
            PermissionCode = LockPermissionCodeBox.Text.Trim(),
            DeniedMessage = LockMessageBox.Text.Trim(),
            DeniedParameter = LockParameterBox.Text.Trim(),
            DeniedFrom = LockFromBox.Text.Trim(),
            DeniedTo = LockToBox.Text.Trim()
        };
        try
        {
            options.Validate();
        }
        catch (ArgumentException ex)
        {
            viewModel.ShowMessage(ex.Message, InfoBarSeverity.Warning);
            return;
        }
        await viewModel.UpdateInfobaseAsync(row, options, $"Параметры блокировки для «{row.NameText}» обновлены.");
    }

    private void OpenInfobaseSessions_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedInfobase is not { } row) return;
        navigationService.NavigateToSessions(row.Profile.Id, row.Cluster.Uuid, row.Infobase.Uuid);
    }

    private void CopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (InfobasesTable is null || viewModel.SelectedInfobase is not { } row) return;
        if (AdminDialogHelpers.CopyTableViewItem(InfobasesTable, row))
            viewModel.ShowMessage($"Строка базы «{row.NameText}» скопирована в буфер обмена.", InfoBarSeverity.Informational);
        else
            viewModel.ShowMessage("Не удалось скопировать строку в буфер обмена.", InfoBarSeverity.Warning);
    }

    private void CopyConnectionString_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedInfobase is not { } row) return;
        if (string.IsNullOrWhiteSpace(row.Infobase.Name))
        {
            viewModel.ShowMessage("Имя информационной базы не указано.", InfoBarSeverity.Warning);
            return;
        }
        try
        {
            var connectionString = OneCInfobaseConnectionString.Format(
                row.Profile, row.Cluster, row.Infobase.Name, Environment.MachineName);
            if (AdminDialogHelpers.CopyText(connectionString))
                viewModel.ShowMessage($"Строка подключения скопирована: {connectionString}", InfoBarSeverity.Success);
            else
                viewModel.ShowMessage("Не удалось скопировать строку подключения в буфер обмена.", InfoBarSeverity.Warning);
        }
        catch (ArgumentException ex)
        {
            viewModel.ShowMessage(ex.Message, InfoBarSeverity.Warning);
        }
    }

    private async void LaunchThinClient_Click(object sender, RoutedEventArgs e)
        => await LaunchSelectedInfobaseAsync(OneCClientLaunchMode.ThinClient);

    private async void LaunchThickClient_Click(object sender, RoutedEventArgs e)
        => await LaunchSelectedInfobaseAsync(OneCClientLaunchMode.ThickClient);

    private async void LaunchDesigner_Click(object sender, RoutedEventArgs e)
        => await LaunchSelectedInfobaseAsync(OneCClientLaunchMode.Designer);

    private async Task LaunchSelectedInfobaseAsync(OneCClientLaunchMode mode)
    {
        if (viewModel.SelectedInfobase is not { } row) return;
        if (string.IsNullOrWhiteSpace(row.Infobase.Name))
        {
            viewModel.ShowMessage("Имя информационной базы не указано.", InfoBarSeverity.Warning);
            return;
        }

        IReadOnlyList<string> args;
        try
        {
            args = OneCInfobaseConnectionString.BuildLaunchArguments(
                mode, row.Profile, row.Cluster, row.Infobase.Name, Environment.MachineName);
        }
        catch (ArgumentException ex)
        {
            viewModel.ShowMessage(ex.Message, InfoBarSeverity.Warning);
            return;
        }

        try
        {
            var resolution = await clientResolver.ResolveAsync(row.Profile.PlatformDirectory, row.Profile.PlatformVersion, mode);
            if (!resolution.Found || string.IsNullOrWhiteSpace(resolution.ExecutablePath))
            {
                viewModel.ShowMessage(resolution.Message ?? "Не удалось найти клиент 1С:Предприятия.", InfoBarSeverity.Warning);
                return;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = resolution.ExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(resolution.ExecutablePath) ?? string.Empty,
                UseShellExecute = false
            };
            foreach (var arg in args)
                startInfo.ArgumentList.Add(arg);
            using var _ = Process.Start(startInfo);

            var modeLabel = OneCInfobaseConnectionString.GetModeDisplayName(mode);
            if (resolution.MatchKind == OneCClientMatchKind.ReleaseFamily)
            {
                viewModel.ShowMessage(
                    $"Запущен {modeLabel} версии {resolution.ResolvedVersion} вместо {row.Profile.PlatformVersion} для базы «{row.NameText}».",
                    InfoBarSeverity.Warning);
            }
            else
            {
                var versionSuffix = string.IsNullOrWhiteSpace(resolution.ResolvedVersion) ? string.Empty : $" ({resolution.ResolvedVersion})";
                viewModel.ShowMessage($"Запущен {modeLabel}{versionSuffix} для базы «{row.NameText}».", InfoBarSeverity.Informational);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Не удалось запустить 1С: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async Task<OneCInfobaseSummaryInfo?> EnsureDetailsLoadedForDialogAsync(ServerInfobaseRow row)
    {
        if (viewModel.SelectedInfobase?.InfobaseKey == row.InfobaseKey
            && viewModel.SelectedInfobaseDetails is { HasDetailedInfo: true } current)
        {
            return current;
        }

        if (viewModel.SelectedInfobase?.InfobaseKey != row.InfobaseKey)
            viewModel.SelectedInfobase = row;

        await viewModel.LoadSelectedDetailsAsync(forceRefresh: false);

        while (isPageActive
            && XamlRoot is { } root
            && viewModel.SelectedInfobase?.InfobaseKey == row.InfobaseKey
            && viewModel.SelectedInfobaseDetails is null
            && viewModel.IsDetailsAuthError)
        {
            var creds = await AdminDialogHelpers.PromptInfobaseCredentialsAsync(
                root, row.NameText, viewModel.GetEffectiveCredentials(row)?.UserName);
            if (creds is null || !isPageActive || viewModel.SelectedInfobase?.InfobaseKey != row.InfobaseKey)
                return null;
            viewModel.SetInfobaseCredentials(row.Profile.Id, row.Infobase.Uuid, creds.UserName, creds.Password);
            await viewModel.LoadSelectedDetailsAsync(forceRefresh: true);
        }

        if (viewModel.SelectedInfobaseDetails is { } loaded
            && viewModel.SelectedInfobase?.InfobaseKey == row.InfobaseKey)
        {
            return loaded;
        }

        if (isPageActive
            && viewModel.SelectedInfobase?.InfobaseKey == row.InfobaseKey
            && !string.IsNullOrWhiteSpace(viewModel.DetailsError))
        {
            viewModel.ShowMessage($"Не удалось загрузить параметры базы «{row.NameText}»: {viewModel.DetailsError}", InfoBarSeverity.Warning);
        }
        return null;
    }

    private async void EditInfobase_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanMutateSelectedInfobase || viewModel.SelectedInfobase is not { } row) return;
        dialogOpen = true;
        try
        {
            var details = await EnsureDetailsLoadedForDialogAsync(row);
            if (!isPageActive || details is null || XamlRoot is null || !viewModel.CanMutateSelectedInfobase
                || viewModel.SelectedInfobase is not { } currentRow || currentRow.InfobaseKey != row.InfobaseKey)
            {
                return;
            }
            var dialog = new EditInfobaseDialog(viewModel, currentRow, details, XamlRoot);
            await dialog.ShowAsync();
        }
        finally { dialogOpen = false; }
    }

    private async void MigrateInfobase_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanEdit || viewModel.SelectedInfobase is not { } row) return;
        dialogOpen = true;
        try
        {
            var details = await EnsureDetailsLoadedForDialogAsync(row);
            if (!isPageActive || details is null || XamlRoot is null || !viewModel.CanEdit
                || viewModel.SelectedInfobase is not { } currentRow || currentRow.InfobaseKey != row.InfobaseKey)
            {
                return;
            }
            var dialog = new MigrateInfobaseDialog(viewModel, currentRow, details, XamlRoot);
            await dialog.ShowAsync();
            if (dialog.Result is { } result && (result.Created || result.ResultUncertain))
            {
                await viewModel.RefreshAsync();
                if (dialog.TargetConnectionId is { } targetId
                    && viewModel.Scope.RefreshServerId is { } scopeServerId
                    && scopeServerId != targetId)
                {
                    await viewModel.RefreshServerAsync(targetId);
                }
                viewModel.ShowMessage(
                    result.Message,
                    result.IsWarning ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
            }
        }
        finally { dialogOpen = false; }
    }

    private async void PrepareUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanMutateSelectedInfobase || viewModel.SelectedInfobase is not { } row) return;
        dialogOpen = true;
        try
        {
            var dialog = new PrepareInfobaseUpdateDialog(viewModel, backupsViewModel, sessionClient, row, XamlRoot);
            await dialog.ShowAsync();
            if (dialog.DidMutate)
                await viewModel.LoadSelectedDetailsAsync(forceRefresh: true);
        }
        finally { dialogOpen = false; }
    }

    private async void BackupInfobase_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || viewModel.SelectedInfobase is not { } row) return;
        if (backupsViewModel.IsRunActive)
        {
            viewModel.ShowMessage("Другая операция резервного копирования уже выполняется. Перейдите в раздел «Резервные копии».", InfoBarSeverity.Warning);
            return;
        }

        dialogOpen = true;
        try
        {
            var details = await EnsureDetailsLoadedForDialogAsync(row);
            if (!isPageActive || details is null || XamlRoot is null
                || viewModel.SelectedInfobase is not { } currentRow || currentRow.InfobaseKey != row.InfobaseKey)
            {
                return;
            }

            var dialog = new BackupRunDialog(backupsViewModel, currentRow, details, XamlRoot);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.ResultRequest is { } request)
            {
                navigationService.NavigateToBackups(currentRow.Profile.Id, currentRow.Cluster.Uuid, currentRow.Infobase.Uuid);
                _ = backupsViewModel.RunBackupAsync(request);
            }
        }
        finally { dialogOpen = false; }
    }

    private void CreateBackupJobForInfobase_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedInfobase is not { } row) return;
        navigationService.NavigateToBackups(row.Profile.Id, row.Cluster.Uuid, row.Infobase.Uuid, openHistory: false, openNewJobDialog: true);
    }

    private async void RestoreInfobase_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || viewModel.SelectedInfobase is not { } row) return;
        if (backupsViewModel.IsRunActive)
        {
            viewModel.ShowMessage("Другая операция резервного копирования или восстановления уже выполняется.", InfoBarSeverity.Warning);
            return;
        }

        dialogOpen = true;
        try
        {
            var targets = viewModel.GetAllDiscoveredRows();
            if (targets.Count == 0 || XamlRoot is null) return;

            var dialog = new BackupRestoreDialog(backupsViewModel, targets, row, null, XamlRoot);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.ResultRequest is { } request)
            {
                navigationService.NavigateToBackups(row.Profile.Id, row.Cluster.Uuid, row.Infobase.Uuid, openHistory: true);
                _ = backupsViewModel.RunRestoreAsync(request);
            }
        }
        finally { dialogOpen = false; }
    }

    private async void DropInfobase_Click(object sender, RoutedEventArgs e)
        => await DropInfobaseAsync();

    private async Task DropInfobaseAsync()
    {
        if (dialogOpen || !viewModel.CanMutateSelectedInfobase || viewModel.SelectedInfobase is not { } row) return;
        dialogOpen = true;
        try
        {
            var clearCheck = new CheckBox { Content = "Очистить базу данных (--clear-database)" };
            var dropCheck = new CheckBox { Content = "Удалить базу данных в СУБД (--drop-database)" };
            var dangerBar = new InfoBar
            {
                Severity = InfoBarSeverity.Error,
                IsClosable = false,
                IsOpen = false,
                Title = "Необратимая операция",
                Message = "Данные в СУБД будут безвозвратно удалены или очищены."
            };
            var confirmBox = new TextBox
            {
                Header = $"Введите имя базы «{row.NameText}» для подтверждения",
                PlaceholderText = row.NameText
            };

            var content = new StackPanel { Spacing = 12, MinWidth = 420, MaxWidth = 520 };
            content.Children.Add(new TextBlock
            {
                Text = $"{row.NameText}\nСервер: {row.ServerText} · Кластер: {row.ClusterDisplayText}\n\nПо умолчанию удаляется только регистрация в кластере 1С. База данных в СУБД останется нетронутой.",
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(clearCheck);
            content.Children.Add(dropCheck);
            content.Children.Add(dangerBar);
            content.Children.Add(confirmBox);

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = AdminDialogHelpers.ResolveTheme(XamlRoot),
                Title = "Удалить регистрацию ИБ?",
                Content = content,
                PrimaryButtonText = "Удалить регистрацию",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Close,
                IsPrimaryButtonEnabled = false
            };

            void UpdateDialogState()
            {
                var isDrop = dropCheck.IsChecked == true;
                var isClear = clearCheck.IsChecked == true;
                dangerBar.IsOpen = isDrop || isClear;
                dialog.PrimaryButtonText = isDrop ? "Удалить базу и данные" : isClear ? "Очистить и удалить" : "Удалить регистрацию";
                dialog.IsPrimaryButtonEnabled = string.Equals(confirmBox.Text.Trim(), row.NameText, StringComparison.Ordinal);
            }

            clearCheck.Checked += (_, _) => { dropCheck.IsChecked = false; UpdateDialogState(); };
            clearCheck.Unchecked += (_, _) => UpdateDialogState();
            dropCheck.Checked += (_, _) => { clearCheck.IsChecked = false; UpdateDialogState(); };
            dropCheck.Unchecked += (_, _) => UpdateDialogState();
            confirmBox.TextChanged += (_, _) => UpdateDialogState();

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await viewModel.DropInfobaseAsync(row, new OneCInfobaseDropOptions(
                    DropDatabase: dropCheck.IsChecked == true,
                    ClearDatabase: clearCheck.IsChecked == true));
            }
        }
        finally { dialogOpen = false; }
    }

    private async void AddServer_Click(object sender, RoutedEventArgs e) => await EditServerAsync(null);

    private async Task EditServerAsync(OneCServerConnectionProfile? profile)
    {
        if (dialogOpen || !viewModel.CanEdit) return;
        dialogOpen = true;
        try
        {
            var dialog = new ServerConnectionDialog(viewModel.Registry, XamlRoot, profile);
            await dialog.ShowAsync();
            if (dialog.Saved && dialog.SavedConnectionId is { } savedId)
            {
                viewModel.SelectServer(savedId);
                await viewModel.RefreshAsync();
            }
        }
        finally { dialogOpen = false; }
    }

    private async Task RemoveConnectionAsync(ServerConnectionItemViewModel target)
    {
        if (dialogOpen || !viewModel.CanEdit || target.IsDiscovered) return;
        dialogOpen = true;
        try
        {
            await AdminDialogHelpers.ConfirmRemoveServerConnectionAsync(XamlRoot, target, viewModel.RemoveConnectionByIdAsync);
        }
        finally { dialogOpen = false; }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanCreate || viewModel.SelectedServer is not { } server || viewModel.CreationCluster is not { } cluster) return;
        dialogOpen = true;
        try
        {
            var dialog = new CreateInfobaseDialog(server.Profile, cluster,
                viewModel.Registry.GetPassword(server.Profile.Id), XamlRoot);
            await dialog.ShowAsync();
            if (dialog.CreatedName is { } name)
            {
                await viewModel.RefreshAsync();
                var refreshError = viewModel.HasConnectionError ? viewModel.ConnectionErrors : viewModel.Message;
                viewModel.ShowMessage($"База «{name}» создана на {cluster.AddressText}, платформа {server.Profile.PlatformVersion}."
                    + (refreshError is null or "" ? "" : "\nНе удалось обновить список: " + refreshError),
                    refreshError is null or "" ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            }
            else if (dialog.ResultUncertain) await viewModel.RefreshAsync();
        }
        finally { dialogOpen = false; }
    }

    public bool TryRefresh()
    {
        if (dialogOpen || !viewModel.RefreshCommand.CanExecute(null)) return false;
        viewModel.RefreshCommand.Execute(null);
        return true;
    }

    public bool TryFocusSearch() => ScopeFilterBar?.FocusSearch() == true;

    public bool TryHandleEscape()
    {
        if (viewModel.CanCancel)
        {
            viewModel.CancelRefreshCommand.Execute(null);
            return true;
        }
        if (viewModel.ShowDetailsPane)
        {
            viewModel.IsDetailsPaneOpen = false;
            return true;
        }
        if (viewModel.HasSelectedInfobase)
        {
            viewModel.SelectedInfobase = null;
            return true;
        }
        return ScopeFilterBar?.TryClearSearch() == true;
    }

    public bool TryHandleDelete()
    {
        if (dialogOpen || !viewModel.CanMutateSelectedInfobase || viewModel.SelectedInfobase is null)
            return false;
        _ = DropInfobaseAsync();
        return true;
    }

    public bool TryHandleCopy(bool includeHeaders)
        => InfobasesTable is not null && AdminDialogHelpers.CopyTableViewSelection(InfobasesTable, includeHeaders);
}
