using System.Collections.ObjectModel;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class PrepareInfobaseUpdateDialog : ContentDialog
{
    private readonly InfobasesPageViewModel owner;
    private readonly IOneCServerSessionClient sessionClient;
    private readonly ServerInfobaseRow row;
    private readonly ObservableCollection<ServerSessionRow> activeSessions = [];
    private OneCInfobaseSummaryInfo? currentInfo;
    private bool isBusy;
    private bool pendingTerminateConfirm;

    public bool DidMutate { get; private set; }

    public PrepareInfobaseUpdateDialog(
        InfobasesPageViewModel owner,
        IOneCServerSessionClient sessionClient,
        ServerInfobaseRow row,
        XamlRoot root)
    {
        this.owner = owner;
        this.sessionClient = sessionClient;
        this.row = row;
        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogRoot.Width = Math.Max(320, Math.Min(700, root.Size.Width - 96));
        TargetSubtitle.Text = $"{row.NameText} · {row.ServerText} · {row.ClusterDisplayText}";
        ActiveSessionsList.ItemsSource = activeSessions;
        TerminatePresetBox.ItemsSource = AdminDialogHelpers.TerminationReasonPresets;
        TerminatePresetBox.SelectedIndex = 1;
        Closed += (_, _) => InlineAuthPassword.Password = string.Empty;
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
            AuthButton.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception ex)
        {
            CurrentLockStateText.Text = "Текущее состояние блокировок неизвестно.";
            ShowStatus(ex.Message, InfoBarSeverity.Warning, InfobasesPageViewModel.LooksLikeAuthError(ex.Message));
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

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = isBusy;
    }
}
