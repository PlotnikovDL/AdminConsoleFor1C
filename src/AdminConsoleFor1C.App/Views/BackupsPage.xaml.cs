using System.ComponentModel;
using System.Diagnostics;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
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
    private readonly BackupsPageViewModel viewModel = App.Services.GetRequiredService<BackupsPageViewModel>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private BackupNavigationRequest? pendingNavigation;
    private bool isPageActive;
    private bool syncingSelection;
    private bool dialogOpen;

    public BackupsPage()
    {
        InitializeComponent();
        DataContext = viewModel;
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
            viewModel.PropertyChanged += ViewModel_PropertyChanged;
            viewModel.RowsRebuilding += ViewModel_RowsRebuilding;
            viewModel.RowsRebuilt += ViewModel_RowsRebuilt;
            SyncTabSelector();
            SyncMessageInfoBar();
            SyncHistoryFilterPills();
            UpdateEmptyStates();
            await viewModel.ActivateAsync();
            if (!isPageActive) return;
            if (pendingNavigation is { } req)
            {
                pendingNavigation = null;
                viewModel.SelectBaseByScope(req);
                SyncTabSelector();
            }
            SyncTableSelections();
            UpdateEmptyStates();
        };

        Unloaded += (_, _) =>
        {
            isPageActive = false;
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            viewModel.RowsRebuilding -= ViewModel_RowsRebuilding;
            viewModel.RowsRebuilt -= ViewModel_RowsRebuilt;
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is BackupNavigationRequest req)
        {
            pendingNavigation = req;
            if (isPageActive)
            {
                pendingNavigation = null;
                viewModel.SelectBaseByScope(req);
                SyncTabSelector();
                SyncTableSelections();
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
            SyncTabSelector();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.HistoryFilterMode))
            SyncHistoryFilterPills();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.SelectedBase) or nameof(BackupsPageViewModel.SelectedHistory))
            SyncTableSelections();
        if (e.PropertyName is null or nameof(BackupsPageViewModel.BasesEmptyStateText) or nameof(BackupsPageViewModel.HistoryEmptyStateText) or nameof(BackupsPageViewModel.BasesTabText) or nameof(BackupsPageViewModel.HistoryTabText))
            UpdateEmptyStates();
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
            BackupsPageViewModel.HistoryTabTag => HistoryTabItem,
            BackupsPageViewModel.SettingsTabTag => SettingsTabItem,
            _ => BasesTabItem
        };
        if (!ReferenceEquals(BackupTabSelector.SelectedItem, desired))
            BackupTabSelector.SelectedItem = desired;
    }

    private void SyncHistoryFilterPills()
    {
        if (HistPillAll is null) return;
        HistPillAll.IsChecked = viewModel.HistoryFilterMode == "all";
        HistPillOk.IsChecked = viewModel.HistoryFilterMode == "ok";
        HistPillError.IsChecked = viewModel.HistoryFilterMode == "error";
        HistPillVerified.IsChecked = viewModel.HistoryFilterMode == "verified";
    }

    private void SyncTableSelections()
    {
        syncingSelection = true;
        try
        {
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
            viewModel.SelectedTabTag = tag;
    }

    private void MessageInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.Message = null;
    }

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
            if (details is null || !details.HasDetailedInfo)
            {
                try
                {
                    details = await viewModel.InfobasesViewModel.LoadInfobaseDetailsAsync(selected.Row, forceRefresh: false);
                }
                catch (Exception ex)
                {
                    viewModel.ShowMessage($"Не удалось прочитать параметры БД из rac: {ex.Message}", InfoBarSeverity.Warning);
                    details = selected.Row.KnownDetails ?? selected.Row.Infobase;
                }
            }

            var dialog = new BackupRunDialog(viewModel, selected.Row, details, XamlRoot);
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
        if (viewModel.SelectedHistory is not { HasPrimaryArtifact: true } row) return;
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
        catch (Exception) { }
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
        catch (Exception) { }
    }

    public bool TryRefresh()
    {
        _ = viewModel.RefreshAllAsync();
        return true;
    }

    public bool TryFocusSearch()
    {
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
        return false;
    }

    public bool TryHandleDelete()
    {
        if (viewModel.IsHistoryTabSelected && viewModel.SelectedHistory is not null)
        {
            DeleteSelectedHistory_Click(this, new RoutedEventArgs());
            return true;
        }
        return false;
    }

    public bool TryHandleCopy(bool includeHeaders)
    {
        if (viewModel.IsBasesTabSelected && BasesTable is not null)
            return AdminDialogHelpers.CopyTableViewSelection(BasesTable, includeHeaders);
        if (viewModel.IsHistoryTabSelected && HistoryTable is not null)
            return AdminDialogHelpers.CopyTableViewSelection(HistoryTable, includeHeaders);
        return false;
    }
}
