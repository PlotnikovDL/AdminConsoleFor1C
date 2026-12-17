using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class ShellPage : Page
{
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private AdminConsoleSection? currentSection;
    private bool updatingNavigationSelection;

    public ShellPage()
    {
        InitializeComponent();

        Loaded += (_, _) => navigationService.NavigationRequested += OnNavigationRequested;
        Unloaded += (_, _) => navigationService.NavigationRequested -= OnNavigationRequested;

        RootNavigation.SelectedItem = AgentsNavigationItem;
        NavigateToSection(AdminConsoleSection.Agents, null);
    }

    private void OnNavigationRequested(AdminConsoleSection section, object? parameter)
    {
        var item = section switch
        {
            AdminConsoleSection.Agents => AgentsNavigationItem,
            AdminConsoleSection.Processes => ProcessesNavigationItem,
            AdminConsoleSection.Infobases => InfobasesNavigationItem,
            AdminConsoleSection.Sessions => SessionsNavigationItem,
            _ => null
        };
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

        NavigateToSection(section, parameter, forceNavigate: parameter is not null);
    }

    private void RootNavigation_SelectionChanged(
        NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (updatingNavigationSelection) return;
        if (args.SelectedItemContainer?.Tag is string tag)
        {
            NavigateToSection(AdminConsoleSections.FromTag(tag), null);
        }
    }

    private void NavigateToSection(AdminConsoleSection section, object? parameter, bool forceNavigate = false)
    {
        if (!forceNavigate && currentSection == section)
        {
            return;
        }

        var pageType = section switch
        {
            AdminConsoleSection.Agents => typeof(AgentsPage),
            AdminConsoleSection.Processes => typeof(ProcessesPage),
            AdminConsoleSection.Infobases => typeof(InfobasesPage),
            AdminConsoleSection.Sessions => typeof(SessionsPage),
            _ => null
        };

        if (pageType is null)
        {
            return;
        }

        currentSection = section;
        ContentFrame.Navigate(pageType, parameter);
    }
}
