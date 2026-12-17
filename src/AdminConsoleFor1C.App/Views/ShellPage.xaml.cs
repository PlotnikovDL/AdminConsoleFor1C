using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class ShellPage : Page
{
    private AdminConsoleSection? currentSection;

    public ShellPage()
    {
        InitializeComponent();

        RootNavigation.SelectedItem = AgentsNavigationItem;
        NavigateToSection(AdminConsoleSection.Agents);
    }

    private void RootNavigation_SelectionChanged(
        NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag)
        {
            NavigateToSection(AdminConsoleSections.FromTag(tag));
        }
    }

    private void NavigateToSection(AdminConsoleSection section)
    {
        if (currentSection == section)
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
        ContentFrame.Navigate(pageType);
    }
}
