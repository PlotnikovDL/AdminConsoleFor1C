using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class SettingsPage : Page, ISectionShortcutHandler
{
    private readonly SettingsPageViewModel viewModel;
    private readonly DispatcherTimer copyLinkFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool syncingNumbers;
    private bool dialogOpen;

    public SettingsPage()
    {
        InitializeComponent();
        viewModel = App.Services.GetRequiredService<SettingsPageViewModel>();
        DataContext = viewModel;
        copyLinkFeedbackTimer.Tick += CopyLinkFeedbackTimer_Tick;
        Loaded += (_, _) =>
        {
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            viewModel.PropertyChanged += ViewModel_PropertyChanged;
            viewModel.Attach();
            viewModel.SyncFromStore();
            SyncNumberBoxes();
            SyncInfoBars();
        };
        Unloaded += (_, _) =>
        {
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            viewModel.Detach();
            ResetCopyProjectLinkFeedback();
        };
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(SettingsPageViewModel.HasLoadWarning) or nameof(SettingsPageViewModel.HasStatusMessage))
            SyncInfoBars();
    }

    // Sync IsOpen imperatively because clicking InfoBar's CloseButton writes a local value in WinUI 3
    // and would overwrite a OneWay {Binding}, preventing subsequent messages from reopening the bar.
    private void SyncInfoBars()
    {
        if (LoadWarningInfoBar is not null && LoadWarningInfoBar.IsOpen != viewModel.HasLoadWarning)
            LoadWarningInfoBar.IsOpen = viewModel.HasLoadWarning;
        if (StatusInfoBar is not null && StatusInfoBar.IsOpen != viewModel.HasStatusMessage)
            StatusInfoBar.IsOpen = viewModel.HasStatusMessage;
    }

    private void SyncNumberBoxes()
    {
        syncingNumbers = true;
        try
        {
            DataAutoRefreshBox.Value = viewModel.DataAutoRefreshIntervalSeconds;
            ProcessesAutoRefreshBox.Value = viewModel.ProcessesAutoRefreshIntervalSeconds;
            RasStartupTimeoutBox.Value = viewModel.RasStartupTimeoutSeconds;
            RacCommandTimeoutBox.Value = viewModel.RacCommandTimeoutSeconds;
            RacCreateInfobaseTimeoutBox.Value = viewModel.RacCreateInfobaseTimeoutSeconds;
            RasPoolIdleTtlBox.Value = viewModel.RasPoolIdleTtlMinutes;
        }
        finally
        {
            syncingNumbers = false;
        }
    }

    private void ApplyNumberBox(NumberBox sender, NumberBoxValueChangedEventArgs args, Func<double, int> apply)
    {
        if (syncingNumbers) return;
        var applied = apply(args.NewValue);
        if (!double.IsFinite(sender.Value) || Math.Abs(sender.Value - applied) > 0.001)
        {
            syncingNumbers = true;
            try { sender.Value = applied; }
            finally { syncingNumbers = false; }
        }
    }

    private void DataAutoRefreshBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => ApplyNumberBox(sender, args, viewModel.ApplyDataAutoRefresh);

    private void ProcessesAutoRefreshBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => ApplyNumberBox(sender, args, viewModel.ApplyProcessesAutoRefresh);

    private void RasStartupTimeoutBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => ApplyNumberBox(sender, args, viewModel.ApplyRasStartupTimeout);

    private void RacCommandTimeoutBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => ApplyNumberBox(sender, args, viewModel.ApplyRacCommandTimeout);

    private void RacCreateInfobaseTimeoutBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => ApplyNumberBox(sender, args, viewModel.ApplyRacCreateInfobaseTimeout);

    private void RasPoolIdleTtlBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        => ApplyNumberBox(sender, args, viewModel.ApplyRasPoolIdleTtl);

    private async void AddPlatformDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        try
        {
            var windowId = XamlRoot?.ContentIslandEnvironment?.AppWindowId ?? App.MainWindowId;
            var picker = new FolderPicker(windowId)
            {
                CommitButtonText = "Добавить каталог",
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            var result = await picker.PickSingleFolderAsync();
            if (result is not null && !string.IsNullOrWhiteSpace(result.Path))
                viewModel.AddPlatformDirectory(result.Path);
        }
        catch (Exception ex)
        {
            viewModel.ShowStatus("Не удалось открыть выбор папки: " + ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private void OpenPlatformDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlatformDirectoryItemViewModel item })
            viewModel.OpenDirectory(item.Path);
    }

    private void RemovePlatformDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlatformDirectoryItemViewModel item })
            viewModel.RemovePlatformDirectory(item.Path);
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => viewModel.OpenLogsDirectory();

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e) => viewModel.OpenSettingsDirectory();

    private async void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null) return;
        dialogOpen = true;
        try
        {
            var confirmed = await AdminDialogHelpers.ConfirmActionAsync(
                XamlRoot,
                "Сбросить настройки?",
                "Тема оформления, интервалы автообновления, таймауты, видимые колонки таблиц, проверка обновлений и список дополнительных каталогов 1cv8 будут возвращены к значениям по умолчанию.\n\nСохранённые подключения и пароли не будут изменены.",
                "Сбросить");
            if (confirmed)
            {
                viewModel.ResetToDefaults();
                SyncNumberBoxes();
            }
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private void LoadWarningInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.DismissLoadWarning();
    }

    private void StatusInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.ClearStatus();
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var coordinator = viewModel.UpdateCoordinator;
            if (coordinator.CanInstallPreparedUpdate)
            {
                if (dialogOpen) return;
                dialogOpen = true;
                try
                {
                    await AdminDialogHelpers.TryConfirmAndInstallUpdateAsync(XamlRoot, coordinator, automaticPrompt: false);
                }
                finally
                {
                    dialogOpen = false;
                }
                return;
            }

            if (coordinator.CanDownloadAndInstall || coordinator.CanRetryDownload)
                await viewModel.DownloadUpdateAsync();
        }
        catch (Exception ex)
        {
            App.Logger.Error("SettingsPage", "Failed to handle install update click.", ex);
        }
    }

    private void OpenReleaseLink_Click(object sender, RoutedEventArgs e)
        => viewModel.OpenExternalUrl(viewModel.UpdateReleaseUrl);

    private void OpenRepository_Click(object sender, RoutedEventArgs e)
        => viewModel.OpenExternalUrl(ApplicationVersion.RepositoryUrl);

    private void StarProject_Click(object sender, RoutedEventArgs e)
        => viewModel.OpenExternalUrl(ApplicationVersion.RepositoryUrl);

    private void CopyProjectLink_Click(object sender, RoutedEventArgs e)
    {
        if (!AdminDialogHelpers.CopyText(ApplicationVersion.RepositoryUrl))
        {
            viewModel.ShowStatus("Не удалось скопировать ссылку в буфер обмена.", InfoBarSeverity.Warning);
            return;
        }

        copyLinkFeedbackTimer.Stop();
        CopyProjectLinkIcon.Icon = Icon.Checkmark;
        CopyProjectLinkText.Text = "Ссылка скопирована";
        copyLinkFeedbackTimer.Start();
    }

    private void CopyLinkFeedbackTimer_Tick(object? sender, object e)
        => ResetCopyProjectLinkFeedback();

    private void ResetCopyProjectLinkFeedback()
    {
        copyLinkFeedbackTimer.Stop();
        if (CopyProjectLinkIcon is not null)
            CopyProjectLinkIcon.Icon = Icon.Copy;
        if (CopyProjectLinkText is not null)
            CopyProjectLinkText.Text = "Скопировать ссылку";
    }

    private void OpenReleases_Click(object sender, RoutedEventArgs e)
        => viewModel.OpenExternalUrl(ApplicationVersion.ReleasesUrl);

    private void OpenDiscussions_Click(object sender, RoutedEventArgs e)
        => viewModel.OpenExternalUrl(ApplicationVersion.DiscussionsUrl);

    private void OpenIssues_Click(object sender, RoutedEventArgs e)
        => viewModel.OpenExternalUrl(ApplicationVersion.IssuesUrl);

    private void OpenLicense_Click(object sender, RoutedEventArgs e)
        => viewModel.OpenExternalUrl(ApplicationVersion.LicenseUrl);

    public bool TryRefresh()
    {
        viewModel.RefreshDirectoryStatus();
        return true;
    }

    public bool TryFocusSearch() => false;

    public bool TryHandleEscape()
    {
        if (viewModel.CancelUpdateOperation()) return true;
        if (viewModel.HasStatusMessage)
        {
            viewModel.ClearStatus();
            return true;
        }
        return false;
    }

    public bool TryHandleDelete() => false;

    public bool TryHandleCopy(bool includeHeaders) => false;
}
