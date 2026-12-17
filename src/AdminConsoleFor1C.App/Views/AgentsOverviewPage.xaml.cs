using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class AgentsOverviewPage : Page
{
    private AgentsPageViewModel viewModel = null!;
    private bool dialogOpen;

    public AgentsOverviewPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        viewModel = (AgentsPageViewModel)e.Parameter;
        DataContext = viewModel;
    }

    private void ComponentCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentComponentItemViewModel component })
            OpenDetails(component);
    }

    private void OpenDetails_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentComponentItemViewModel component })
            OpenDetails(component);
    }

    private void OpenDetails(AgentComponentItemViewModel component)
    {
        viewModel.OpenComponentDetailsCommand.Execute(component);
        Frame.Navigate(
            typeof(AgentComponentDetailsPage),
            viewModel,
            new SlideNavigationTransitionInfo
            {
                Effect = SlideNavigationTransitionEffect.FromRight
            });
    }

    private async void QuickStart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AgentComponentItemViewModel component } || !viewModel.CanRunQuickActions)
            return;
        await viewModel.ExecuteQuickServiceActionAsync(component, OneCServiceControlAction.Start);
    }

    private async void QuickStop_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || sender is not FrameworkElement { DataContext: AgentComponentItemViewModel component } || !viewModel.CanRunQuickActions)
            return;
        dialogOpen = true;
        try
        {
            var confirmed = await AdminDialogHelpers.ConfirmActionAsync(
                XamlRoot,
                "Остановить службу?",
                $"{component.Title}\n{component.SummaryDescription}\n\nВсе активные сеансы и процессы этой службы будут остановлены.",
                "Остановить");
            if (confirmed)
                await viewModel.ExecuteQuickServiceActionAsync(component, OneCServiceControlAction.Stop);
        }
        finally { dialogOpen = false; }
    }

    private async void QuickRestart_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || sender is not FrameworkElement { DataContext: AgentComponentItemViewModel component } || !viewModel.CanRunQuickActions)
            return;
        dialogOpen = true;
        try
        {
            var confirmed = await AdminDialogHelpers.ConfirmActionAsync(
                XamlRoot,
                "Перезапустить службу?",
                $"{component.Title}\n{component.SummaryDescription}\n\nСлужба и все её процессы будут перезапущены.",
                "Перезапустить");
            if (confirmed)
                await viewModel.ExecuteQuickServiceActionAsync(component, OneCServiceControlAction.Restart);
        }
        finally { dialogOpen = false; }
    }

    private async void OpenInfobases_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentComponentItemViewModel component })
            await viewModel.OpenInfobasesAsync(component);
    }

    private async void OpenSessions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentComponentItemViewModel component })
            await viewModel.OpenSessionsAsync(component);
    }

    private void OpenSrvinfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentComponentItemViewModel component })
            viewModel.OpenDirectory(component.DataDirectory, "Каталог данных srvinfo");
    }

    private void OpenBin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentComponentItemViewModel component })
            viewModel.OpenDirectory(component.BinDirectory, "Каталог bin");
    }

    private async void EditService_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentComponentItemViewModel component }
            && viewModel.FindService(component.ServiceName) is { } service)
        {
            await ShowRegistrationDialogAsync(editingService: service);
        }
    }

    private async void RegisterService_Click(object sender, RoutedEventArgs e)
    {
        await ShowRegistrationDialogAsync();
    }

    private async void RegisterCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgentServiceCandidateItemViewModel candidate })
            await ShowRegistrationDialogAsync(executablePath: candidate.ExecutablePathText);
    }

    private async Task ShowRegistrationDialogAsync(string? executablePath = null, OneCServiceInfo? editingService = null)
    {
        if (dialogOpen || !viewModel.CanRegisterService)
            return;

        dialogOpen = true;
        try
        {
            var dialog = new ServiceRegistrationDialog(viewModel, XamlRoot, executablePath, editingService);
            await dialog.ShowAsync();
        }
        finally
        {
            dialogOpen = false;
        }
    }
}
