using System.ComponentModel;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class ShellPage : Page
{
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly AppUpdateCoordinator updateCoordinator = App.Services.GetRequiredService<AppUpdateCoordinator>();
    private readonly BackupsPageViewModel backupsViewModel = App.Services.GetRequiredService<BackupsPageViewModel>();
    private readonly OverviewPageViewModel overviewViewModel = App.Services.GetRequiredService<OverviewPageViewModel>();
    private AdminConsoleSection? currentSection;
    private bool updatingNavigationSelection;
    private bool? updateBannerActionIsAccent;

    public ShellPage()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            navigationService.NavigationRequested -= OnNavigationRequested;
            navigationService.NavigationRequested += OnNavigationRequested;
            updateCoordinator.PropertyChanged -= UpdateCoordinator_PropertyChanged;
            updateCoordinator.PropertyChanged += UpdateCoordinator_PropertyChanged;
            updateCoordinator.ReadyToInstallFromUserAction -= UpdateCoordinator_ReadyToInstallFromUserAction;
            updateCoordinator.ReadyToInstallFromUserAction += UpdateCoordinator_ReadyToInstallFromUserAction;
            backupsViewModel.PropertyChanged -= BackupsViewModel_PropertyChanged;
            backupsViewModel.PropertyChanged += BackupsViewModel_PropertyChanged;

            void DispatchToUi(Action action)
            {
                if (DispatcherQueue is { } dq && !dq.HasThreadAccess)
                    dq.TryEnqueue(() => action());
                else
                    action();
            }

            backupsViewModel.AttachUiDispatcher(DispatchToUi);
            overviewViewModel.AttachUiDispatcher(DispatchToUi);
            _ = overviewViewModel.EnsureInitializedAsync();

            updateCoordinator.InitializeOnStartup(action => DispatcherQueue?.TryEnqueue(() => action()));
            SyncUpdateBannerMargin();
            SyncUpdateUi();
            SyncBackupsBadge();
        };
        Unloaded += (_, _) =>
        {
            navigationService.NavigationRequested -= OnNavigationRequested;
            updateCoordinator.PropertyChanged -= UpdateCoordinator_PropertyChanged;
            updateCoordinator.ReadyToInstallFromUserAction -= UpdateCoordinator_ReadyToInstallFromUserAction;
            backupsViewModel.PropertyChanged -= BackupsViewModel_PropertyChanged;
        };

        var initialSection = AdminConsoleSections.ResolveInitial(settingsStore.Current.LastSectionTag);
        SelectNavigationItem(initialSection);
        NavigateToSection(initialSection, null, persist: false);
    }

    private NavigationViewItem? GetNavigationItem(AdminConsoleSection section) => section switch
    {
        AdminConsoleSection.Overview => OverviewNavigationItem,
        AdminConsoleSection.Agents => AgentsNavigationItem,
        AdminConsoleSection.Processes => ProcessesNavigationItem,
        AdminConsoleSection.Clusters => ClustersNavigationItem,
        AdminConsoleSection.Infobases => InfobasesNavigationItem,
        AdminConsoleSection.Backups => BackupsNavigationItem,
        AdminConsoleSection.Sessions => SessionsNavigationItem,
        AdminConsoleSection.Licenses => LicensesNavigationItem,
        AdminConsoleSection.Settings => SettingsNavigationItem,
        _ => null
    };

    private void SelectNavigationItem(AdminConsoleSection section)
    {
        var item = GetNavigationItem(section);
        if (item is null) return;

        updatingNavigationSelection = true;
        try
        {
            RootNavigation.SelectedItem = item;
        }
        finally
        {
            updatingNavigationSelection = false;
        }
    }

    private void OnNavigationRequested(AdminConsoleSection section, object? parameter)
    {
        if (!AdminConsoleSections.IsAvailable(section)) return;
        SelectNavigationItem(section);
        NavigateToSection(section, parameter, forceNavigate: parameter is not null, persist: true);
    }

    private void RootNavigation_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
        => SyncUpdateBannerMargin();

    private void SyncUpdateBannerMargin()
    {
        if (UpdateInfoBar is null || RootNavigation is null)
            return;
        UpdateInfoBar.Margin = RootNavigation.DisplayMode == NavigationViewDisplayMode.Minimal
            ? new Thickness(12, 48, 12, 0)
            : new Thickness(12, 8, 12, 0);
    }

    private void RootNavigation_SelectionChanged(
        NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (updatingNavigationSelection) return;
        if (args.SelectedItemContainer?.Tag is string tag)
        {
            var section = AdminConsoleSections.FromTag(tag);
            if (AdminConsoleSections.IsAvailable(section))
                NavigateToSection(section, null, persist: true);
        }
    }

    private void NavigateToSection(AdminConsoleSection section, object? parameter, bool forceNavigate = false, bool persist = true)
    {
        if (!forceNavigate && currentSection == section)
            return;

        var pageType = section switch
        {
            AdminConsoleSection.Overview => typeof(OverviewPage),
            AdminConsoleSection.Agents => typeof(AgentsPage),
            AdminConsoleSection.Processes => typeof(ProcessesPage),
            AdminConsoleSection.Clusters => typeof(ClustersPage),
            AdminConsoleSection.Infobases => typeof(InfobasesPage),
            AdminConsoleSection.Backups => typeof(BackupsPage),
            AdminConsoleSection.Sessions => typeof(SessionsPage),
            AdminConsoleSection.Licenses => typeof(LicensesPage),
            AdminConsoleSection.Settings => typeof(SettingsPage),
            _ => null
        };

        if (pageType is null)
            return;

        currentSection = section;
        navigationService.SetCurrentSection(section);
        ContentFrame.Navigate(pageType, parameter);

        if (persist)
            PersistLastSection(section);
    }

    private void PersistLastSection(AdminConsoleSection section)
    {
        var tag = AdminConsoleSections.ToTag(section);
        if (string.Equals(settingsStore.Current.LastSectionTag, tag, StringComparison.OrdinalIgnoreCase))
            return;

        _ = Task.Run(() =>
        {
            try
            {
                var latest = navigationService.CurrentSection;
                var latestTag = AdminConsoleSections.IsAvailable(latest) ? AdminConsoleSections.ToTag(latest) : tag;
                settingsStore.Update(s => s with { LastSectionTag = latestTag });
            }
            catch (Exception ex)
            {
                App.Logger.Warning("ShellPage", $"Failed to persist last section '{tag}': {ex.Message}");
            }
        });
    }

    private void UpdateCoordinator_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (null or "" or nameof(AppUpdateCoordinator.Stage) or nameof(AppUpdateCoordinator.StatusText)
            or nameof(AppUpdateCoordinator.ProgressPercent) or nameof(AppUpdateCoordinator.IsProgressIndeterminate)
            or nameof(AppUpdateCoordinator.IsBannerVisible) or nameof(AppUpdateCoordinator.PreparedUpdate)
            or nameof(AppUpdateCoordinator.AvailableRelease)))
        {
            return;
        }

        if (DispatcherQueue is { } dispatcher && !dispatcher.HasThreadAccess)
            dispatcher.TryEnqueue(SyncUpdateUi);
        else
            SyncUpdateUi();
    }

    private async void UpdateCoordinator_ReadyToInstallFromUserAction(object? sender, PreparedAppUpdate prepared)
    {
        try
        {
            await AdminDialogHelpers.TryConfirmAndInstallUpdateAsync(XamlRoot, updateCoordinator, automaticPrompt: true);
        }
        catch (Exception ex)
        {
            App.Logger.Error("ShellPage", "Failed to handle ready-to-install update prompt.", ex);
        }
    }

    private void SyncUpdateUi()
    {
        if (SettingsUpdateBadge is not null)
            SettingsUpdateBadge.Visibility = updateCoordinator.HasUpdateBadge ? Visibility.Visible : Visibility.Collapsed;

        if (UpdateInfoBar is null)
            return;

        var visible = updateCoordinator.IsBannerVisible;
        UpdateInfoBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateInfoBar.IsClosable = updateCoordinator.CanDismissBanner;
        if (UpdateInfoBar.IsOpen != visible)
            UpdateInfoBar.IsOpen = visible;

        if (!visible)
        {
            UpdateInfoBarProgressBar.IsIndeterminate = false;
            return;
        }

        UpdateInfoBar.Severity = updateCoordinator.Stage switch
        {
            AppUpdateStage.ReadyToInstall => InfoBarSeverity.Success,
            AppUpdateStage.Error => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Informational
        };
        UpdateInfoBar.Title = updateCoordinator.BannerTitle;
        UpdateInfoBar.Message = updateCoordinator.BannerMessage;

        var actionText = updateCoordinator.BannerActionText;
        var hasAction = !string.IsNullOrWhiteSpace(actionText);
        UpdateInfoBarActionButton.Visibility = hasAction ? Visibility.Visible : Visibility.Collapsed;
        if (hasAction)
        {
            UpdateInfoBarActionButton.Content = actionText;
            var useAccent = updateCoordinator.Stage == AppUpdateStage.ReadyToInstall
                || (updateCoordinator.Stage == AppUpdateStage.UpdateAvailable && updateCoordinator.IsAutoInstallSupported);
            if (updateBannerActionIsAccent != useAccent)
            {
                var styleKey = useAccent ? "AccentButtonStyle" : "DefaultButtonStyle";
                if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(styleKey, out var resource) && resource is Style style)
                {
                    UpdateInfoBarActionButton.Style = style;
                    updateBannerActionIsAccent = useAccent;
                }
            }
        }

        var showProgress = updateCoordinator.IsDownloadingOrPreparing || updateCoordinator.Stage == AppUpdateStage.Launching;
        UpdateInfoBarProgressBar.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        if (showProgress)
        {
            UpdateInfoBarProgressBar.IsIndeterminate = updateCoordinator.Stage == AppUpdateStage.Launching || updateCoordinator.IsProgressIndeterminate;
            UpdateInfoBarProgressBar.Value = updateCoordinator.ProgressPercent;
        }
        else
        {
            UpdateInfoBarProgressBar.IsIndeterminate = false;
        }
    }

    private async void UpdateInfoBarAction_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (updateCoordinator.CanInstallPreparedUpdate)
            {
                await AdminDialogHelpers.TryConfirmAndInstallUpdateAsync(XamlRoot, updateCoordinator, automaticPrompt: false);
                return;
            }

            if (updateCoordinator.CanDownloadAndInstall || updateCoordinator.CanRetryDownload)
            {
                await updateCoordinator.DownloadAndPrepareAsync();
                return;
            }

            if (updateCoordinator.CanCancel)
            {
                updateCoordinator.CancelActiveOperation();
                return;
            }

            if (updateCoordinator.HasReleaseLink)
                AdminDialogHelpers.TryOpenHttpsUrl(updateCoordinator.ReleaseUrl, out _);
        }
        catch (Exception ex)
        {
            App.Logger.Error("ShellPage", "Failed to execute update banner action.", ex);
        }
    }

    private void UpdateInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            updateCoordinator.DismissBanner();
    }

    private void BackupsViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (null or "" or nameof(BackupsPageViewModel.AttentionBasesCount)))
            return;

        if (DispatcherQueue is { } dispatcher && !dispatcher.HasThreadAccess)
            dispatcher.TryEnqueue(SyncBackupsBadge);
        else
            SyncBackupsBadge();
    }

    private void SyncBackupsBadge()
    {
        if (BackupsAttentionBadge is null)
            return;
        var count = backupsViewModel.AttentionBasesCount;
        BackupsAttentionBadge.Value = count;
        BackupsAttentionBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void HandlePreviewKeyDown(KeyRoutedEventArgs e)
    {
        if (ContentFrame.Content is ISectionShortcutHandler handler
            && AppKeyboardShortcuts.TryDispatch(XamlRoot, handler, e))
        {
            e.Handled = true;
        }
    }
}
