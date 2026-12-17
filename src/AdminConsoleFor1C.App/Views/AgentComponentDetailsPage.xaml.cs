using System.ComponentModel;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class AgentComponentDetailsPage : Page
{
    private AgentsPageViewModel? subscribedViewModel;
    private bool dialogOpen;

    public AgentComponentDetailsPage()
    {
        InitializeComponent();
        Loaded += AgentComponentDetailsPage_Loaded;
        Unloaded += AgentComponentDetailsPage_Unloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        DetachViewModel();
        DataContext = (AgentsPageViewModel)e.Parameter;
        if (IsLoaded)
            AttachViewModel();
        SyncServiceOperationInfoBar();
    }

    private void AgentComponentDetailsPage_Loaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel();
        SyncServiceOperationInfoBar();
    }

    private void AgentComponentDetailsPage_Unloaded(object sender, RoutedEventArgs e)
        => DetachViewModel();

    private void AttachViewModel()
    {
        DetachViewModel();
        if (DataContext is AgentsPageViewModel viewModel)
        {
            subscribedViewModel = viewModel;
            viewModel.PropertyChanged += ViewModel_PropertyChanged;
        }
    }

    private void DetachViewModel()
    {
        if (subscribedViewModel is not null)
        {
            subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            subscribedViewModel = null;
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(AgentsPageViewModel.HasServiceOperationMessage))
            SyncServiceOperationInfoBar();
    }

    private void SyncServiceOperationInfoBar()
    {
        if (ServiceOperationInfoBar is null || DataContext is not AgentsPageViewModel viewModel) return;
        if (ServiceOperationInfoBar.IsOpen != viewModel.HasServiceOperationMessage)
            ServiceOperationInfoBar.IsOpen = viewModel.HasServiceOperationMessage;
    }

    private void ServiceOperationInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton && DataContext is AgentsPageViewModel viewModel)
            viewModel.ServiceOperationMessage = null;
    }

    private async void OpenInfobases_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AgentsPageViewModel { SelectedComponent: { } component } viewModel)
            await viewModel.OpenInfobasesAsync(component);
    }

    private async void OpenSessions_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AgentsPageViewModel { SelectedComponent: { } component } viewModel)
            await viewModel.OpenSessionsAsync(component);
    }

    private void OpenSrvinfo_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AgentsPageViewModel { SelectedComponent: { } component } viewModel)
            viewModel.OpenDirectory(component.DataDirectory, "Каталог данных srvinfo");
    }

    private void OpenBin_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AgentsPageViewModel { SelectedComponent: { } component } viewModel)
            viewModel.OpenDirectory(component.BinDirectory, "Каталог bin");
    }

    private async void EditService_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || DataContext is not AgentsPageViewModel { CanEditSelectedService: true } viewModel
            || viewModel.SelectedService is not { } service)
            return;
        dialogOpen = true;
        try
        {
            var dialog = new ServiceRegistrationDialog(viewModel, XamlRoot, editingService: service);
            await dialog.ShowAsync();
        }
        finally { dialogOpen = false; }
    }

    private async void DeleteService_Click(object sender, RoutedEventArgs e)
        => await DeleteServiceAsync();

    internal bool TryTriggerDelete()
    {
        if (dialogOpen || DataContext is not AgentsPageViewModel { CanDeleteSelectedService: true, SelectedService: not null })
            return false;
        _ = DeleteServiceAsync();
        return true;
    }

    private async Task DeleteServiceAsync()
    {
        if (dialogOpen || DataContext is not AgentsPageViewModel { CanDeleteSelectedService: true } viewModel
            || viewModel.SelectedService is not { } service)
            return;
        dialogOpen = true;
        try
        {
            var dialog = new ServiceDeletionDialog(viewModel, service, XamlRoot);
            await dialog.ShowAsync();
            if (viewModel.SelectedService is null)
            {
                viewModel.TryNavigateToBreadcrumb(new AgentsBreadcrumbItem("Службы", AgentsPageRoute.Overview), out _);
                Frame.Navigate(typeof(AgentsOverviewPage), viewModel, new SuppressNavigationTransitionInfo());
            }
        }
        finally { dialogOpen = false; }
    }
}
