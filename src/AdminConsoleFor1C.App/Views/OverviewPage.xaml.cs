using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class OverviewPage : Page, ISectionShortcutHandler
{
    private readonly OverviewPageViewModel viewModel = App.Services.GetRequiredService<OverviewPageViewModel>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private bool? isSingleColumnLayout;
    private bool dialogOpen;

    public OverviewPage()
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += async (_, _) =>
        {
            UpdateResponsiveCards(PageContentStack.ActualWidth);
            await viewModel.EnsureInitializedAsync();
        };
    }

    private void PageContentStack_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateResponsiveCards(e.NewSize.Width);

    private void UpdateResponsiveCards(double width)
    {
        if (width <= 0 || HealthCardsGrid is null)
            return;

        if (HeroMetricsPanel is not null)
            HeroMetricsPanel.Visibility = width < 760 ? Visibility.Collapsed : Visibility.Visible;

        var singleColumn = width < 820;
        if (isSingleColumnLayout == singleColumn)
            return;

        isSingleColumnLayout = singleColumn;
        HealthCardsGrid.ColumnDefinitions.Clear();
        HealthCardsGrid.RowDefinitions.Clear();

        Border[] cards = [ServersHealthCard, BackupsHealthCard, SessionsHealthCard, LicensesHealthCard];
        if (singleColumn)
        {
            HealthCardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < cards.Length; i++)
            {
                HealthCardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(cards[i], i);
                Grid.SetColumn(cards[i], 0);
            }
        }
        else
        {
            HealthCardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            HealthCardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            HealthCardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            HealthCardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < cards.Length; i++)
            {
                Grid.SetRow(cards[i], i / 2);
                Grid.SetColumn(cards[i], i % 2);
            }
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
        => await viewModel.RefreshAllAsync();

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || XamlRoot is null)
            return;

        dialogOpen = true;
        try
        {
            var dialog = new ServerConnectionDialog(viewModel.Registry, XamlRoot, null);
            await dialog.ShowAsync();
            if (dialog.Saved)
            {
                if (dialog.SavedConnectionId is { } savedId)
                    viewModel.ClustersViewModel.SelectServer(savedId);
                await viewModel.RefreshAllAsync();
            }
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private void AttentionItemAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OverviewTargetKind target })
            NavigateToTarget(target);
    }

    private void OpenClusters_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToClusters();

    private void OpenBackups_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToBackups(openJobs: true);

    private void QuickBackup_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToBackups();

    private void OpenInfobases_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToInfobases();

    private void OpenSessions_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToSessions();

    private void OpenLicenses_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToLicenses();

    private void OpenAgents_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToAgents();

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
        => navigationService.NavigateToSettings();

    private void NavigateToTarget(OverviewTargetKind target)
    {
        switch (target)
        {
            case OverviewTargetKind.Clusters:
                navigationService.NavigateToClusters();
                break;
            case OverviewTargetKind.Infobases:
                navigationService.NavigateToInfobases();
                break;
            case OverviewTargetKind.BackupsJobs:
                navigationService.NavigateToBackups(openJobs: true);
                break;
            case OverviewTargetKind.BackupsBases:
                navigationService.NavigateToBackups();
                break;
            case OverviewTargetKind.BackupsHistory:
                navigationService.NavigateToBackups(openHistory: true);
                break;
            case OverviewTargetKind.Sessions:
                navigationService.NavigateToSessions();
                break;
            case OverviewTargetKind.SessionsBlocked:
                navigationService.NavigateToBlockedSessions();
                break;
            case OverviewTargetKind.Licenses:
                navigationService.NavigateToLicenses();
                break;
            case OverviewTargetKind.Agents:
                navigationService.NavigateToAgents();
                break;
            case OverviewTargetKind.Processes:
                navigationService.NavigateToProcesses();
                break;
        }
    }

    public bool TryRefresh()
    {
        if (dialogOpen || viewModel.IsRefreshing)
            return false;
        _ = viewModel.RefreshAllAsync();
        return true;
    }

    public bool TryFocusSearch() => false;
    public bool TryHandleEscape() => false;
    public bool TryHandleDelete() => false;
    public bool TryHandleCopy(bool includeHeaders) => false;
}
