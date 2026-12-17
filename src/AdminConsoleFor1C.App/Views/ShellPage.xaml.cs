using AdminConsoleFor1C.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class ShellPage : Page
{
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private AdminConsoleSection? currentSection;
    private bool updatingNavigationSelection;

    public ShellPage()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            navigationService.NavigationRequested -= OnNavigationRequested;
            navigationService.NavigationRequested += OnNavigationRequested;
        };
        Unloaded += (_, _) => navigationService.NavigationRequested -= OnNavigationRequested;

        var initialSection = AdminConsoleSections.ResolveInitial(settingsStore.Current.LastSectionTag);
        SelectNavigationItem(initialSection);
        NavigateToSection(initialSection, null, persist: false);
    }

    private NavigationViewItem? GetNavigationItem(AdminConsoleSection section) => section switch
    {
        AdminConsoleSection.Agents => AgentsNavigationItem,
        AdminConsoleSection.Processes => ProcessesNavigationItem,
        AdminConsoleSection.Clusters => ClustersNavigationItem,
        AdminConsoleSection.Infobases => InfobasesNavigationItem,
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
            AdminConsoleSection.Agents => typeof(AgentsPage),
            AdminConsoleSection.Processes => typeof(ProcessesPage),
            AdminConsoleSection.Clusters => typeof(ClustersPage),
            AdminConsoleSection.Infobases => typeof(InfobasesPage),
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

    internal void HandlePreviewKeyDown(KeyRoutedEventArgs e)
    {
        if (ContentFrame.Content is ISectionShortcutHandler handler
            && AppKeyboardShortcuts.TryDispatch(XamlRoot, handler, e))
        {
            e.Handled = true;
        }
    }
}
