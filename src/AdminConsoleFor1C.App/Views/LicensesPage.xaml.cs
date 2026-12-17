using System.ComponentModel;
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
    private readonly LicensesPageViewModel viewModel = App.Services.GetRequiredService<LicensesPageViewModel>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(AppSettings.DefaultDataAutoRefreshSeconds) };
    private bool dialogOpen;
    private bool isPageActive;
    private bool syncingSelection;
    private int activationGeneration;
    private int? summaryColumns;
    private bool? summaryCompact;
    private int? filterMode;

    public LicensesPage()
    {
        InitializeComponent();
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
            SyncMessageInfoBar();
            UpdateResponsiveLayout(SummaryHost.ActualWidth);
            SyncTableSelectionFromViewModel();
            UpdateEmptyState();
            UpdateWorkspaceHeight();
            await viewModel.ActivateAsync();
            if (!isPageActive || generation != activationGeneration) return;
            SyncTableSelectionFromViewModel();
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
            ToolTipService.SetToolTip(AutoRefresh, $"Обновлять занятые лицензии каждые {seconds} с, пока раздел открыт");
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
        => DispatcherQueue?.TryEnqueue(() => ApplySettings(settings));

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
        var footerHeight = WorkspaceFooter is { ActualHeight: > 0 } ? WorkspaceFooter.ActualHeight : 38d;
        var target = Math.Max(viewport, WorkspaceHeaderStack.ActualHeight + footerHeight + 240d);
        if (double.IsNaN(WorkspaceContentGrid.Height) || Math.Abs(WorkspaceContentGrid.Height - target) >= 1d)
            WorkspaceContentGrid.Height = target;
    }

    private void UpdateResponsiveLayout(double containerWidth)
    {
        if (SummaryGrid is null || FiltersGrid is null || containerWidth <= 0) return;
        var width = Math.Max(0, Math.Min(1320, containerWidth - 32));
        SummaryGrid.Width = width;
        FiltersGrid.Width = width;

        if (DetailsPane is not null)
        {
            var desiredPaneWidth = containerWidth < 860
                ? Math.Max(280d, Math.Min(320d, Math.Floor(containerWidth * 0.44)))
                : 360d;
            if (Math.Abs(DetailsPane.Width - desiredPaneWidth) >= 1d)
                DetailsPane.Width = desiredPaneWidth;
        }

        var cols = width < 480 ? 2 : width < 680 ? 3 : 6;
        var compact = width < 860;
        Border[] cards = [SummaryCardTotal, SummaryCardClient, SummaryCardServer, SummaryCardSoft, SummaryCardHasp, SummaryCardIssued];
        if (summaryCompact != compact)
        {
            summaryCompact = compact;
            SummaryGrid.ColumnSpacing = compact ? 6 : 10;
            var padding = compact ? new Thickness(8, 6, 8, 6) : new Thickness(12, 8, 12, 8);
            foreach (var card in cards)
                card.Padding = padding;
        }
        if (summaryColumns != cols)
        {
            summaryColumns = cols;
            SummaryGrid.RowDefinitions.Clear();
            for (var r = 0; r < 6 / cols; r++)
                SummaryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var span = 6 / cols;
            for (var i = 0; i < cards.Length; i++)
            {
                Grid.SetRow(cards[i], i / cols);
                Grid.SetColumn(cards[i], (i % cols) * span);
                Grid.SetColumnSpan(cards[i], span);
            }
        }

        // 0 = 5 cols (wide), 1 = 2 rows (3 + 2), 2 = 1 col (narrow)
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
                {
                    Grid.SetRow(items[i], 0);
                    Grid.SetColumn(items[i], i);
                    Grid.SetColumnSpan(items[i], 1);
                }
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

    private void LicensesTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection) return;
        viewModel.SelectedLicense = LicensesTable.SelectedItem as OccupiedLicenseRow;
    }

    private void LicensesTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(LicensesTable, e);

    private void ViewModel_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(LicensesPageViewModel.HasMessage))
            SyncMessageInfoBar();
        if (e.PropertyName is nameof(LicensesPageViewModel.SelectedLicense) && !syncingSelection)
            SyncTableSelectionFromViewModel();
        if (e.PropertyName is null or nameof(LicensesPageViewModel.IsBusy) or nameof(LicensesPageViewModel.EmptyStateText))
            UpdateEmptyState();
    }

    private void SyncMessageInfoBar()
    {
        if (MessageInfoBar is not null && MessageInfoBar.IsOpen != viewModel.HasMessage)
            MessageInfoBar.IsOpen = viewModel.HasMessage;
    }

    private void UpdateEmptyState()
    {
        if (EmptyState is null) return;
        var visible = viewModel.Licenses.Count == 0 && !viewModel.IsBusy;
        EmptyState.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
            EmptyState.Text = viewModel.EmptyStateText;
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.SelectedLicense = null;

    private void MessageInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.Message = null;
    }

    private async void AddServer_Click(object sender, RoutedEventArgs e) => await EditServerAsync(null);

    private async void EditServer_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedServer is { } server)
            await EditServerAsync(server.Profile);
    }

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

    private async void RemoveConnection_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanRemoveSelected || viewModel.SelectedServer is not { } selected) return;
        dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = AdminDialogHelpers.ResolveTheme(XamlRoot),
                Title = "Удалить подключение?",
                Content = $"{selected.Name}\n{selected.AddressText}\n\nБудет удалена только запись в этой консоли."
                    + (selected.LocalService is null ? "" : " Локальная служба продолжит отображаться автоматически."),
                PrimaryButtonText = "Удалить подключение",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await viewModel.RemoveSelectedServerAsync();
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
        return false;
    }

    public bool TryHandleDelete() => false;

    public bool TryHandleCopy(bool includeHeaders)
        => LicensesTable is not null && AdminDialogHelpers.CopyTableViewSelection(LicensesTable, includeHeaders);
}
