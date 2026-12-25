using System.Collections.Specialized;
using System.ComponentModel;
using AdminConsoleFor1C.App.Controls;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class ClustersPage : Page, ISectionShortcutHandler
{
    private const string ColumnsTableKey = "clusters";
    private readonly ClustersPageViewModel viewModel = App.Services.GetRequiredService<ClustersPageViewModel>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(AppSettings.DefaultDataAutoRefreshSeconds) };
    private readonly HashSet<string> defaultVisibleColumns;
    private WinUI.TableView.TableView? contextSubTable;
    private object? contextSubItem;
    private bool dialogOpen;
    private bool isPageActive;
    private bool syncingSelection;
    private int activationGeneration;
    private int? filterColumns;
    private bool? parametersSingleColumn;

    public ClustersPage()
    {
        InitializeComponent();
        defaultVisibleColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(ClustersTable);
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
            viewModel.ClustersRebuilding += ViewModel_ClustersRebuilding;
            viewModel.ClustersRebuilt += ViewModel_ClustersRebuilt;
            viewModel.SelectedServers.CollectionChanged += SubCollection_Changed;
            viewModel.SelectedManagers.CollectionChanged += SubCollection_Changed;
            viewModel.SelectedProcesses.CollectionChanged += SubCollection_Changed;
            SyncMessageInfoBar();
            UpdateFilterLayout(FiltersHost.ActualWidth);
            UpdateSelectedTab();
            SyncTableSelectionFromViewModel();
            UpdateLayoutState();
            UpdateWorkspaceHeight();
            await viewModel.ActivateAsync();
            if (!isPageActive || generation != activationGeneration) return;
            SyncTableSelectionFromViewModel();
            UpdateLayoutState();
            timer.Start();
        };
        Unloaded += (_, _) =>
        {
            isPageActive = false;
            activationGeneration++;
            timer.Stop();
            settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
            viewModel.PropertyChanged -= ViewModel_Changed;
            viewModel.ClustersRebuilding -= ViewModel_ClustersRebuilding;
            viewModel.ClustersRebuilt -= ViewModel_ClustersRebuilt;
            viewModel.SelectedServers.CollectionChanged -= SubCollection_Changed;
            viewModel.SelectedManagers.CollectionChanged -= SubCollection_Changed;
            viewModel.SelectedProcesses.CollectionChanged -= SubCollection_Changed;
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
            ToolTipService.SetToolTip(AutoRefresh, $"Обновлять кластеры каждые {seconds} с, пока раздел открыт");
        if (ClustersTable is not null)
            TableViewColumnChooser.Apply(ClustersTable, settings, ColumnsTableKey, defaultVisibleColumns);
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
        => DispatcherQueue?.TryEnqueue(() => ApplySettings(settings));

    private void FiltersHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateFilterLayout(e.NewSize.Width);
        UpdateWorkspaceHeight();
    }

    private void WorkspaceScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    private void WorkspaceHeaderStack_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    // Keep a finite height inside ScrollViewer so WinUI.TableView stays virtualized on normal windows,
    // while compact windows (e.g. 800x600) or expanded error bars scroll smoothly instead of clipping panes.
    private void UpdateWorkspaceHeight()
    {
        if (WorkspaceScroll is null || WorkspaceContentGrid is null || WorkspaceHeaderStack is null) return;
        var viewport = WorkspaceScroll.ViewportHeight > 0 ? WorkspaceScroll.ViewportHeight : WorkspaceScroll.ActualHeight;
        if (viewport <= 0 || !double.IsFinite(viewport)) return;
        var footerHeight = WorkspaceFooter is { ActualHeight: > 0 } ? WorkspaceFooter.ActualHeight : 38d;
        var minBodyHeight = viewModel.HasSelectedCluster ? 348d : 180d;
        var target = Math.Max(viewport, WorkspaceHeaderStack.ActualHeight + footerHeight + minBodyHeight);
        if (double.IsNaN(WorkspaceContentGrid.Height) || Math.Abs(WorkspaceContentGrid.Height - target) >= 1d)
            WorkspaceContentGrid.Height = target;
    }

    private void UpdateFilterLayout(double containerWidth)
    {
        if (FiltersGrid is null || containerWidth <= 0) return;
        var width = Math.Max(0, Math.Min(920, containerWidth - 32));
        FiltersGrid.Width = width;
        var columns = width < 600 ? 1 : 2;
        if (filterColumns != columns)
        {
            filterColumns = columns;
            FiltersGrid.RowDefinitions.Clear();
            FiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (columns == 1)
            {
                FiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FiltersGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(ServerFilter, 0);
                Grid.SetColumn(ServerFilter, 0);
                Grid.SetColumnSpan(ServerFilter, 2);
                Grid.SetRow(SearchBox, 1);
                Grid.SetColumn(SearchBox, 0);
                Grid.SetColumnSpan(SearchBox, 2);
            }
            else
            {
                FiltersGrid.ColumnDefinitions[1].Width = new GridLength(1.6, GridUnitType.Star);
                Grid.SetRow(ServerFilter, 0);
                Grid.SetColumn(ServerFilter, 0);
                Grid.SetColumnSpan(ServerFilter, 1);
                Grid.SetRow(SearchBox, 0);
                Grid.SetColumn(SearchBox, 1);
                Grid.SetColumnSpan(SearchBox, 1);
            }
        }

        if (ParametersGrid is not null)
        {
            var paramsWidth = Math.Max(0, Math.Min(1120, containerWidth - 16));
            ParametersGrid.Width = paramsWidth;
            var singleColumn = paramsWidth < 640;
            if (parametersSingleColumn != singleColumn)
            {
                parametersSingleColumn = singleColumn;
                ParametersGrid.RowDefinitions.Clear();
                ParametersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                ParametersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FrameworkElement[] cards = [ParamsMainCard, ParamsBalanceCard, ParamsMemoryCard, ParamsHealthCard];
                if (singleColumn)
                {
                    ParametersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    ParametersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    for (var i = 0; i < cards.Length; i++)
                    {
                        Grid.SetRow(cards[i], i);
                        Grid.SetColumn(cards[i], 0);
                        Grid.SetColumnSpan(cards[i], 2);
                    }
                }
                else
                {
                    for (var i = 0; i < cards.Length; i++)
                    {
                        Grid.SetRow(cards[i], i / 2);
                        Grid.SetColumn(cards[i], i % 2);
                        Grid.SetColumnSpan(cards[i], 1);
                    }
                }
            }
        }
    }

    private void ViewModel_ClustersRebuilding(object? sender, EventArgs e) => syncingSelection = true;

    private void ViewModel_ClustersRebuilt(object? sender, EventArgs e)
    {
        SyncTableSelectionFromViewModel();
        syncingSelection = false;
        UpdateLayoutState();
    }

    private void SubCollection_Changed(object? sender, NotifyCollectionChangedEventArgs e)
        => UpdateSubTableEmptyStates();

    private void SyncTableSelectionFromViewModel()
    {
        if (ClustersTable is null) return;
        var previous = syncingSelection;
        syncingSelection = true;
        try
        {
            var desired = viewModel.SelectedCluster is { } row
                ? viewModel.Clusters.FirstOrDefault(r => r.ClusterKey == row.ClusterKey)
                : null;
            if (!Equals(ClustersTable.SelectedItem, desired))
                ClustersTable.SelectedItem = desired;
        }
        finally { syncingSelection = previous; }
    }

    private void ClustersTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection) return;
        viewModel.SelectedCluster = ClustersTable.SelectedItem as ClusterRow;
    }

    private void ClustersTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not ClusterRow row)
        {
            e.Handled = true;
            return;
        }
        if (!Equals(ClustersTable.SelectedItem, row))
            ClustersTable.SelectedItem = row;
        if (!ReferenceEquals(viewModel.SelectedCluster, row))
            viewModel.SelectedCluster = row;
        if (ContextCopyClusterAddressItem is not null)
            ContextCopyClusterAddressItem.IsEnabled = !string.IsNullOrWhiteSpace(row.Cluster.Host) && row.Cluster.Port is not null;
        var conn = viewModel.Connections.FirstOrDefault(c => c.Profile.Id == row.Profile.Id);
        if (ContextEditClusterServerItem is not null)
            ContextEditClusterServerItem.IsEnabled = viewModel.CanEdit && conn is not null;
        if (ContextOpenClusterServiceItem is not null)
            ContextOpenClusterServiceItem.Visibility = conn?.LocalService is not null ? Visibility.Visible : Visibility.Collapsed;
        if (ContextRemoveClusterServerItem is not null)
        {
            ContextRemoveClusterServerItem.Visibility = conn is { IsDiscovered: false } ? Visibility.Visible : Visibility.Collapsed;
            ContextRemoveClusterServerItem.IsEnabled = viewModel.CanEdit;
        }
    }

    private void ConnectionFlyout_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout) return;
        AdminDialogHelpers.PopulateServerConnectionMenu(
            flyout,
            viewModel.Connections,
            viewModel.SelectedServer,
            viewModel.CanEdit,
            () => viewModel.RefreshAllCommand.ExecuteAsync(null),
            EditServerAsync,
            RemoveConnectionAsync,
            serviceName => navigationService.NavigateToAgents(serviceName));
    }

    private async void ContextEditClusterServer_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedCluster is not { } row) return;
        var conn = viewModel.Connections.FirstOrDefault(c => c.Profile.Id == row.Profile.Id);
        if (conn is not null)
            await EditServerAsync(conn.Profile);
    }

    private void ContextOpenClusterService_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedCluster is not { } row) return;
        var conn = viewModel.Connections.FirstOrDefault(c => c.Profile.Id == row.Profile.Id);
        if (conn?.LocalService is { } svc)
            navigationService.NavigateToAgents(svc.Name);
    }

    private async void ContextRemoveClusterServer_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedCluster is not { } row) return;
        var conn = viewModel.Connections.FirstOrDefault(c => c.Profile.Id == row.Profile.Id);
        if (conn is { IsDiscovered: false })
            await RemoveConnectionAsync(conn);
    }

    private void ColumnsFlyout_Opening(object? sender, object e)
    {
        if (sender is MenuFlyout flyout && ClustersTable is not null)
            TableViewColumnChooser.PopulateFlyout(flyout, ClustersTable, settingsStore, ColumnsTableKey, defaultVisibleColumns);
    }

    private void CopyClusterAddress_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedCluster is not { } row) return;
        if (string.IsNullOrWhiteSpace(row.Cluster.Host) || row.Cluster.Port is null) return;
        var host = row.Cluster.Host.Trim();
        var address = host.Contains(':') && !host.StartsWith('[')
            ? $"[{host}]:{row.Cluster.Port}"
            : $"{host}:{row.Cluster.Port}";
        if (AdminDialogHelpers.CopyText(address))
            viewModel.ShowMessage($"Адрес кластера скопирован: {address}", InfoBarSeverity.Success);
        else
            viewModel.ShowMessage("Не удалось скопировать адрес кластера в буфер обмена.", InfoBarSeverity.Warning);
    }

    private void CopyClusterRow_Click(object sender, RoutedEventArgs e)
    {
        if (ClustersTable is null || viewModel.SelectedCluster is not { } row) return;
        if (AdminDialogHelpers.CopyTableViewItem(ClustersTable, row))
            viewModel.ShowMessage($"Строка кластера «{row.NameText}» скопирована в буфер обмена.", InfoBarSeverity.Informational);
        else
            viewModel.ShowMessage("Не удалось скопировать строку в буфер обмена.", InfoBarSeverity.Warning);
    }

    private void SubTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (sender is not WinUI.TableView.TableView table || e.Item is null)
        {
            e.Handled = true;
            return;
        }
        contextSubTable = table;
        contextSubItem = e.Item;
    }

    private void CopySubTableRow_Click(object sender, RoutedEventArgs e)
    {
        if (contextSubTable is null || contextSubItem is null) return;
        if (AdminDialogHelpers.CopyTableViewItem(contextSubTable, contextSubItem))
            viewModel.ShowMessage("Строка скопирована в буфер обмена.", InfoBarSeverity.Informational);
        else
            viewModel.ShowMessage("Не удалось скопировать строку в буфер обмена.", InfoBarSeverity.Warning);
    }

    private void ViewModel_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(ClustersPageViewModel.HasMessage))
            SyncMessageInfoBar();
        if (e.PropertyName is nameof(ClustersPageViewModel.SelectedCluster) && !syncingSelection)
            SyncTableSelectionFromViewModel();
        if (e.PropertyName is null
            or nameof(ClustersPageViewModel.HasSelectedCluster)
            or nameof(ClustersPageViewModel.IsBusy)
            or nameof(ClustersPageViewModel.EmptyStateText)
            or nameof(ClustersPageViewModel.IsLoadingTopology)
            or nameof(ClustersPageViewModel.HasLoadedTopology)
            or nameof(ClustersPageViewModel.ServersEmptyText)
            or nameof(ClustersPageViewModel.ManagersEmptyText)
            or nameof(ClustersPageViewModel.ProcessesEmptyText))
        {
            UpdateLayoutState();
        }
    }

    private void SyncMessageInfoBar()
    {
        if (MessageInfoBar is not null && MessageInfoBar.IsOpen != viewModel.HasMessage)
            MessageInfoBar.IsOpen = viewModel.HasMessage;
    }

    private void UpdateLayoutState()
    {
        if (EmptyState is null || ClusterDetailsPane is null) return;
        var hasSelected = viewModel.HasSelectedCluster;
        ClusterDetailsPane.Visibility = hasSelected ? Visibility.Visible : Visibility.Collapsed;
        ClustersRow.Height = new GridLength(1.0, GridUnitType.Star);
        ClustersRow.MinHeight = hasSelected ? 108 : 76;
        ClustersRow.MaxHeight = hasSelected ? 220 : double.PositiveInfinity;
        DetailsRow.Height = hasSelected ? new GridLength(2.2, GridUnitType.Star) : new GridLength(0);
        DetailsRow.MinHeight = hasSelected ? 200 : 0;

        EmptyState.Visibility = viewModel.Clusters.Count == 0 && !viewModel.IsBusy
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (EmptyState.Visibility == Visibility.Visible)
            EmptyState.Text = viewModel.EmptyStateText;

        UpdateSubTableEmptyStates();
        UpdateWorkspaceHeight();
    }

    private void UpdateSubTableEmptyStates()
    {
        if (ServersEmptyState is null || ManagersEmptyState is null || ProcessesEmptyState is null) return;
        var loading = viewModel.IsLoadingTopology;
        ServersEmptyState.Visibility = !loading && viewModel.SelectedServers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagersEmptyState.Visibility = !loading && viewModel.SelectedManagers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProcessesEmptyState.Visibility = !loading && viewModel.SelectedProcesses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClusterDetailsSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        => UpdateSelectedTab();

    private void UpdateSelectedTab()
    {
        if (ServersPanel is null || ManagersPanel is null || ProcessesPanel is null || ParametersPanel is null)
            return;
        var tag = ClusterDetailsSelector?.SelectedItem?.Tag as string ?? "servers";
        ServersPanel.Visibility = tag == "servers" ? Visibility.Visible : Visibility.Collapsed;
        ManagersPanel.Visibility = tag == "managers" ? Visibility.Visible : Visibility.Collapsed;
        ProcessesPanel.Visibility = tag == "processes" ? Visibility.Visible : Visibility.Collapsed;
        ParametersPanel.Visibility = tag == "parameters" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MessageInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.Message = null;
    }

    private async void RefreshTopology_Click(object sender, RoutedEventArgs e)
        => await viewModel.LoadSelectedTopologyAsync(forceRefresh: true);

    private void OpenClusterInfobases_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedCluster is { } row)
            navigationService.NavigateToInfobases(row.Profile.Id, row.Cluster.Uuid);
    }

    private void OpenClusterSessions_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedCluster is { } row)
            navigationService.NavigateToSessions(row.Profile.Id, row.Cluster.Uuid);
    }

    private void OpenClusterLicenses_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedCluster is { } row)
            navigationService.NavigateToLicenses(row.Profile.Id, row.Cluster.Uuid);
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
            if (dialog.Saved)
            {
                if (dialog.SavedConnectionId is { } savedId)
                    viewModel.SelectServer(savedId);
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

    private void Table_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
    {
        if (sender is WinUI.TableView.TableView table)
            AdminDialogHelpers.HandleTableViewCopy(table, e);
    }

    public bool TryRefresh()
    {
        if (dialogOpen || !viewModel.RefreshScopeCommand.CanExecute(null)) return false;
        viewModel.RefreshScopeCommand.Execute(null);
        return true;
    }

    public bool TryFocusSearch()
    {
        if (SearchBox is null || !SearchBox.IsEnabled) return false;
        var focused = SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
        return focused;
    }

    public bool TryHandleEscape()
    {
        if (viewModel.CanCancel)
        {
            viewModel.CancelRefreshCommand.Execute(null);
            return true;
        }
        if (viewModel.TryCancelTopologyLoad())
            return true;
        if (SearchBox is not null && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            return true;
        }
        return false;
    }

    public bool TryHandleDelete()
    {
        if (dialogOpen || !viewModel.CanEdit || viewModel.SelectedCluster is not { } row)
            return false;
        var conn = viewModel.Connections.FirstOrDefault(c => c.Profile.Id == row.Profile.Id);
        if (conn is null)
            return false;
        if (!conn.IsDiscovered)
        {
            _ = RemoveConnectionAsync(conn);
            return true;
        }
        if (conn.LocalService is { } svc)
        {
            viewModel.ShowMessage(
                $"Локальный кластер обнаружен по службе Windows «{svc.DisplayNameText}». Чтобы остановить или удалить службу, откройте раздел «Службы» (или нажмите ПКМ → «Перейти к службе Windows…»).",
                InfoBarSeverity.Informational);
            return true;
        }
        return false;
    }

    public bool TryHandleCopy(bool includeHeaders)
    {
        var table = FindFocusedTableView() ?? ClustersTable;
        return table is not null && AdminDialogHelpers.CopyTableViewSelection(table, includeHeaders);
    }

    private WinUI.TableView.TableView? FindFocusedTableView()
    {
        if (XamlRoot is null) return null;
        var current = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (current is not null)
        {
            if (current is WinUI.TableView.TableView { Visibility: Visibility.Visible, ActualHeight: > 0 } tv)
                return tv;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
