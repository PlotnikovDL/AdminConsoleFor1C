using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class AgentsPage : Page, ISectionShortcutHandler
{
    private readonly AgentsPageViewModel viewModel;
    private readonly IElevatedSessionController elevatedSession;
    private string? pendingServiceName;
    private bool dialogOpen;

    public AgentsPage()
    {
        InitializeComponent();

        viewModel = App.Services.GetRequiredService<AgentsPageViewModel>();
        elevatedSession = App.Services.GetRequiredService<IElevatedSessionController>();
        DataContext = viewModel;

        ContentFrame.Navigate(
            typeof(AgentsOverviewPage),
            viewModel,
            new SuppressNavigationTransitionInfo());

        Loaded += AgentsPage_Loaded;
        Unloaded += AgentsPage_Unloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is ServiceNavigationRequest { ServiceName: { Length: > 0 } serviceName })
        {
            pendingServiceName = serviceName;
            if (viewModel.HasLoaded)
                TryApplyPendingServiceNavigation();
        }
        else if (ContentFrame.Content is AgentComponentDetailsPage
            && viewModel.TryNavigateToBreadcrumb(new AgentsBreadcrumbItem("Службы", AgentsPageRoute.Overview), out var route))
        {
            pendingServiceName = null;
            NavigateToRoute(route);
        }
    }

    private void TryApplyPendingServiceNavigation()
    {
        if (string.IsNullOrWhiteSpace(pendingServiceName))
            return;
        var target = pendingServiceName;
        pendingServiceName = null;
        if (viewModel.TrySelectServiceByName(target))
            NavigateToRoute(AgentsPageRoute.ComponentDetails);
    }

    private async void AgentsPage_Loaded(object sender, RoutedEventArgs e)
    {
        elevatedSession.StateChanged -= ElevatedSession_StateChanged;
        elevatedSession.StateChanged += ElevatedSession_StateChanged;
        SyncElevationState();

        if (!viewModel.HasLoaded && viewModel.RefreshCommand is IAsyncRelayCommand refreshCommand)
        {
            await refreshCommand.ExecuteAsync(null);
        }

        TryApplyPendingServiceNavigation();
    }

    private void AgentsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        elevatedSession.StateChanged -= ElevatedSession_StateChanged;
    }

    private void ElevatedSession_StateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(SyncElevationState);
    }

    private void SyncElevationState()
    {
        viewModel.RefreshElevationState();
        ElevationSessionToggle.IsChecked = viewModel.IsElevatedSessionActive;
    }

    private async void ElevationSessionToggle_Click(object sender, RoutedEventArgs e)
    {
        // Keep ToggleButton visual state driven by IsElevatedSessionActive until the operation settles.
        ElevationSessionToggle.IsChecked = viewModel.IsElevatedSessionActive;
        await viewModel.ToggleElevatedSessionAsync();
        ElevationSessionToggle.IsChecked = viewModel.IsElevatedSessionActive;
    }

    private async void RegisterService_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || !viewModel.CanRegisterService)
            return;

        dialogOpen = true;
        try
        {
            var dialog = new ServiceRegistrationDialog(viewModel, XamlRoot);
            await dialog.ShowAsync();
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private void HeaderBreadcrumb_ItemClicked(
        BreadcrumbBar sender,
        BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is not AgentsBreadcrumbItem item)
        {
            return;
        }

        if (!viewModel.TryNavigateToBreadcrumb(item, out var route))
        {
            return;
        }

        NavigateToRoute(route);
    }

    private void NavigateToRoute(AgentsPageRoute route)
    {
        var pageType = route switch
        {
            AgentsPageRoute.Overview => typeof(AgentsOverviewPage),
            AgentsPageRoute.ComponentDetails => typeof(AgentComponentDetailsPage),
            _ => typeof(AgentsOverviewPage)
        };

        if (ContentFrame.Content?.GetType() == pageType)
        {
            return;
        }

        ContentFrame.Navigate(
            pageType,
            viewModel,
            new SlideNavigationTransitionInfo
            {
                Effect = SlideNavigationTransitionEffect.FromLeft
            });
    }

    public bool TryRefresh()
    {
        if (!viewModel.RefreshCommand.CanExecute(null)) return false;
        viewModel.RefreshCommand.Execute(null);
        return true;
    }

    public bool TryFocusSearch() => false;

    public bool TryHandleEscape()
    {
        if (ContentFrame.Content is AgentComponentDetailsPage
            && viewModel.TryNavigateToBreadcrumb(new AgentsBreadcrumbItem("Службы", AgentsPageRoute.Overview), out var route))
        {
            NavigateToRoute(route);
            return true;
        }
        return false;
    }

    public bool TryHandleDelete()
        => ContentFrame.Content is AgentComponentDetailsPage details && details.TryTriggerDelete();

    public bool TryHandleCopy(bool includeHeaders) => false;
}
