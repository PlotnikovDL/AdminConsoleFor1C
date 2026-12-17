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
    private readonly InfobasesPageViewModel viewModel = App.Services.GetRequiredService<InfobasesPageViewModel>();
    private readonly IOneCServerSessionClient sessionClient = App.Services.GetRequiredService<IOneCServerSessionClient>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(AppSettings.DefaultDataAutoRefreshSeconds) };
    private bool dialogOpen;
    private bool isPageActive;
    private bool syncingSelection;
    private bool syncingLockControls;
    private int activationGeneration;

    public InfobasesPage()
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
            viewModel.InfobasesRebuilding += ViewModel_InfobasesRebuilding;
            viewModel.InfobasesRebuilt += ViewModel_InfobasesRebuilt;
            SyncMessageInfoBar();
            await viewModel.ActivateAsync();
            if (!isPageActive || generation != activationGeneration) return;
            SyncTableSelectionFromViewModel();
            SyncLockControlsFromDetails();
            timer.Start();
            UpdateEmptyState();
        };
        Unloaded += (_, _) =>
        {
            isPageActive = false;
            activationGeneration++;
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
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
        => DispatcherQueue?.TryEnqueue(() => ApplySettings(settings));

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is ScopeNavigationRequest request)
        {
            viewModel.SelectScope(request.ServerId, request.ClusterUuid, request.InfobaseUuid);
        }
    }

    private void ViewModel_InfobasesRebuilding(object? sender, EventArgs e) => syncingSelection = true;

    private void ViewModel_InfobasesRebuilt(object? sender, EventArgs e)
    {
        SyncTableSelectionFromViewModel();
        syncingSelection = false;
        UpdateEmptyState();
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
        viewModel.SelectedInfobase = InfobasesTable.SelectedItem as ServerInfobaseRow;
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
        ContextPrepareUpdateItem.IsEnabled = canMutate;
        ContextDropInfobaseItem.IsEnabled = canMutate;
    }

    private void InfobasesTable_CopyToClipboard(object? sender, WinUI.TableView.TableViewCopyToClipboardEventArgs e)
        => AdminDialogHelpers.HandleTableViewCopy(InfobasesTable, e);

    private void ViewModel_Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(InfobasesPageViewModel.EmptyStateText) or nameof(InfobasesPageViewModel.IsUpdating))
            UpdateEmptyState();
        if (e.PropertyName is null or nameof(InfobasesPageViewModel.SelectedInfobaseDetails))
            SyncLockControlsFromDetails();
        if (e.PropertyName is nameof(InfobasesPageViewModel.SelectedInfobase) && !syncingSelection)
            SyncTableSelectionFromViewModel();
        if (e.PropertyName is null or nameof(InfobasesPageViewModel.HasMessage))
            SyncMessageInfoBar();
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
        if (EmptyState.Visibility != visibility) EmptyState.Visibility = visibility;
        if (visibility == Visibility.Visible)
        {
            var text = viewModel.EmptyStateText;
            if (!string.Equals(EmptyState.Text, text, StringComparison.Ordinal)) EmptyState.Text = text;
        }
    }

    private async void RefreshDetails_Click(object sender, RoutedEventArgs e)
        => await viewModel.LoadSelectedDetailsAsync(forceRefresh: true);

    private void CloseDetails_Click(object sender, RoutedEventArgs e)
        => viewModel.SelectedInfobase = null;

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

    private async void PrepareUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanMutateSelectedInfobase || viewModel.SelectedInfobase is not { } row) return;
        dialogOpen = true;
        try
        {
            var dialog = new PrepareInfobaseUpdateDialog(viewModel, sessionClient, row, XamlRoot);
            await dialog.ShowAsync();
            if (dialog.DidMutate)
                await viewModel.LoadSelectedDetailsAsync(forceRefresh: true);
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

    private async void EditServer_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedServer is { } server) await EditServerAsync(server.Profile);
    }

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
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) await viewModel.RemoveSelectedServerAsync();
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
