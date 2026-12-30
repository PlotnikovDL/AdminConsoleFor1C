using AdminConsoleFor1C.App.Controls;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using Windows.UI.Core;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class SessionsPage : Page, ISectionShortcutHandler
{
    private const string ColumnsTableKey = "sessions";
    private readonly SessionsPageViewModel viewModel = App.Services.GetRequiredService<SessionsPageViewModel>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(AppSettings.DefaultDataAutoRefreshSeconds) };
    private readonly HashSet<string> preservedSelectionKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> defaultVisibleColumns;
    private ServerSessionRow? contextMenuSession;
    private ServerSessionRow[] contextTerminateTargets = [];
    private bool dialogOpen;
    private bool isPageActive;
    private bool restoringSelection;
    private int activationGeneration;

    public SessionsPage()
    {
        InitializeComponent();
        defaultVisibleColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(SessionsTable);
        EnsureEmptyCornerHeaderWidth();
        SessionsTable.Loaded += (_, _) => EnsureEmptyCornerHeaderWidth();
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
            viewModel.ScopeConnectionChanged += ViewModel_ScopeConnectionChanged;
            viewModel.SessionsRebuilding += ViewModel_SessionsRebuilding;
            viewModel.SessionsRebuilt += ViewModel_SessionsRebuilt;
            SyncMessageInfoBar();
            UpdateResponsiveWorkspace();
            await viewModel.ActivateAsync();
            if (!isPageActive || generation != activationGeneration) return;
            timer.Start();
            UpdateSelection();
            UpdateWorkspaceHeight();
        };
        Unloaded += (_, _) =>
        {
            isPageActive = false;
            activationGeneration++;
            timer.Stop();
            settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
            viewModel.PropertyChanged -= ViewModel_Changed;
            viewModel.ScopeConnectionChanged -= ViewModel_ScopeConnectionChanged;
            viewModel.SessionsRebuilding -= ViewModel_SessionsRebuilding;
            viewModel.SessionsRebuilt -= ViewModel_SessionsRebuilt;
        };
        timer.Tick += async (_, _) =>
        {
            if (isPageActive && viewModel.IsAutoRefreshEnabled && !dialogOpen && viewModel.CanEdit)
                await viewModel.RefreshScopeCommand.ExecuteAsync(null);
        };
    }

    private void ApplySettings(AppSettings settings)
    {
        var seconds = settings.DataAutoRefreshIntervalSeconds;
        timer.Interval = TimeSpan.FromSeconds(seconds);
        if (AutoRefresh is not null)
            ToolTipService.SetToolTip(AutoRefresh, $"Обновлять текущую область каждые {seconds} с с сохранением выделения");
        if (SessionsTable is not null)
            TableViewColumnChooser.Apply(SessionsTable, settings, ColumnsTableKey, defaultVisibleColumns);
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
        => DispatcherQueue?.TryEnqueue(() => ApplySettings(settings));

    private void WorkspaceScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateResponsiveWorkspace();

    private void WorkspaceHeaderStack_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    private void UpdateResponsiveWorkspace()
    {
        if (WorkspaceScroll is not null && SessionDetailsPane is not null && WorkspaceScroll.ActualWidth > 0)
        {
            var width = WorkspaceScroll.ActualWidth;
            var desiredPaneWidth = width < 880
                ? Math.Max(280d, Math.Min(330d, Math.Floor(width * 0.45)))
                : 356d;
            if (Math.Abs(SessionDetailsPane.Width - desiredPaneWidth) >= 1d)
                SessionDetailsPane.Width = desiredPaneWidth;
        }
        UpdateWorkspaceHeight();
    }

    // Keep a finite height inside ScrollViewer so WinUI.TableView stays virtualized on normal windows,
    // while compact windows (e.g. 800x600) or expanded error bars scroll instead of collapsing the table onto headers.
    private void UpdateWorkspaceHeight()
    {
        if (WorkspaceScroll is null || WorkspaceContentGrid is null || WorkspaceHeaderStack is null) return;
        var viewport = WorkspaceScroll.ViewportHeight > 0 ? WorkspaceScroll.ViewportHeight : WorkspaceScroll.ActualHeight;
        if (viewport <= 0 || !double.IsFinite(viewport)) return;
        var footerHeight = WorkspaceFooter is { ActualHeight: > 0 } ? WorkspaceFooter.ActualHeight : 38d;
        var minBodyHeight = viewModel.HasDetailsSession ? 260d : 180d;
        var target = Math.Max(viewport, WorkspaceHeaderStack.ActualHeight + footerHeight + minBodyHeight);
        if (double.IsNaN(WorkspaceContentGrid.Height) || Math.Abs(WorkspaceContentGrid.Height - target) >= 1d)
            WorkspaceContentGrid.Height = target;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is ScopeNavigationRequest request)
        {
            preservedSelectionKeys.Clear();
            viewModel.SelectScope(request.ServerId, request.ClusterUuid, request.InfobaseUuid);
        }
        else if (e.Parameter is SessionsNavigationRequest sessionsRequest)
        {
            preservedSelectionKeys.Clear();
            if (sessionsRequest.ServerId is not null)
                viewModel.SelectScope(sessionsRequest.ServerId, null, null);
            if (sessionsRequest.FilterBlockedOnly)
                viewModel.FilterBlockedOnly = true;
        }
    }

    private void ViewModel_ScopeConnectionChanged(object? sender, EventArgs e)
    {
        preservedSelectionKeys.Clear();
        if (SessionsTable is not null)
        {
            restoringSelection = true;
            try { SessionsTable.SelectedItems.Clear(); }
            finally { restoringSelection = false; }
        }
        UpdateSelection();
    }

    private void ViewModel_SessionsRebuilding(object? sender, EventArgs e)
    {
        restoringSelection = true;
        if (SessionsTable is not null)
        {
            preservedSelectionKeys.Clear();
            foreach (var row in SessionsTable.SelectedItems.OfType<ServerSessionRow>())
                preservedSelectionKeys.Add(row.SessionKey);
        }
    }

    private void ViewModel_SessionsRebuilt(object? sender, EventArgs e)
    {
        try
        {
            if (SessionsTable is not null && preservedSelectionKeys.Count > 0)
            {
                foreach (var row in viewModel.Sessions)
                {
                    if (preservedSelectionKeys.Contains(row.SessionKey) && !SessionsTable.SelectedItems.Contains(row))
                        SessionsTable.SelectedItems.Add(row);
                }
            }
        }
        finally
        {
            restoringSelection = false;
            UpdateSelection();
        }
    }

    private void ViewModel_Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(SessionsPageViewModel.HasMessage))
            SyncMessageInfoBar();
        if (e.PropertyName is null or nameof(SessionsPageViewModel.HasDetailsSession))
            UpdateWorkspaceHeight();
        if (!restoringSelection) UpdateSelection();
    }

    private void SyncMessageInfoBar()
    {
        if (MessageInfoBar is not null && MessageInfoBar.IsOpen != viewModel.HasMessage)
            MessageInfoBar.IsOpen = viewModel.HasMessage;
    }

    private void Sessions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (restoringSelection) return;
        if (e.AddedItems?.OfType<ServerSessionRow>().LastOrDefault() is { } added)
        {
            viewModel.PrimarySelectedSession = added;
            if (viewModel.HasDetailsSession)
                viewModel.DetailsSession = added;
        }
        else if (SessionsTable is not null)
        {
            var fallback = SessionsTable.SelectedItems.OfType<ServerSessionRow>().LastOrDefault();
            viewModel.PrimarySelectedSession = fallback;
            if (viewModel.DetailsSession is { } current
                && e.RemovedItems?.OfType<ServerSessionRow>()
                    .Any(r => string.Equals(r.SessionKey, current.SessionKey, StringComparison.OrdinalIgnoreCase)) == true)
            {
                viewModel.DetailsSession = fallback;
            }
        }
        UpdateSelection();
    }

    private void SessionsTable_RowDoubleTapped(object? sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
    {
        if (e.Item is not ServerSessionRow row) return;
        viewModel.DetailsSession = row;
    }

    private void MoreActionsFlyout_Opening(object? sender, object e)
    {
        if (ServerConnectionsSubMenu is not null)
        {
            AdminDialogHelpers.PopulateServerConnectionMenuItems(
                ServerConnectionsSubMenu.Items,
                viewModel.Connections,
                viewModel.SelectedConnection,
                viewModel.CanEdit,
                () => viewModel.RefreshAllCommand.ExecuteAsync(null),
                EditConnectionAsync,
                RemoveConnectionAsync,
                serviceName => navigationService.NavigateToAgents(serviceName));
        }

        if (ColumnsSubMenu is not null && SessionsTable is not null)
            TableViewColumnChooser.PopulateItems(ColumnsSubMenu.Items, SessionsTable, settingsStore, ColumnsTableKey, defaultVisibleColumns);
    }

    private void SessionsTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not ServerSessionRow row)
        {
            e.Handled = true;
            return;
        }

        contextMenuSession = row;
        var selectedRows = SessionsTable.SelectedItems.OfType<ServerSessionRow>().ToArray();
        var isRowSelected = selectedRows.Any(r => string.Equals(r.SessionKey, row.SessionKey, StringComparison.OrdinalIgnoreCase));
        if (isRowSelected && selectedRows.Length > 1)
        {
            contextTerminateTargets = selectedRows;
            ContextTerminateItem.Text = $"Завершить выбранные ({selectedRows.Length})…";
        }
        else
        {
            contextTerminateTargets = [row];
            ContextTerminateItem.Text = "Завершить сеанс…";
        }

        ContextOpenInfobaseItem.IsEnabled = row.CanOpenInfobase;
        ContextFilterUserItem.IsEnabled = !string.IsNullOrWhiteSpace(row.Session.UserName);
        ContextTerminateItem.IsEnabled = viewModel.CanEdit && !viewModel.HasPatchWarningFor(contextTerminateTargets);
    }

    private void ContextShowDetails_Click(object sender, RoutedEventArgs e)
    {
        if (contextMenuSession is { } row)
            viewModel.DetailsSession = row;
    }

    private void ContextOpenInfobase_Click(object sender, RoutedEventArgs e)
    {
        if (contextMenuSession is { CanOpenInfobase: true } row)
            navigationService.NavigateToInfobases(row.Profile.Id, row.ClusterUuid, row.Session.InfobaseUuid);
    }

    private void ContextFilterUser_Click(object sender, RoutedEventArgs e)
    {
        if (contextMenuSession?.Session.UserName is { Length: > 0 } userName)
            viewModel.SearchText = userName;
    }

    private void ContextCopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (SessionsTable is null || contextMenuSession is not { } row) return;
        if (AdminDialogHelpers.CopyTableViewItem(SessionsTable, row))
            viewModel.ShowMessage("Строка сеанса скопирована в буфер обмена.", InfoBarSeverity.Informational);
        else
            viewModel.ShowMessage("Не удалось скопировать строку в буфер обмена.", InfoBarSeverity.Warning);
    }

    private async void ContextTerminate_Click(object sender, RoutedEventArgs e)
        => await TerminateRowsAsync(contextTerminateTargets);

    private void CloseDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.DetailsSession = null;

    private async void TerminateDetailsSession_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.DetailsSession is { } row)
            await TerminateRowsAsync([row]);
    }

    private void OpenDetailsInfobase_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.DetailsSession is { CanOpenInfobase: true } row)
            navigationService.NavigateToInfobases(row.Profile.Id, row.ClusterUuid, row.Session.InfobaseUuid);
    }

    private void CopyDetailsSummary_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.DetailsSession is not { } row) return;
        if (AdminDialogHelpers.CopyText(row.BuildSummaryText()))
            viewModel.ShowMessage("Сводка сеанса скопирована в буфер обмена.", InfoBarSeverity.Informational);
        else
            viewModel.ShowMessage("Не удалось скопировать сводку сеанса в буфер обмена.", InfoBarSeverity.Warning);
    }

    private void SessionsTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(SessionsTable, e);

    private void EnsureEmptyCornerHeaderWidth()
    {
        if (SessionsTable is null) return;
        var isEmpty = viewModel.Sessions.Count == 0;
        if (isEmpty && SessionsTable.CellsHorizontalOffset < 44d)
            SessionsTable.SetValue(WinUI.TableView.TableView.CellsHorizontalOffsetProperty, 44d);

        // WinUI.TableView 1.4.1 ignores CornerButtonMode when SelectionMode=Multiple and sets its built-in
        // corner checkbox to indeterminate [-] when Items.Count == 0. Keep it permanently suppressed because
        // the labeled SelectAllCheckBox above the table is the single accessible control (AutomationId=SelectAllSessions).
        SuppressBuiltInCornerCheckBox();
    }

    private void SuppressBuiltInCornerCheckBox()
    {
        var corner = FindDescendantByName<CheckBox>(SessionsTable, "selectAllCheckBox");
        if (corner is null) return;
        corner.Opacity = 0;
        corner.IsHitTestVisible = false;
        corner.IsTabStop = false;
        AutomationProperties.SetAccessibilityView(corner, AccessibilityView.Raw);
    }

    private static T? FindDescendantByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name) return match;
            var nested = FindDescendantByName<T>(child, name);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void MessageInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.Message = null;
    }

    private void SelectAll_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.C || SessionsTable is null) return;
        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        var altDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);
        if (!ctrlDown || altDown) return;
        var shiftDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        if (AdminDialogHelpers.CopyTableViewSelection(SessionsTable, includeHeaders: shiftDown))
            e.Handled = true;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (SessionsTable is null) return;
        restoringSelection = true;
        try
        {
            if (SelectAllCheckBox.IsChecked == true)
            {
                SessionsTable.SelectAll();
            }
            else
            {
                var detailsWasSelected = viewModel.DetailsSession is { } current
                    && SessionsTable.SelectedItems.OfType<ServerSessionRow>()
                        .Any(r => string.Equals(r.SessionKey, current.SessionKey, StringComparison.OrdinalIgnoreCase));
                SessionsTable.DeselectAll();
                SelectAllCheckBox.IsChecked = false;
                if (detailsWasSelected)
                    viewModel.DetailsSession = null;
            }
        }
        finally
        {
            restoringSelection = false;
            UpdateSelection();
        }
    }

    private void UpdateSelection()
    {
        if (TerminateButton is null || SessionsTable is null || SelectionStatus is null || EmptyState is null) return;
        var selectedRows = SessionsTable.SelectedItems.OfType<ServerSessionRow>().ToArray();
        var count = selectedRows.Length;
        var total = viewModel.Sessions.Count;
        if (viewModel.PrimarySelectedSession is not { } primary
            || !selectedRows.Any(r => string.Equals(r.SessionKey, primary.SessionKey, StringComparison.OrdinalIgnoreCase)))
        {
            viewModel.PrimarySelectedSession = selectedRows.LastOrDefault();
        }
        var blockedByPatchWarning = count > 0 && viewModel.HasPatchWarningFor(selectedRows);
        TerminateButton.IsEnabled = viewModel.CanEdit && count > 0 && !blockedByPatchWarning;
        var label = count == 0 ? "Завершить" : $"Завершить ({count})";
        if (TerminateButtonText is not null)
            TerminateButtonText.Text = label;
        AutomationProperties.SetName(TerminateButton, count == 0 ? "Завершить выбранные сеансы" : $"Завершить выбранные сеансы ({count})");
        var hint = blockedByPatchWarning
            ? "Для завершения сеанса выберите точную сборку платформы (совпадающую до 4-й цифры)."
            : count == 0 ? "Выберите сеансы для завершения" : $"Выбрано сеансов: {count} из {total}";
        SelectionStatus.Text = hint;
        ToolTipService.SetToolTip(TerminateButton, blockedByPatchWarning ? hint : null);

        EnsureEmptyCornerHeaderWidth();

        if (SelectAllCheckBox is not null)
        {
            SelectAllCheckBox.IsEnabled = total > 0;
            SelectAllCheckBox.IsChecked = total == 0 || count == 0 ? false : count == total ? true : null;
        }

        var showEmpty = total == 0 && !viewModel.IsBusy;
        if (EmptyStatePanel is not null)
            EmptyStatePanel.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Text = viewModel.EmptyStateText;
    }

    private async void AddConnection_Click(object sender, RoutedEventArgs e) => await EditConnectionAsync(null);

    private async Task EditConnectionAsync(OneCServerConnectionProfile? profile)
    {
        if (dialogOpen || !viewModel.CanEdit) return;
        dialogOpen = true;
        try
        {
            var dialog = new ServerConnectionDialog(viewModel.Registry, XamlRoot, profile);
            await dialog.ShowAsync();
            if (dialog.Saved)
            {
                if (dialog.SavedConnectionId is { } savedId)
                    viewModel.Scope.SelectServer(savedId);
                await viewModel.RefreshScopeCommand.ExecuteAsync(null);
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

    private async void Terminate_Click(object sender, RoutedEventArgs e)
        => await TerminateSelectedAsync();

    private async Task TerminateSelectedAsync()
        => await TerminateRowsAsync(SessionsTable.SelectedItems.OfType<ServerSessionRow>().ToArray());

    private async Task TerminateRowsAsync(IReadOnlyList<ServerSessionRow> rows)
    {
        if (dialogOpen || !viewModel.CanEdit) return;
        if (rows.Count == 0 || viewModel.HasPatchWarningFor(rows)) return;
        dialogOpen = true;
        try
        {
            var reason = await AdminDialogHelpers.ConfirmTerminateSessionsAsync(XamlRoot, rows);
            if (reason is not null)
                await viewModel.TerminateAsync(rows, reason);
        }
        finally { dialogOpen = false; }
    }

    public bool TryRefresh()
    {
        if (dialogOpen || !viewModel.RefreshScopeCommand.CanExecute(null)) return false;
        viewModel.RefreshScopeCommand.Execute(null);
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
        if (viewModel.HasDetailsSession)
        {
            viewModel.DetailsSession = null;
            return true;
        }
        if (SessionsTable?.SelectedItems.Count > 0)
        {
            restoringSelection = true;
            try { SessionsTable.DeselectAll(); }
            finally
            {
                restoringSelection = false;
                UpdateSelection();
            }
            return true;
        }
        return ScopeFilterBar?.TryClearSearch() == true;
    }

    public bool TryHandleDelete()
    {
        if (dialogOpen || TerminateButton is null || !TerminateButton.IsEnabled)
            return false;
        _ = TerminateSelectedAsync();
        return true;
    }

    public bool TryHandleCopy(bool includeHeaders)
        => SessionsTable is not null && AdminDialogHelpers.CopyTableViewSelection(SessionsTable, includeHeaders);
}
