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
using Microsoft.UI.Xaml.Navigation;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class LicensesPage : Page, ISectionShortcutHandler
{
    private const string AvailableColumnsKey = "licenses.available";
    private const string OccupiedColumnsKey = "licenses.occupied";

    private readonly LicensesPageViewModel viewModel = App.Services.GetRequiredService<LicensesPageViewModel>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(AppSettings.DefaultDataAutoRefreshSeconds) };
    private readonly HashSet<string> defaultAvailableColumns;
    private readonly HashSet<string> defaultOccupiedColumns;
    private bool dialogOpen;
    private bool isPageActive;
    private bool syncingSelection;
    private bool syncingAvailableSelection;
    private bool syncingTab;
    private int activationGeneration;
    private int? summaryColumns;
    private bool? summaryCompact;
    private int? filterMode;
    private int? availableFilterMode;

    public LicensesPage()
    {
        InitializeComponent();
        defaultAvailableColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(AvailableLicensesTable);
        defaultOccupiedColumns = TableViewColumnChooser.CaptureDefaultVisibleKeys(LicensesTable);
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
            viewModel.LicensesRebuilding += ViewModel_LicensesRebuilding;
            viewModel.LicensesRebuilt += ViewModel_LicensesRebuilt;
            viewModel.AvailableLicensesRebuilding += ViewModel_AvailableLicensesRebuilding;
            viewModel.AvailableLicensesRebuilt += ViewModel_AvailableLicensesRebuilt;
            SyncTabSelectorFromViewModel();
            SyncMessageInfoBar();
            SyncPoolFilterInfoBar();
            UpdateResponsiveLayout(SummaryHost.ActualWidth);
            SyncTableSelectionFromViewModel();
            SyncAvailableTableSelectionFromViewModel();
            UpdateEmptyState();
            UpdateWorkspaceHeight();
            await viewModel.ActivateAsync();
            if (!isPageActive || generation != activationGeneration) return;
            SyncTableSelectionFromViewModel();
            SyncAvailableTableSelectionFromViewModel();
            SyncPoolFilterInfoBar();
            UpdateEmptyState();
            timer.Start();
        };
        Unloaded += (_, _) =>
        {
            isPageActive = false;
            activationGeneration++;
            timer.Stop();
            settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
            viewModel.PropertyChanged -= ViewModel_Changed;
            viewModel.LicensesRebuilding -= ViewModel_LicensesRebuilding;
            viewModel.LicensesRebuilt -= ViewModel_LicensesRebuilt;
            viewModel.AvailableLicensesRebuilding -= ViewModel_AvailableLicensesRebuilding;
            viewModel.AvailableLicensesRebuilt -= ViewModel_AvailableLicensesRebuilt;
        };
        timer.Tick += async (_, _) =>
        {
            if (isPageActive && viewModel.IsAutoRefreshEnabled && !dialogOpen && viewModel.CanEdit)
                await viewModel.RefreshScopeCommand.ExecuteAsync(null);
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is ScopeNavigationRequest request)
            viewModel.SelectScope(request.ServerId, request.ClusterUuid);
    }

    private void ApplySettings(AppSettings settings)
    {
        var seconds = settings.DataAutoRefreshIntervalSeconds;
        timer.Interval = TimeSpan.FromSeconds(seconds);
        if (AutoRefresh is not null)
            ToolTipService.SetToolTip(AutoRefresh, $"Обновлять лицензии каждые {seconds} с, пока раздел открыт");
        if (AvailableLicensesTable is not null)
            TableViewColumnChooser.Apply(AvailableLicensesTable, settings, AvailableColumnsKey, defaultAvailableColumns);
        if (LicensesTable is not null)
            TableViewColumnChooser.Apply(LicensesTable, settings, OccupiedColumnsKey, defaultOccupiedColumns);
    }

    private void ColumnsFlyout_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout) return;
        if (viewModel.IsAvailableTabSelected && AvailableLicensesTable is not null)
            TableViewColumnChooser.PopulateFlyout(flyout, AvailableLicensesTable, settingsStore, AvailableColumnsKey, defaultAvailableColumns);
        else if (LicensesTable is not null)
            TableViewColumnChooser.PopulateFlyout(flyout, LicensesTable, settingsStore, OccupiedColumnsKey, defaultOccupiedColumns);
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
        => DispatcherQueue?.TryEnqueue(() => ApplySettings(settings));

    private void LicenseTabSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (syncingTab) return;
        var tag = sender.SelectedItem?.Tag as string;
        var next = string.Equals(tag, "occupied", StringComparison.OrdinalIgnoreCase)
            ? OneCLicenseTab.Occupied
            : OneCLicenseTab.Available;
        if (viewModel.SelectedTab != next)
            viewModel.SelectedTab = next;
        SyncPoolFilterInfoBar();
        UpdateEmptyState();
        UpdateWorkspaceHeight();
        WorkspaceScroll?.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void SyncTabSelectorFromViewModel()
    {
        if (LicenseTabSelector is null || AvailableTab is null || OccupiedTab is null) return;
        var desired = viewModel.SelectedTab == OneCLicenseTab.Occupied ? OccupiedTab : AvailableTab;
        if (ReferenceEquals(LicenseTabSelector.SelectedItem, desired)) return;
        syncingTab = true;
        try { LicenseTabSelector.SelectedItem = desired; }
        finally { syncingTab = false; }
    }

    private void ControlsHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
        UpdateWorkspaceHeight();
    }

    private void WorkspaceScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    private void WorkspaceHeaderStack_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceHeight();

    // Keep a finite height inside ScrollViewer so WinUI.TableView stays virtualized on normal windows,
    // while minimum-size windows (800x600) or expanded error bars scroll instead of collapsing the table to 0 px.
    private void UpdateWorkspaceHeight()
    {
        if (WorkspaceScroll is null || WorkspaceContentGrid is null || WorkspaceHeaderStack is null) return;
        var viewport = WorkspaceScroll.ViewportHeight > 0 ? WorkspaceScroll.ViewportHeight : WorkspaceScroll.ActualHeight;
        if (viewport <= 0 || !double.IsFinite(viewport)) return;
        var footerHeight = WorkspaceFooter is { ActualHeight: > 0 } ? WorkspaceFooter.ActualHeight : 54d;
        var target = Math.Max(viewport, WorkspaceHeaderStack.ActualHeight + footerHeight + 240d);
        if (double.IsNaN(WorkspaceContentGrid.Height) || Math.Abs(WorkspaceContentGrid.Height - target) >= 1d)
            WorkspaceContentGrid.Height = target;
    }

    private void UpdateResponsiveLayout(double containerWidth)
    {
        if (SummaryGrid is null || FiltersGrid is null || AvailableSummaryGrid is null || AvailableFiltersGrid is null || containerWidth <= 0) return;
        var width = Math.Max(0, Math.Min(1320, containerWidth - 32));
        SummaryGrid.Width = width;
        FiltersGrid.Width = width;
        AvailableSummaryGrid.Width = width;
        AvailableFiltersGrid.Width = width;

        var desiredPaneWidth = containerWidth < 860
            ? Math.Max(280d, Math.Min(320d, Math.Floor(containerWidth * 0.44)))
            : 360d;
        if (DetailsPane is not null && Math.Abs(DetailsPane.Width - desiredPaneWidth) >= 1d)
            DetailsPane.Width = desiredPaneWidth;
        if (AvailableDetailsPane is not null && Math.Abs(AvailableDetailsPane.Width - desiredPaneWidth) >= 1d)
            AvailableDetailsPane.Width = desiredPaneWidth;

        var cols = width < 480 ? 2 : width < 680 ? 3 : 6;
        var compact = width < 860;
        Border[] occupiedCards = [SummaryCardTotal, SummaryCardClient, SummaryCardServer, SummaryCardSoft, SummaryCardHasp, SummaryCardIssued];
        Border[] availableCards = [AvailCardTotal, AvailCardOccupied, AvailCardRemaining, AvailCardSoft, AvailCardHasp, AvailCardAttention];

        if (summaryCompact != compact)
        {
            summaryCompact = compact;
            var spacing = compact ? 6d : 10d;
            var padding = compact ? new Thickness(8, 6, 8, 6) : new Thickness(12, 8, 12, 8);
            SummaryGrid.ColumnSpacing = spacing;
            AvailableSummaryGrid.ColumnSpacing = spacing;
            foreach (var card in occupiedCards) card.Padding = padding;
            foreach (var card in availableCards) card.Padding = padding;
        }
        if (summaryColumns != cols)
        {
            summaryColumns = cols;
            ApplySummaryCardLayout(SummaryGrid, occupiedCards, cols);
            ApplySummaryCardLayout(AvailableSummaryGrid, availableCards, cols);
        }

        // Available tab filters: 0 = 3 cols (wide), 1 = 2 rows (2 + 1), 2 = 1 col (narrow)
        var availMode = width < 520 ? 2 : width < 760 ? 1 : 0;
        if (availableFilterMode != availMode)
        {
            availableFilterMode = availMode;
            AvailableFiltersGrid.ColumnDefinitions.Clear();
            AvailableFiltersGrid.RowDefinitions.Clear();
            if (availMode == 0)
            {
                AvailableFiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
                AvailableFiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                AvailableFiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.4, GridUnitType.Star) });
                AvailableFiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Place(AvailableSourceFilter, 0, 0, 1);
                Place(AvailableTypeFilter, 0, 1, 1);
                Place(AvailableSearchBox, 0, 2, 1);
            }
            else if (availMode == 1)
            {
                AvailableFiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                AvailableFiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                AvailableFiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                AvailableFiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Place(AvailableSourceFilter, 0, 0, 1);
                Place(AvailableTypeFilter, 0, 1, 1);
                Place(AvailableSearchBox, 1, 0, 2);
            }
            else
            {
                AvailableFiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                FrameworkElement[] items = [AvailableSourceFilter, AvailableTypeFilter, AvailableSearchBox];
                for (var i = 0; i < items.Length; i++)
                {
                    AvailableFiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Place(items[i], i, 0, 1);
                }
            }
        }

        // Occupied tab filters: 0 = 5 cols (wide), 1 = 2 rows (3 + 2), 2 = 1 col (narrow)
        var mode = width < 580 ? 2 : width < 900 ? 1 : 0;
        if (filterMode != mode)
        {
            filterMode = mode;
            FiltersGrid.ColumnDefinitions.Clear();
            FiltersGrid.RowDefinitions.Clear();
            if (mode == 0)
            {
                double[] weights = [0.95, 0.95, 0.85, 1.05, 2.2];
                foreach (var w in weights)
                    FiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
                FiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FrameworkElement[] items = [ServerFilter, ClusterFilter, CategoryFilter, TypeFilter, SearchBox];
                for (var i = 0; i < items.Length; i++)
                    Place(items[i], 0, i, 1);
            }
            else if (mode == 1)
            {
                for (var i = 0; i < 6; i++)
                    FiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                FiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Place(ServerFilter, 0, 0, 2);
                Place(ClusterFilter, 0, 2, 2);
                Place(CategoryFilter, 0, 4, 2);
                Place(TypeFilter, 1, 0, 2);
                Place(SearchBox, 1, 2, 4);
            }
            else
            {
                FiltersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                FrameworkElement[] items = [ServerFilter, ClusterFilter, CategoryFilter, TypeFilter, SearchBox];
                for (var i = 0; i < items.Length; i++)
                {
                    FiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Place(items[i], i, 0, 1);
                }
            }
        }
    }

    private static void ApplySummaryCardLayout(Grid grid, Border[] cards, int cols)
    {
        grid.RowDefinitions.Clear();
        for (var r = 0; r < 6 / cols; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var span = 6 / cols;
        for (var i = 0; i < cards.Length; i++)
            Place(cards[i], i / cols, (i % cols) * span, span);
    }

    private static void Place(FrameworkElement element, int row, int column, int columnSpan)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
    }

    private void ViewModel_LicensesRebuilding(object? sender, EventArgs e) => syncingSelection = true;

    private void ViewModel_LicensesRebuilt(object? sender, EventArgs e)
    {
        SyncTableSelectionFromViewModel();
        syncingSelection = false;
        UpdateEmptyState();
    }

    private void ViewModel_AvailableLicensesRebuilding(object? sender, EventArgs e) => syncingAvailableSelection = true;

    private void ViewModel_AvailableLicensesRebuilt(object? sender, EventArgs e)
    {
        SyncAvailableTableSelectionFromViewModel();
        syncingAvailableSelection = false;
        UpdateEmptyState();
    }

    private void SyncTableSelectionFromViewModel()
    {
        if (LicensesTable is null) return;
        var previous = syncingSelection;
        syncingSelection = true;
        try
        {
            var desired = viewModel.SelectedLicense is { } row
                ? viewModel.Licenses.FirstOrDefault(r => r.LicenseKey == row.LicenseKey)
                : null;
            if (!Equals(LicensesTable.SelectedItem, desired))
                LicensesTable.SelectedItem = desired;
        }
        finally { syncingSelection = previous; }
    }

    private void SyncAvailableTableSelectionFromViewModel()
    {
        if (AvailableLicensesTable is null) return;
        var previous = syncingAvailableSelection;
        syncingAvailableSelection = true;
        try
        {
            var desired = viewModel.SelectedAvailableLicense is { } row
                ? viewModel.AvailableLicenses.FirstOrDefault(r => r.PoolKey == row.PoolKey)
                : null;
            if (!Equals(AvailableLicensesTable.SelectedItem, desired))
                AvailableLicensesTable.SelectedItem = desired;
        }
        finally { syncingAvailableSelection = previous; }
    }

    private void LicensesTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection) return;
        viewModel.SelectedLicense = LicensesTable.SelectedItem as OccupiedLicenseRow;
    }

    private void LicensesTable_RowDoubleTapped(object? sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
    {
        if (e.Item is not OccupiedLicenseRow row) return;
        if (!Equals(LicensesTable.SelectedItem, row))
            LicensesTable.SelectedItem = row;
        viewModel.OpenOccupiedDetails(row);
    }

    private void LicensesTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not OccupiedLicenseRow row)
        {
            e.Handled = true;
            return;
        }
        if (!Equals(LicensesTable.SelectedItem, row))
            LicensesTable.SelectedItem = row;
        if (!ReferenceEquals(viewModel.SelectedLicense, row))
            viewModel.SelectedLicense = row;
    }

    private void OpenOccupiedDetails_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedLicense is { } row)
            viewModel.OpenOccupiedDetails(row);
    }

    private void CopyOccupiedRow_Click(object sender, RoutedEventArgs e)
    {
        if (LicensesTable is not null && viewModel.SelectedLicense is { } row)
            AdminDialogHelpers.CopyTableViewItem(LicensesTable, row);
    }

    private void AvailableLicensesTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingAvailableSelection) return;
        viewModel.SelectedAvailableLicense = AvailableLicensesTable.SelectedItem as AvailableLicenseRow;
    }

    private void AvailableLicensesTable_RowDoubleTapped(object? sender, WinUI.TableView.TableViewRowDoubleTappedEventArgs e)
    {
        if (e.Item is not AvailableLicenseRow row) return;
        if (!Equals(AvailableLicensesTable.SelectedItem, row))
            AvailableLicensesTable.SelectedItem = row;
        viewModel.OpenAvailableDetails(row);
    }

    private void AvailableLicensesTable_RowContextFlyoutOpening(object? sender, WinUI.TableView.TableViewRowContextFlyoutEventArgs e)
    {
        if (e.Item is not AvailableLicenseRow row)
        {
            e.Handled = true;
            return;
        }
        if (!Equals(AvailableLicensesTable.SelectedItem, row))
            AvailableLicensesTable.SelectedItem = row;
        if (!ReferenceEquals(viewModel.SelectedAvailableLicense, row))
            viewModel.SelectedAvailableLicense = row;
        if (ContextShowPoolOccupiedItem is not null)
            ContextShowPoolOccupiedItem.IsEnabled = viewModel.ShowOccupiedForSelectedCommand.CanExecute(null);
    }

    private void OpenAvailableDetails_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedAvailableLicense is { } row)
            viewModel.OpenAvailableDetails(row);
    }

    private void ShowOccupiedForSelected_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedAvailableLicense is { } row)
            viewModel.ShowOccupiedForPool(row);
    }

    private void CopyAvailableRow_Click(object sender, RoutedEventArgs e)
    {
        if (AvailableLicensesTable is not null && viewModel.SelectedAvailableLicense is { } row)
            AdminDialogHelpers.CopyTableViewItem(AvailableLicensesTable, row);
    }

    private void LicensesTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(LicensesTable, e);

    private void AvailableLicensesTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(AvailableLicensesTable, e);

    private void ViewModel_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(LicensesPageViewModel.HasMessage))
            SyncMessageInfoBar();
        if (e.PropertyName is null or nameof(LicensesPageViewModel.HasActivePoolFilter) or nameof(LicensesPageViewModel.SelectedTab))
            SyncPoolFilterInfoBar();
        if (e.PropertyName is null or nameof(LicensesPageViewModel.SelectedTab))
        {
            SyncTabSelectorFromViewModel();
            UpdateEmptyState();
            UpdateWorkspaceHeight();
        }
        if (e.PropertyName is nameof(LicensesPageViewModel.SelectedLicense) && !syncingSelection)
            SyncTableSelectionFromViewModel();
        if (e.PropertyName is nameof(LicensesPageViewModel.SelectedAvailableLicense) && !syncingAvailableSelection)
            SyncAvailableTableSelectionFromViewModel();
        if (e.PropertyName is null
            or nameof(LicensesPageViewModel.IsBusy)
            or nameof(LicensesPageViewModel.EmptyStateText)
            or nameof(LicensesPageViewModel.AvailableEmptyStateText))
        {
            UpdateEmptyState();
        }
    }

    private void SyncMessageInfoBar()
    {
        if (MessageInfoBar is not null && MessageInfoBar.IsOpen != viewModel.HasMessage)
            MessageInfoBar.IsOpen = viewModel.HasMessage;
    }

    private void SyncPoolFilterInfoBar()
    {
        if (ActivePoolFilterInfoBar is null) return;
        var shouldShow = viewModel.IsOccupiedTabSelected && viewModel.HasActivePoolFilter;
        ActivePoolFilterInfoBar.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        if (ActivePoolFilterInfoBar.IsOpen != shouldShow)
            ActivePoolFilterInfoBar.IsOpen = shouldShow;
    }

    private void UpdateEmptyState()
    {
        if (EmptyState is not null)
        {
            var visible = viewModel.Licenses.Count == 0 && !viewModel.IsBusy;
            EmptyState.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
                EmptyState.Text = viewModel.EmptyStateText;
        }

        if (AvailableEmptyState is not null)
        {
            var visible = viewModel.AvailableLicenses.Count == 0 && !viewModel.IsBusy;
            AvailableEmptyState.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
                AvailableEmptyState.Text = viewModel.AvailableEmptyStateText;
        }
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.IsOccupiedDetailsPaneOpen = false;

    private void CloseAvailableDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.IsAvailableDetailsPaneOpen = false;

    private void MessageInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.Message = null;
    }

    private void ActivePoolFilterInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton && viewModel.HasActivePoolFilter)
            viewModel.ClearPoolFilterCommand.Execute(null);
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
                if (viewModel.IsAvailableTabSelected && viewModel.SelectedAvailableSource is { IsAll: false })
                    await viewModel.RefreshAllCommand.ExecuteAsync(null);
                else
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

    public bool TryRefresh()
    {
        if (dialogOpen || !viewModel.RefreshScopeCommand.CanExecute(null)) return false;
        viewModel.RefreshScopeCommand.Execute(null);
        return true;
    }

    public bool TryFocusSearch()
    {
        var box = viewModel.IsAvailableTabSelected ? AvailableSearchBox : SearchBox;
        if (box is null || !box.IsEnabled) return false;
        var focused = box.Focus(FocusState.Keyboard);
        box.SelectAll();
        return focused;
    }

    public bool TryHandleEscape()
    {
        if (viewModel.CanCancel)
        {
            viewModel.CancelRefreshCommand.Execute(null);
            return true;
        }

        if (viewModel.IsAvailableTabSelected)
        {
            if (viewModel.ShowAvailableDetailsPane)
            {
                viewModel.IsAvailableDetailsPaneOpen = false;
                return true;
            }
            if (viewModel.HasSelectedAvailableLicense)
            {
                viewModel.SelectedAvailableLicense = null;
                return true;
            }
            if (AvailableSearchBox is not null && !string.IsNullOrEmpty(AvailableSearchBox.Text))
            {
                AvailableSearchBox.Text = string.Empty;
                return true;
            }
            return false;
        }

        if (viewModel.ShowOccupiedDetailsPane)
        {
            viewModel.IsOccupiedDetailsPaneOpen = false;
            return true;
        }
        if (viewModel.HasSelectedLicense)
        {
            viewModel.SelectedLicense = null;
            return true;
        }
        if (SearchBox is not null && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            return true;
        }
        if (viewModel.HasActivePoolFilter)
        {
            viewModel.ClearPoolFilterCommand.Execute(null);
            return true;
        }
        return false;
    }

    public bool TryHandleDelete() => false;

    public bool TryHandleCopy(bool includeHeaders)
    {
        var table = viewModel.IsAvailableTabSelected ? AvailableLicensesTable : LicensesTable;
        return table is not null && AdminDialogHelpers.CopyTableViewSelection(table, includeHeaders);
    }
}
