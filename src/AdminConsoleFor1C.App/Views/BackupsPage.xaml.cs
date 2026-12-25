using System.ComponentModel;
using System.Diagnostics;
using AdminConsoleFor1C.App.Controls;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Settings;
using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class BackupsPage : Page, ISectionShortcutHandler
{
    private const string JobsColumnsKey = "backups.jobs";
    private const string BasesColumnsKey = "backups.bases";
    private const string HistoryColumnsKey = "backups.history";

    private readonly BackupsPageViewModel viewModel = App.Services.GetRequiredService<BackupsPageViewModel>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly HashSet<string> defaultJobsColumns;
    private readonly HashSet<string> defaultBasesColumns;
    private readonly HashSet<string> defaultHistoryColumns;
    private BackupNavigationRequest? pendingNavigation;
    private string? lastToolbarTabTag;
    private int? kpiColumns;
    private bool? kpiCompact;
    private int? filterLayoutMode;
    private bool isPageActive;
    private bool syncingSelection;
    private bool dialogOpen;

    public BackupsPage()
    {
        InitializeComponent();
        defaultJobsColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(JobsTable);
        defaultBasesColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(BasesTable);
        defaultHistoryColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(HistoryTable);
        DataContext = viewModel;
        ApplyColumnSettings(viewModel.SettingsStore.Current);
        SyncToolbarCommands();
        SyncToggleJobIcon();
        viewModel.AttachUiDispatcher(action =>
        {
            if (DispatcherQueue is { } dq && !dq.HasThreadAccess)
                dq.TryEnqueue(() => action());
            else
                action();
        });

        Loaded += async (_, _) =>
        {
            if (isPageActive) return;
            isPageActive = true;
            viewModel.SettingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
            viewModel.SettingsStore.SettingsChanged += SettingsStore_SettingsChanged;
            ApplyColumnSettings(viewModel.SettingsStore.Current);
            viewModel.PropertyChanged += ViewModel_PropertyChanged;
            viewModel.RowsRebuilding += ViewModel_RowsRebuilding;
            viewModel.RowsRebuilt += ViewModel_RowsRebuilt;
            SyncTabSelector();
            SyncToolbarCommands();
            SyncToggleJobIcon();
            SyncMessageInfoBar();
            SyncHistoryFilterPills();
            UpdateResponsiveLayout(BackupsWorkspace.ActualWidth);
            UpdateEmptyStates();
            UpdateWorkspaceHeight();
            await viewModel.ActivateAsync();
            if (!isPageActive) return;
            if (pendingNavigation is { } req)
            {
                pendingNavigation = null;
                var matchedBase = viewModel.SelectBaseByScope(req);
                SyncTabSelector();
                SyncToolbarCommands();
                SyncTableSelections();
                if (req.OpenNewJobDialog)
                    await OpenJobEditorDialogAsync(matchedBase, existingJob: null);
            }
            SyncTableSelections();
            UpdateEmptyStates();
            UpdateWorkspaceHeight();
        };

        Unloaded += (_, _) =>
        {
            isPageActive = false;
            viewModel.SettingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            viewModel.RowsRebuilding -= ViewModel_RowsRebuilding;
            viewModel.RowsRebuilt -= ViewModel_RowsRebuilt;
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is BackupNavigationRequest req)
        {
            pendingNavigation = req;
            if (isPageActive)
            {
                pendingNavigation = null;
                var matchedBase = viewModel.SelectBaseByScope(req);
                SyncTabSelector();
                SyncTableSelections();
                if (req.OpenNewJobDialog)
                    await OpenJobEditorDialogAsync(matchedBase, existingJob: null);
            }
        }
    }

    private void ViewModel_RowsRebuilding(object? sender, EventArgs e) => syncingSelection = true;

    private void ViewModel_RowsRebuilt(object? sender, EventArgs e)
    {
        SyncTableSelections();
        UpdateEmptyStates();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(BackupsPageViewModel.HasMessage))
            SyncMessageInfoBar();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.SelectedTabTag))
        {
            SyncTabSelector();
            SyncToolbarCommands();
            UpdateWorkspaceHeight();
        }
        if (e.PropertyName is null or nameof(BackupsPageViewModel.HasAnyJobs) or nameof(BackupsPageViewModel.IsActiveDetailsPaneOpen))
            UpdateWorkspaceHeight();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.SelectedJob) or nameof(BackupsPageViewModel.ToggleJobEnabledLabel))
            SyncToggleJobIcon();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.HistoryFilterMode))
            SyncHistoryFilterPills();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.SelectedJob) or nameof(BackupsPageViewModel.SelectedBase) or nameof(BackupsPageViewModel.SelectedHistory))
            SyncTableSelections();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.BasesEmptyStateText) or nameof(BackupsPageViewModel.HistoryEmptyStateText)
            or nameof(BackupsPageViewModel.BasesTabText) or nameof(BackupsPageViewModel.HistoryTabText) or nameof(BackupsPageViewModel.JobsTabText))
        {
            UpdateEmptyStates();
        }
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
        => DispatcherQueue?.TryEnqueue(() => ApplyColumnSettings(settings));

    private void ApplyColumnSettings(AppSettings settings)
    {
        if (JobsTable is not null)
            TableViewColumnChooser.Apply(JobsTable, settings, JobsColumnsKey, defaultJobsColumns);
        if (BasesTable is not null)
            TableViewColumnChooser.Apply(BasesTable, settings, BasesColumnsKey, defaultBasesColumns);
        if (HistoryTable is not null)
            TableViewColumnChooser.Apply(HistoryTable, settings, HistoryColumnsKey, defaultHistoryColumns);
    }

    private void SyncToolbarCommands()
    {
        if (BackupsCommandBar is null) return;
        var tabTag = viewModel.SelectedTabTag ?? BackupsPageViewModel.JobsTabTag;
        if (string.Equals(lastToolbarTabTag, tabTag, StringComparison.Ordinal))
            return;
        lastToolbarTabTag = tabTag;

        ICommandBarElement[] desired = tabTag switch
        {
            BackupsPageViewModel.BasesTabTag =>
            [
                StartBackupCmdButton,
                NewJobCmdButton,
                RestoreCmdButton,
                PrimaryToolbarSeparator,
                RefreshCmdButton,
                DetailsToggleCmdButton,
                GoToInfobasesCmdButton,
                ColumnsCmdButton
            ],
            BackupsPageViewModel.HistoryTabTag =>
            [
                VerifyHistoryCmdButton,
                RestoreCmdButton,
                NewJobCmdButton,
                PrimaryToolbarSeparator,
                RefreshCmdButton,
                DetailsToggleCmdButton,
                ColumnsCmdButton
            ],
            BackupsPageViewModel.SettingsTabTag =>
            [
                NewJobCmdButton,
                RefreshCmdButton,
                GoToInfobasesCmdButton
            ],
            _ =>
            [
                NewJobCmdButton,
                RunJobCmdButton,
                EditJobCmdButton,
                ToggleJobCmdButton,
                DeleteJobCmdButton,
                PrimaryToolbarSeparator,
                RefreshCmdButton,
                DetailsToggleCmdButton,
                ColumnsCmdButton
            ]
        };

        BackupsCommandBar.PrimaryCommands.Clear();
        foreach (var cmd in desired)
            BackupsCommandBar.PrimaryCommands.Add(cmd);
    }

    private void SyncToggleJobIcon()
    {
        var icon = viewModel.SelectedJob?.Job.Enabled == true ? Icon.Pause : Icon.Play;
        if (ToggleJobCmdIcon is not null && ToggleJobCmdIcon.Icon != icon)
            ToggleJobCmdIcon.Icon = icon;
        if (DetailsToggleJobIcon is not null && DetailsToggleJobIcon.Icon != icon)
            DetailsToggleJobIcon.Icon = icon;
    }

    private void ColumnsFlyout_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout) return;
        if (viewModel.IsJobsTabSelected && JobsTable is not null)
            TableViewColumnChooser.PopulateFlyout(flyout, JobsTable, viewModel.SettingsStore, JobsColumnsKey, defaultJobsColumns);
        else if (viewModel.IsBasesTabSelected && BasesTable is not null)
            TableViewColumnChooser.PopulateFlyout(flyout, BasesTable, viewModel.SettingsStore, BasesColumnsKey, defaultBasesColumns);
        else if (viewModel.IsHistoryTabSelected && HistoryTable is not null)
            TableViewColumnChooser.PopulateFlyout(flyout, HistoryTable, viewModel.SettingsStore, HistoryColumnsKey, defaultHistoryColumns);
    }

    private void BackupsWorkspace_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
        UpdateWorkspaceHeight();
    }

    private void WorkspaceScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    private void WorkspaceHeaderStack_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    private void TabHeader_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    // Keep a finite height inside ScrollViewer so WinUI.TableView stays virtualized on normal windows,
    // while compact windows (e.g. 800x600) or expanded banners scroll instead of collapsing tables to 0 px.
    private void UpdateWorkspaceHeight()
    {
        if (WorkspaceScroll is null || WorkspaceContentGrid is null || WorkspaceHeaderStack is null) return;
        var viewport = WorkspaceScroll.ViewportHeight > 0 ? WorkspaceScroll.ViewportHeight : WorkspaceScroll.ActualHeight;
        if (viewport <= 0 || !double.IsFinite(viewport)) return;

        var footerHeight = WorkspaceFooter is { ActualHeight: > 0 } ? WorkspaceFooter.ActualHeight : 38d;
        var tabHeaderHeight = 0d;
        if (viewModel.IsJobsTabSelected)
        {
            tabHeaderHeight = (JobsKpiGrid?.ActualHeight ?? 0d) + 14d
                + (viewModel.HasAnyJobs ? (JobsFiltersGrid?.ActualHeight ?? 0d) + 18d : 0d);
        }
        else if (viewModel.IsBasesTabSelected)
        {
            tabHeaderHeight = (BasesKpiGrid?.ActualHeight ?? 0d) + 14d
                + (BasesFiltersGrid?.ActualHeight ?? 0d) + 18d;
        }
        else if (viewModel.IsHistoryTabSelected)
        {
            tabHeaderHeight = HistoryHeaderStack?.ActualHeight ?? 0d;
        }

        var minTableHeight = viewModel.IsSettingsTabSelected
            ? 240d
            : (viewModel.IsActiveDetailsPaneOpen ? 260d : 200d);
        var target = Math.Max(viewport, WorkspaceHeaderStack.ActualHeight + tabHeaderHeight + footerHeight + minTableHeight);
        if (double.IsNaN(WorkspaceContentGrid.Height) || Math.Abs(WorkspaceContentGrid.Height - target) >= 1d)
            WorkspaceContentGrid.Height = target;
    }

    private void UpdateResponsiveLayout(double containerWidth)
    {
        if (containerWidth <= 0 || JobsKpiGrid is null || BasesKpiGrid is null) return;
        var innerWidth = Math.Max(0, containerWidth - 32);

        var desiredPaneWidth = containerWidth < 880
            ? Math.Max(280d, Math.Min(330d, Math.Floor(containerWidth * 0.45)))
            : 390d;
        if (JobDetailsPaneBorder is not null && Math.Abs(JobDetailsPaneBorder.Width - desiredPaneWidth) >= 1d)
            JobDetailsPaneBorder.Width = desiredPaneWidth;
        if (BaseDetailsPaneBorder is not null && Math.Abs(BaseDetailsPaneBorder.Width - desiredPaneWidth) >= 1d)
            BaseDetailsPaneBorder.Width = desiredPaneWidth;
        if (HistoryDetailsPaneBorder is not null && Math.Abs(HistoryDetailsPaneBorder.Width - desiredPaneWidth) >= 1d)
            HistoryDetailsPaneBorder.Width = desiredPaneWidth;

        var cols = innerWidth < 480 ? 2 : innerWidth < 680 ? 3 : 6;
        var compact = innerWidth < 860;
        Border[] jobsCards = [JobsKpiCard0, JobsKpiCard1, JobsKpiCard2, JobsKpiCard3, JobsKpiCard4, JobsKpiCard5];
        Border[] basesCards = [BasesKpiCard0, BasesKpiCard1, BasesKpiCard2, BasesKpiCard3, BasesKpiCard4, BasesKpiCard5];

        if (kpiCompact != compact)
        {
            kpiCompact = compact;
            var spacing = compact ? 6d : 10d;
            var padding = compact ? new Thickness(8, 6, 8, 6) : new Thickness(12, 8, 12, 8);
            JobsKpiGrid.ColumnSpacing = spacing;
            BasesKpiGrid.ColumnSpacing = spacing;
            foreach (var c in jobsCards) c.Padding = padding;
            foreach (var c in basesCards) c.Padding = padding;
        }
        if (kpiColumns != cols)
        {
            kpiColumns = cols;
            ApplyKpiCardLayout(JobsKpiGrid, jobsCards, cols);
            ApplyKpiCardLayout(BasesKpiGrid, basesCards, cols);
        }

        // Filters: 0 = 4 cols (>= 740), 1 = 2x2 (480..739), 2 = 1x4 (< 480)
        var mode = innerWidth < 480 ? 2 : innerWidth < 740 ? 1 : 0;
        if (filterLayoutMode != mode)
        {
            filterLayoutMode = mode;
            ApplyFourFilterLayout(JobsFiltersGrid, [JobServerFilterCombo, JobModeFilterCombo, JobStatusFilterCombo, JobSearchBox], mode);
            ApplyFourFilterLayout(BasesFiltersGrid, [BaseServerFilterCombo, BaseDbmsFilterCombo, BaseStatusFilterCombo, BaseSearchBox], mode);
        }
    }

    private static void ApplyKpiCardLayout(Grid grid, Border[] cards, int cols)
    {
        grid.RowDefinitions.Clear();
        for (var r = 0; r < 6 / cols; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var span = 6 / cols;
        for (var i = 0; i < cards.Length; i++)
        {
            Grid.SetRow(cards[i], i / cols);
            Grid.SetColumn(cards[i], (i % cols) * span);
            Grid.SetColumnSpan(cards[i], span);
        }
    }

    private static void ApplyFourFilterLayout(Grid grid, FrameworkElement[] controls, int mode)
    {
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        if (mode == 0)
        {
            double[] weights = [1.2, 1.0, 1.0, 2.0];
            foreach (var w in weights)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < controls.Length; i++)
            {
                Grid.SetRow(controls[i], 0);
                Grid.SetColumn(controls[i], i);
                Grid.SetColumnSpan(controls[i], 1);
            }
        }
        else if (mode == 1)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < controls.Length; i++)
            {
                Grid.SetRow(controls[i], i / 2);
                Grid.SetColumn(controls[i], i % 2);
                Grid.SetColumnSpan(controls[i], 1);
            }
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < controls.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(controls[i], i);
                Grid.SetColumn(controls[i], 0);
                Grid.SetColumnSpan(controls[i], 1);
            }
        }
    }

    private void SyncMessageInfoBar()
    {
        if (MessageInfoBar is not null && MessageInfoBar.IsOpen != viewModel.HasMessage)
            MessageInfoBar.IsOpen = viewModel.HasMessage;
    }

    private void SyncTabSelector()
    {
        if (BackupTabSelector is null) return;
        var desired = viewModel.SelectedTabTag switch
        {
            BackupsPageViewModel.BasesTabTag => BasesTabItem,
            BackupsPageViewModel.HistoryTabTag => HistoryTabItem,
            BackupsPageViewModel.SettingsTabTag => SettingsTabItem,
            _ => JobsTabItem
        };
        if (!ReferenceEquals(BackupTabSelector.SelectedItem, desired))
            BackupTabSelector.SelectedItem = desired;
    }

    private void SyncHistoryFilterPills()
    {
        if (HistPillAll is null) return;
        HistPillAll.IsChecked = viewModel.HistoryFilterMode == "all";
        HistPillScheduled.IsChecked = viewModel.HistoryFilterMode == "scheduled";
        HistPillOk.IsChecked = viewModel.HistoryFilterMode == "ok";
        HistPillError.IsChecked = viewModel.HistoryFilterMode == "error";
        HistPillVerified.IsChecked = viewModel.HistoryFilterMode == "verified";
    }

    private void SyncTableSelections()
    {
        syncingSelection = true;
        try
        {
            if (JobsTable is not null && !Equals(JobsTable.SelectedItem, viewModel.SelectedJob))
                JobsTable.SelectedItem = viewModel.SelectedJob;
            if (BasesTable is not null && !Equals(BasesTable.SelectedItem, viewModel.SelectedBase))
                BasesTable.SelectedItem = viewModel.SelectedBase;
            if (HistoryTable is not null && !Equals(HistoryTable.SelectedItem, viewModel.SelectedHistory))
                HistoryTable.SelectedItem = viewModel.SelectedHistory;
        }
        finally
        {
            syncingSelection = false;
        }
    }

    private void UpdateEmptyStates()
    {
        if (BasesEmptyState is not null)
            BasesEmptyState.Visibility = viewModel.InfobaseRows.Count == 0 && !viewModel.IsUpdating ? Visibility.Visible : Visibility.Collapsed;
        if (HistoryEmptyState is not null)
            HistoryEmptyState.Visibility = viewModel.HistoryRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackupTabSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tag)
        {
            viewModel.SelectedTabTag = tag;
            WorkspaceScroll?.ChangeView(null, 0, null, disableAnimation: true);
        }
    }

    private void MessageInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.Message = null;
    }

    // Jobs table handlers.
    private void JobsTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection) return;
        viewModel.SelectedJob = JobsTable.SelectedItem as BackupJobRow;
    }

    private void JobsTable_RowDoubleTapped(object? sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
    {
        if (e.Item is not BackupJobRow row) return;
        if (!Equals(JobsTable.SelectedItem, row)) JobsTable.SelectedItem = row;
        viewModel.OpenJobDetails(row);
    }

    private void OpenJobDetails_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedJob is { } row)
            viewModel.OpenJobDetails(row);
    }

    private void JobsTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not BackupJobRow row) { e.Handled = true; return; }
        if (!Equals(JobsTable.SelectedItem, row)) JobsTable.SelectedItem = row;
        if (!ReferenceEquals(viewModel.SelectedJob, row)) viewModel.SelectedJob = row;
    }

    private void CopySelectedJobRow_Click(object sender, RoutedEventArgs e)
    {
        if (JobsTable is not null && viewModel.SelectedJob is { } row)
            AdminDialogHelpers.CopyTableViewItem(JobsTable, row);
    }

    private void JobsTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(JobsTable, e);

    private void CloseJobDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.IsJobDetailsPaneOpen = false;

    private void ClearJobFilters_Click(object sender, RoutedEventArgs e)
        => viewModel.ClearJobFilters();

    private void SwitchToBasesTab_Click(object sender, RoutedEventArgs e)
        => viewModel.SelectedTabTag = BackupsPageViewModel.BasesTabTag;

    private void CopySelectedJobCommand_Click(object sender, RoutedEventArgs e)
    {
        if (AdminDialogHelpers.CopyText(viewModel.SelectedJobCommandPreview))
            viewModel.ShowMessage("Команда задания скопирована в буфер обмена (секреты скрыты).", InfoBarSeverity.Informational);
    }

    private async void NewJob_Click(object sender, RoutedEventArgs e)
        => await OpenJobEditorDialogAsync(viewModel.SelectedBase?.Row, existingJob: null);

    private async void NewJobForSelectedBase_Click(object sender, RoutedEventArgs e)
        => await OpenJobEditorDialogAsync(viewModel.SelectedBase?.Row, existingJob: null);

    private async void EditSelectedJob_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedJob is { } row)
            await OpenJobEditorDialogAsync(initialBase: null, existingJob: row.Job);
    }

    private async Task OpenJobEditorDialogAsync(ServerInfobaseRow? initialBase, BackupJobProfile? existingJob)
    {
        if (dialogOpen || XamlRoot is null) return;
        var discovered = viewModel.InfobasesViewModel.GetAllDiscoveredRows();
        if (discovered.Count == 0 && existingJob is null)
        {
            viewModel.ShowMessage("Нет подключённых информационных баз. Подключите сервер 1С в разделе «Информационные базы» и нажмите «Обновить».", InfoBarSeverity.Warning);
            return;
        }

        dialogOpen = true;
        try
        {
            var dialog = new BackupJobEditorDialog(viewModel, discovered, initialBase, existingJob, XamlRoot);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.Result is { } res)
            {
                try
                {
                    await viewModel.SaveJobAsync(
                        res.Job,
                        res.DbPasswordToSave,
                        res.SaveDbPassword,
                        res.IbAdminPasswordToSave,
                        res.SaveIbAdminPassword,
                        res.WindowsTaskPassword,
                        res.PreviousTaskName,
                        res.SkipTaskRegistrationIfUnchanged);
                }
                finally
                {
                    res.DbPasswordToSave = null;
                    res.IbAdminPasswordToSave = null;
                    res.WindowsTaskPassword = null;
                }
            }
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private async void RunSelectedJob_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedJob is null || viewModel.IsRunActive) return;
        try
        {
            await viewModel.RunSelectedJobNowAsync();
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Ошибка запуска задания: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void ToggleSelectedJobEnabled_Click(object sender, RoutedEventArgs e)
        => await viewModel.ToggleSelectedJobEnabledAsync();

    private async void SyncSelectedJobScheduler_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null || viewModel.SelectedJob is not { } row) return;
        string? windowsPassword = null;
        if (row.Job.Schedule.LogonMode == BackupSchedulerLogonMode.StoredPassword)
        {
            dialogOpen = true;
            try
            {
                var pwdBox = new PasswordBox { Header = "Пароль от учётной записи Windows", PlaceholderText = "Нужен Планировщику Windows для запуска без входа" };
                var dlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = AdminDialogHelpers.ResolveTheme(XamlRoot),
                    Title = "Синхронизация с Планировщиком Windows",
                    Content = pwdBox,
                    PrimaryButtonText = "Синхронизировать",
                    CloseButtonText = "Отмена",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await dlg.ShowAsync() != ContentDialogResult.Primary)
                    return;
                windowsPassword = pwdBox.Password;
                pwdBox.Password = string.Empty;
                if (string.IsNullOrEmpty(windowsPassword))
                {
                    viewModel.ShowMessage("Для запуска вне зависимости от входа введите пароль от учётной записи Windows.", InfoBarSeverity.Warning);
                    return;
                }
            }
            finally
            {
                dialogOpen = false;
            }
        }

        await viewModel.SyncSelectedJobWithTaskSchedulerAsync(windowsPassword);
    }

    private async void PreflightSelectedJob_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null || viewModel.SelectedJob is not { } row) return;
        dialogOpen = true;
        try
        {
            var result = await viewModel.RunPreflightForSelectedJobAsync();
            var lines = result.Items.Select(static i => $"{(!i.Passed ? "✕" : i.IsWarning ? "!" : "✓")} {i.Title}: {i.Detail}");
            var text = new TextBlock
            {
                Text = string.Join(Environment.NewLine, lines),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            var dlg = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = AdminDialogHelpers.ResolveTheme(XamlRoot),
                Title = $"Проверка доступа · {row.NameText}",
                Content = new ScrollViewer { MaxHeight = 420, Content = text },
                CloseButtonText = "Закрыть",
                DefaultButton = ContentDialogButton.Close
            };
            await dlg.ShowAsync();
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Ошибка проверки задания: {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private async void DeleteSelectedJob_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null || viewModel.SelectedJob is not { } row) return;
        dialogOpen = true;
        try
        {
            var schedNote = row.Job.Schedule.IsScheduled
                ? $" и задача Планировщика Windows «{row.Job.EffectiveTaskName}»"
                : string.Empty;
            var confirmed = await AdminDialogHelpers.ConfirmActionAsync(
                XamlRoot,
                "Удалить задание резервного копирования?",
                $"Будет удалён профиль задания «{row.NameText}»{schedNote}. Уже созданные файлы резервных копий и журнал прогонов останутся нетронутыми.",
                "Удалить задание");
            if (confirmed)
                await viewModel.DeleteSelectedJobAsync();
        }
        finally
        {
            dialogOpen = false;
        }
    }

    // Bases table handlers.
    private void BasesTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection) return;
        viewModel.SelectedBase = BasesTable.SelectedItem as BackupInfobaseRow;
    }

    private void BasesTable_RowDoubleTapped(object? sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
    {
        if (e.Item is not BackupInfobaseRow row) return;
        if (!Equals(BasesTable.SelectedItem, row)) BasesTable.SelectedItem = row;
        viewModel.OpenBaseDetails(row);
    }

    private void OpenBaseDetails_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedBase is { } row)
            viewModel.OpenBaseDetails(row);
    }

    private void BasesTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not BackupInfobaseRow row) { e.Handled = true; return; }
        if (!Equals(BasesTable.SelectedItem, row)) BasesTable.SelectedItem = row;
        if (!ReferenceEquals(viewModel.SelectedBase, row)) viewModel.SelectedBase = row;
    }

    private void HistoryTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection) return;
        viewModel.SelectedHistory = HistoryTable.SelectedItem as BackupHistoryRow;
    }

    private void HistoryTable_RowDoubleTapped(object? sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
    {
        if (e.Item is not BackupHistoryRow row) return;
        if (!Equals(HistoryTable.SelectedItem, row)) HistoryTable.SelectedItem = row;
        viewModel.OpenHistoryDetails(row);
    }

    private void OpenHistoryDetails_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedHistory is { } row)
            viewModel.OpenHistoryDetails(row);
    }

    private void HistoryTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not BackupHistoryRow row) { e.Handled = true; return; }
        if (!Equals(HistoryTable.SelectedItem, row)) HistoryTable.SelectedItem = row;
        if (!ReferenceEquals(viewModel.SelectedHistory, row)) viewModel.SelectedHistory = row;
    }

    private void CopySelectedBaseRow_Click(object sender, RoutedEventArgs e)
    {
        if (BasesTable is not null && viewModel.SelectedBase is { } row)
            AdminDialogHelpers.CopyTableViewItem(BasesTable, row);
    }

    private void BasesTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(BasesTable, e);

    private void HistoryTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(HistoryTable, e);

    private void HistoryFilterPill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton btn && btn.Tag is string mode)
            viewModel.SetHistoryFilter(mode);
        SyncHistoryFilterPills();
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
        => await viewModel.RefreshAllAsync();

    private async void RefreshBaseDetails_Click(object sender, RoutedEventArgs e)
        => await viewModel.LoadSelectedBaseDetailsAsync(forceRefresh: true);

    private void CloseBaseDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.IsBaseDetailsPaneOpen = false;

    private void CloseHistoryDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.IsHistoryDetailsPaneOpen = false;

    private async void RediscoverTools_Click(object sender, RoutedEventArgs e)
    {
        await viewModel.RediscoverToolsAsync();
        viewModel.ShowMessage("Поиск утилит ibcmd.exe и pg_dump.exe завершён.", InfoBarSeverity.Informational);
    }

    private void NavigateToInfobases_Click(object sender, RoutedEventArgs e)
    {
        var row = viewModel.SelectedBase?.Row;
        navigationService.NavigateToInfobases(row?.Profile.Id, row?.Cluster.Uuid, row?.Infobase.Uuid);
    }

    private void OpenHistoryForSelectedBase_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedBase is { } row)
        {
            viewModel.HistorySearchText = row.NameText;
            viewModel.SelectedTabTag = BackupsPageViewModel.HistoryTabTag;
        }
    }

    private async void StartBackup_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null || viewModel.SelectedBase is not { } selected || viewModel.IsRunActive)
            return;

        dialogOpen = true;
        try
        {
            var details = viewModel.SelectedBaseDetails;
            string? racLoadWarning = null;
            string? fallbackSource = null;
            if (details is null || !details.HasDetailedInfo)
            {
                try
                {
                    details = await viewModel.InfobasesViewModel.LoadInfobaseDetailsAsync(selected.Row, forceRefresh: false);
                }
                catch (Exception ex)
                {
                    racLoadWarning = ex.Message;
                    (details, fallbackSource) = viewModel.ResolveBestKnownInfobaseDetails(selected.Row);
                }
            }

            var dialog = new BackupRunDialog(viewModel, selected.Row, details, XamlRoot, racLoadWarning, fallbackSource);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.ResultRequest is { } request)
            {
                _ = ExecuteBackupSafeAsync(request);
            }
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private async Task ExecuteBackupSafeAsync(BackupExecutionRequest request)
    {
        try
        {
            await viewModel.RunBackupAsync(request);
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Ошибка запуска резервного копирования: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
        => await OpenRestoreDialogAsync(viewModel.SelectedBase?.Row, null);

    private async void RestoreFromSelectedHistory_Click(object sender, RoutedEventArgs e)
    {
        var hist = viewModel.SelectedHistory;
        var all = viewModel.InfobasesViewModel.GetAllDiscoveredRows();
        var match = hist is not null
            ? all.FirstOrDefault(r => string.Equals(r.InfobaseKey, hist.Entry.InfobaseKey, StringComparison.OrdinalIgnoreCase))
            : null;
        await OpenRestoreDialogAsync(match ?? viewModel.SelectedBase?.Row, hist?.PrimaryArtifactPath);
    }

    private async Task OpenRestoreDialogAsync(ServerInfobaseRow? initialTarget, string? initialPath)
    {
        if (dialogOpen || XamlRoot is null || viewModel.IsRunActive) return;
        var targets = viewModel.InfobasesViewModel.GetAllDiscoveredRows();
        if (targets.Count == 0)
        {
            viewModel.ShowMessage("Нет подключённых информационных баз для восстановления.", InfoBarSeverity.Warning);
            return;
        }

        dialogOpen = true;
        try
        {
            var dialog = new BackupRestoreDialog(viewModel, targets, initialTarget, initialPath, XamlRoot);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.ResultRequest is { } req)
            {
                _ = ExecuteRestoreSafeAsync(req);
            }
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private async Task ExecuteRestoreSafeAsync(BackupRestoreRequest request)
    {
        try
        {
            await viewModel.RunRestoreAsync(request);
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Ошибка восстановления: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void VerifySelectedHistory_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedHistory is not { CanVerifyPrimaryArtifact: true } row) return;
        BackupDatabaseAuth? msSqlAuth = null;
        if (BackupCommandBuilder.DetectArtifactFormat(row.PrimaryArtifactPath) == BackupArtifactFormat.MsSqlBak)
        {
            var settings = viewModel.SettingsStore.Current;
            var savedPwd = !string.IsNullOrWhiteSpace(row.Entry.DbUser)
                ? viewModel.CredentialStore.GetPassword(BackupCommandBuilder.BuildDatabaseCredentialKey(
                    BackupDbmsKind.MsSqlServer, row.Entry.DbServer, row.Entry.DbName, row.Entry.DbUser))
                : null;
            var useSqlAuth = !string.IsNullOrWhiteSpace(row.Entry.DbUser) && !string.IsNullOrEmpty(savedPwd);
            msSqlAuth = new BackupDatabaseAuth
            {
                UseWindowsAuthentication = !useSqlAuth,
                UserName = useSqlAuth ? row.Entry.DbUser : null,
                Password = useSqlAuth ? savedPwd : null,
                TrustServerCertificate = settings.BackupDefaultTrustServerCertificate
            };
        }

        await viewModel.VerifySelectedHistoryAsync(msSqlAuth);
    }

    private void OpenHistoryFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = viewModel.SelectedHistory?.PrimaryArtifactPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                else
                    viewModel.ShowMessage($"Папка не найдена на этом компьютере: {path}", InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Не удалось открыть папку: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    private void OpenHistoryStoreFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.GetDirectoryName(viewModel.HistoryStore.HistoryFilePath);
        if (string.IsNullOrWhiteSpace(dir)) return;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Не удалось открыть папку журнала: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    private void OpenWindowsTaskScheduler_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskschd.msc") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            viewModel.ShowMessage($"Не удалось открыть Планировщик заданий Windows: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    private async void RegisterEventLogSource_Click(object sender, RoutedEventArgs e)
        => await viewModel.RegisterEventLogSourceAsync();

    private void TestEventLog_Click(object sender, RoutedEventArgs e)
        => viewModel.WriteTestEventLogEntry();

    private void CopySelectedHistoryLog_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedHistory is not { } row) return;
        if (AdminDialogHelpers.CopyText(row.LogText))
            viewModel.ShowMessage("Журнал выполнения скопирован в буфер обмена.", InfoBarSeverity.Informational);
    }

    private async void DeleteSelectedHistory_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null || viewModel.SelectedHistory is not { } row) return;
        dialogOpen = true;
        try
        {
            var confirmed = await AdminDialogHelpers.ConfirmActionAsync(
                XamlRoot,
                "Удалить запись из журнала?",
                $"Будет удалена запись журнала для «{row.InfobaseName}» от {row.TimeText}. Сами файлы резервных копий на диске удалены не будут.",
                "Удалить запись");
            if (confirmed)
                viewModel.DeleteSelectedHistoryEntry();
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private async void ShowActiveRunLog_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null) return;
        dialogOpen = true;
        try
        {
            var dialogMaxWidth = Math.Max(420, Math.Min(820, XamlRoot.Size.Width - 64));
            var contentWidth = Math.Max(340, dialogMaxWidth - 56);
            var logText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(viewModel.ActiveRunLog) ? "Журнал пока пуст." : viewModel.ActiveRunLog,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                FontSize = 12,
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap
            };
            var scroll = new ScrollViewer
            {
                MaxHeight = 460,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12, 10, 14, 10),
                Content = logText
            };
            var border = new Border
            {
                Width = contentWidth,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AdminConsoleDetailCardBorderStyle"],
                Padding = new Thickness(0),
                Child = scroll
            };
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = AdminDialogHelpers.ResolveTheme(XamlRoot),
                Title = viewModel.ActiveRunTitle,
                Content = border,
                PrimaryButtonText = "Копировать лог",
                CloseButtonText = "Закрыть",
                DefaultButton = ContentDialogButton.Close
            };
            dialog.Resources["ContentDialogMaxWidth"] = dialogMaxWidth;
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                AdminDialogHelpers.CopyText(viewModel.ActiveRunLog);
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private void SaveBackupSettings_Click(object sender, RoutedEventArgs e)
        => viewModel.SaveBackupSettings();

    private async void BrowsePgDumpSetting_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".exe");
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(App.MainWindowId);
            InitializeWithWindow.Initialize(picker, hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
                viewModel.SettingPgDumpPath = file.Path;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            viewModel.ShowMessage($"Не удалось выбрать файл pg_dump.exe: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    private async void BrowseRootDirSetting_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(App.MainWindowId);
            InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
                viewModel.SettingDefaultRootDirectory = folder.Path;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            viewModel.ShowMessage($"Не удалось выбрать папку: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    public bool TryRefresh()
    {
        if (dialogOpen || viewModel.IsUpdating) return false;
        _ = viewModel.RefreshAllAsync();
        return true;
    }

    public bool TryFocusSearch()
    {
        if (dialogOpen) return false;
        if (viewModel.IsJobsTabSelected && viewModel.HasAnyJobs && JobSearchBox is not null)
        {
            JobSearchBox.Focus(FocusState.Programmatic);
            JobSearchBox.SelectAll();
            return true;
        }
        if (viewModel.IsBasesTabSelected && BaseSearchBox is not null)
        {
            BaseSearchBox.Focus(FocusState.Programmatic);
            BaseSearchBox.SelectAll();
            return true;
        }
        if (viewModel.IsHistoryTabSelected && HistorySearchBox is not null)
        {
            HistorySearchBox.Focus(FocusState.Programmatic);
            HistorySearchBox.SelectAll();
            return true;
        }
        return false;
    }

    public bool TryHandleEscape()
    {
        if (dialogOpen) return false;
        if (viewModel.IsJobsTabSelected)
        {
            if (viewModel.ShowJobDetailsPane)
            {
                viewModel.IsJobDetailsPaneOpen = false;
                return true;
            }
            if (!string.IsNullOrEmpty(viewModel.JobSearchText))
            {
                viewModel.JobSearchText = string.Empty;
                return true;
            }
            if (viewModel.HasSelectedJob)
            {
                viewModel.SelectedJob = null;
                return true;
            }
        }
        if (viewModel.IsBasesTabSelected)
        {
            if (viewModel.ShowBaseDetailsPane)
            {
                viewModel.IsBaseDetailsPaneOpen = false;
                return true;
            }
            if (!string.IsNullOrEmpty(viewModel.BaseSearchText))
            {
                viewModel.BaseSearchText = string.Empty;
                return true;
            }
            if (viewModel.HasSelectedBase)
            {
                viewModel.SelectedBase = null;
                return true;
            }
        }
        if (viewModel.IsHistoryTabSelected)
        {
            if (viewModel.ShowHistoryDetailsPane)
            {
                viewModel.IsHistoryDetailsPaneOpen = false;
                return true;
            }
            if (!string.IsNullOrEmpty(viewModel.HistorySearchText))
            {
                viewModel.HistorySearchText = string.Empty;
                return true;
            }
            if (viewModel.HasSelectedHistory)
            {
                viewModel.SelectedHistory = null;
                return true;
            }
        }
        if (viewModel.CanDismissActiveRun)
        {
            viewModel.DismissActiveRunCommand.Execute(null);
            return true;
        }
        if (viewModel.HasMessage)
        {
            viewModel.Message = null;
            return true;
        }
        return false;
    }

    public bool TryHandleDelete()
    {
        if (dialogOpen || viewModel.IsRunActive) return false;
        if (viewModel.IsJobsTabSelected && viewModel.SelectedJob is not null)
        {
            DeleteSelectedJob_Click(this, new RoutedEventArgs());
            return true;
        }
        if (viewModel.IsHistoryTabSelected && viewModel.SelectedHistory is not null)
        {
            DeleteSelectedHistory_Click(this, new RoutedEventArgs());
            return true;
        }
        return false;
    }

    public bool TryHandleCopy(bool includeHeaders)
    {
        if (dialogOpen) return false;
        if (viewModel.IsJobsTabSelected && JobsTable is not null)
            return AdminDialogHelpers.CopyTableViewSelection(JobsTable, includeHeaders);
        if (viewModel.IsBasesTabSelected && BasesTable is not null)
            return AdminDialogHelpers.CopyTableViewSelection(BasesTable, includeHeaders);
        if (viewModel.IsHistoryTabSelected && HistoryTable is not null)
            return AdminDialogHelpers.CopyTableViewSelection(HistoryTable, includeHeaders);
        return false;
    }
}
