using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;

namespace AdminConsoleFor1C.App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private static bool globalHandlersRegistered;
    private readonly ServiceProvider serviceProvider;
    private Window? _window;

    internal static RollingFileLogger Logger { get; } = new(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AdminConsoleFor1C",
            "Logs"));

    internal static IServiceProvider Services { get; private set; } = null!;
    internal static WindowId MainWindowId { get; private set; }

    /// <summary>
    /// Initializes the singleton application object.
    /// </summary>
    public App()
    {
        RegisterGlobalExceptionHandlers();
        serviceProvider = BuildServiceProvider();
        Services = serviceProvider;
        InitializeComponent();
    }

    internal static ServerConnectionEditorViewModel CreateConnectionEditorViewModel(OneCServerConnectionProfile? profile)
        => new(
            profile,
            Services.GetRequiredService<IOneCServiceInventory>(),
            Services.GetRequiredService<IOneCAdministrationToolInventory>(),
            Services.GetRequiredService<IOneCServerConnectionTester>(),
            static (directory, requireRas) => TemporaryRasSessionFactory.GetPlatformVersion(directory, requireRas));

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Logger.Info("App", $"Starting {ApplicationVersion.WindowTitle}.");
        _window = new MainWindow();
        MainWindowId = _window.AppWindow.Id;
        _window.Closed += OnMainWindowClosed;
        _window.Activate();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        try
        {
            serviceProvider.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Error("App", "Failed to dispose application services on shutdown.", ex);
        }
    }

    private static ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        var roamingDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AdminConsoleFor1C");
        var localDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AdminConsoleFor1C");

        services.AddSingleton(Logger);
        services.AddSingleton<IOneCServiceInventory, WindowsOneCServiceInventory>();
        services.AddSingleton<IOneCProcessInventory, WindowsOneCProcessInventory>();
        services.AddSingleton<IOneCServiceCandidateInventory, WindowsOneCServiceCandidateInventory>();
        services.AddSingleton<IOneCAdministrationToolInventory, WindowsOneCAdministrationToolInventory>();
        services.AddSingleton<IWindowsUserAccountInventory, WindowsUserAccountInventory>();
        services.AddSingleton<ElevatedWorkerOneCServiceController>(_ =>
            new ElevatedWorkerOneCServiceController(ElevatedWorkerPaths.ResolveWorkerPath()));
        services.AddSingleton<IOneCServiceController>(sp => sp.GetRequiredService<ElevatedWorkerOneCServiceController>());
        services.AddSingleton<IElevatedSessionController>(sp => sp.GetRequiredService<ElevatedWorkerOneCServiceController>());
        services.AddSingleton<AppNavigationService>();
        services.AddSingleton<AgentComponentPresentationBuilder>();

        services.AddSingleton<IOneCServerConnectionStore>(_ => new JsonOneCServerConnectionStore(
            Path.Combine(roamingDirectory, "server-connections.json"),
            static warning => Logger.Warning("ServerConnectionStore", warning)));
        services.AddSingleton<IOneCCredentialStore>(_ => new DpapiOneCCredentialStore(
            Path.Combine(localDirectory, "credentials.dat"),
            static warning => Logger.Warning("CredentialStore", warning)));
        services.AddSingleton(sp => new LocalServerConnectionCatalog(
            sp.GetRequiredService<IOneCServiceInventory>(),
            Environment.MachineName));
        services.AddSingleton<OneCClusterSnapshotCache>();

        services.AddSingleton<PooledRasSessionFactory>(_ =>
            new PooledRasSessionFactory(new TemporaryRasSessionFactory(), PooledRasSessionFactory.DefaultIdleTtl));
        services.AddSingleton<IOneCRasSessionFactory>(sp => sp.GetRequiredService<PooledRasSessionFactory>());
        services.AddSingleton<IOneCInfobaseClient, RacInfobaseClient>();
        services.AddSingleton<IOneCServerSessionClient, RacServerSessionClient>();
        services.AddSingleton<IOneCServerConnectionTester, RacServerConnectionTester>();
        services.AddSingleton<OneCInfobaseInventoryReader>();
        services.AddSingleton<OneCServerSessionInventoryReader>();

        services.AddSingleton(sp =>
        {
            var registry = new ServerConnectionRegistry(
                sp.GetRequiredService<IOneCServerConnectionStore>(),
                sp.GetRequiredService<LocalServerConnectionCatalog>(),
                sp.GetRequiredService<IOneCCredentialStore>(),
                sp.GetRequiredService<OneCClusterSnapshotCache>());
            var pool = sp.GetRequiredService<PooledRasSessionFactory>();
            registry.ConnectionInvalidated += (_, profile) => pool.Invalidate(profile);
            return registry;
        });

        services.AddSingleton<InfobasesPageViewModel>();
        services.AddSingleton<SessionsPageViewModel>();
        services.AddTransient<AgentsPageViewModel>();
        services.AddTransient<ProcessesPageViewModel>();

        return services.BuildServiceProvider(validateScopes: true);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        UnhandledException += OnApplicationUnhandledException;
        if (globalHandlersRegistered)
        {
            return;
        }

        globalHandlersRegistered = true;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void OnApplicationUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Logger.Fatal("Application.UnhandledException", e.Message ?? "Unhandled WinUI exception.", e.Exception);
    }

    private static void OnAppDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            Logger.Fatal("AppDomain.UnhandledException", $"IsTerminating={e.IsTerminating}. {exception.Message}", exception);
            return;
        }

        Logger.Fatal("AppDomain.UnhandledException", $"IsTerminating={e.IsTerminating}. {e.ExceptionObject}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logger.Error("TaskScheduler.UnobservedTaskException", e.Exception.Message, e.Exception);
        e.SetObserved();
    }
}
