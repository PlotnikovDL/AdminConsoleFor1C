using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using Windows.UI.Core;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class SessionsPage : Page
{
    private readonly SessionsPageViewModel viewModel = App.Services.GetRequiredService<SessionsPageViewModel>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly HashSet<string> preservedSelectionKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool dialogOpen;
    private bool isPageActive;
    private bool restoringSelection;
    private int activationGeneration;

    public SessionsPage()
    {
        InitializeComponent();
        EnsureEmptyCornerHeaderWidth();
        SessionsTable.Loaded += (_, _) => EnsureEmptyCornerHeaderWidth();
        DataContext = viewModel;
        Loaded += async (_, _) =>
        {
            if (isPageActive) return;
            isPageActive = true;
            var generation = ++activationGeneration;
            viewModel.PropertyChanged += ViewModel_Changed;
            viewModel.ScopeConnectionChanged += ViewModel_ScopeConnectionChanged;
            viewModel.SessionsRebuilding += ViewModel_SessionsRebuilding;
            viewModel.SessionsRebuilt += ViewModel_SessionsRebuilt;
            await viewModel.ActivateAsync();
            if (!isPageActive || generation != activationGeneration) return;
            timer.Start();
            UpdateSelection();
        };
        Unloaded += (_, _) =>
        {
            isPageActive = false;
            activationGeneration++;
            timer.Stop();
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

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is ScopeNavigationRequest request)
        {
            preservedSelectionKeys.Clear();
            viewModel.SelectScope(request.ServerId, request.ClusterUuid, request.InfobaseUuid);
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
        if (!restoringSelection) UpdateSelection();
    }

    private void Sessions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!restoringSelection) UpdateSelection();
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
        // corner checkbox to indeterminate [-] when Items.Count == 0. Keep it hidden and unchecked while empty.
        SyncBuiltInCornerCheckBox(isEmpty);
    }

    private void SyncBuiltInCornerCheckBox(bool isEmpty)
    {
        var corner = FindDescendantByName<CheckBox>(SessionsTable, "selectAllCheckBox");
        if (corner is null) return;
        if (isEmpty)
        {
            corner.IsChecked = false;
            corner.Opacity = 0;
            corner.IsHitTestVisible = false;
            corner.IsTabStop = false;
        }
        else
        {
            corner.Opacity = 1;
            corner.IsHitTestVisible = true;
            corner.IsTabStop = true;
        }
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
        => viewModel.Message = null;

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
                SessionsTable.DeselectAll();
                SelectAllCheckBox.IsChecked = false;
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
        var blockedByPatchWarning = count > 0 && viewModel.HasPatchWarningFor(selectedRows);
        TerminateButton.IsEnabled = viewModel.CanEdit && count > 0 && !blockedByPatchWarning;
        TerminateButton.Label = count == 0 ? "Завершить" : $"Завершить ({count})";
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

        EmptyState.Visibility = total == 0 && !viewModel.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Text = viewModel.EmptyStateText;
    }

    private async void AddConnection_Click(object sender, RoutedEventArgs e) => await EditConnectionAsync(null);

    private async void EditConnection_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedConnection is { } selected) await EditConnectionAsync(selected.Profile);
    }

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

    private async void RemoveConnection_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanRemoveSelected || viewModel.SelectedConnection is not { } selected) return;
        dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Удалить подключение?",
                Content = $"{selected.Name}\n{selected.AddressText}\n\nБудет удалена только запись в этой консоли."
                    + (selected.LocalService is null ? "" : " Локальная служба продолжит отображаться автоматически."),
                PrimaryButtonText = "Удалить подключение",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) await viewModel.RemoveSelectedAsync();
        }
        finally { dialogOpen = false; }
    }

    private async void Terminate_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanEdit) return;
        var rows = SessionsTable.SelectedItems.OfType<ServerSessionRow>().ToArray();
        if (rows.Length == 0 || viewModel.HasPatchWarningFor(rows)) return;
        dialogOpen = true;
        try
        {
            var reason = await AdminDialogHelpers.ConfirmTerminateSessionsAsync(XamlRoot, rows);
            if (reason is not null)
                await viewModel.TerminateAsync(rows, reason);
        }
        finally { dialogOpen = false; }
    }
}
