using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Settings;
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
    private static Window? activeMainWindow;

    internal static void RequestShutdown()
    {
        var window = activeMainWindow;
        if (window is null)
            return;

        if (window.DispatcherQueue is { } dispatcher && !dispatcher.HasThreadAccess)
            dispatcher.TryEnqueue(window.Close);
        else
            window.Close();
    }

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
        _ = Services.GetRequiredService<IAppSettingsStore>();
        _window = new MainWindow();
        activeMainWindow = _window;
        MainWindowId = _window.AppWindow.Id;
        _window.Closed += OnMainWindowClosed;
        _window.Activate();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (ReferenceEquals(activeMainWindow, sender))
            activeMainWindow = null;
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
        services.AddSingleton<IAppSettingsStore>(_ =>
        {
            var store = new JsonAppSettingsStore(
                Path.Combine(roamingDirectory, "settings.json"),
                static warning => Logger.Warning("AppSettingsStore", warning));
            store.Load();
            return store;
        });
        services.AddSingleton<IGitHubReleaseChecker>(_ => new GitHubReleaseChecker(
            userAgentVersion: ApplicationVersion.DisplayVersion));
        services.AddSingleton<IAppUpdater>(_ => new GitHubAppUpdater(
            applicationDirectory: AppContext.BaseDirectory,
            updatesDirectory: Path.Combine(localDirectory, "Updates"),
            userAgentVersion: ApplicationVersion.DisplayVersion,
            onWarning: static warning => Logger.Warning("AppUpdater", warning)));
        services.AddSingleton<AppUpdateCoordinator>(sp => new AppUpdateCoordinator(
            sp.GetRequiredService<IGitHubReleaseChecker>(),
            sp.GetRequiredService<IAppUpdater>(),
            sp.GetRequiredService<IAppSettingsStore>(),
            ApplicationVersion.CurrentVersion,
            onInfo: static msg => Logger.Info("AppUpdate", msg),
            onWarning: static msg => Logger.Warning("AppUpdate", msg)));
        services.AddSingleton<IOneCServiceInventory, WindowsOneCServiceInventory>();
        services.AddSingleton<IOneCProcessInventory, WindowsOneCProcessInventory>();
        services.AddSingleton<IOneCAdministrationToolInventory>(sp =>
        {
            var settingsStore = sp.GetRequiredService<IAppSettingsStore>();
            return new WindowsOneCAdministrationToolInventory(() => settingsStore.Current.AdditionalPlatformDirectories);
        });
        services.AddSingleton<IOneCClientExecutableResolver>(sp =>
        {
            var settingsStore = sp.GetRequiredService<IAppSettingsStore>();
            return new OneCClientExecutableResolver(
                sp.GetRequiredService<IOneCAdministrationToolInventory>(),
                extraDirectoriesProvider: () => WindowsOneCAdministrationToolInventory.GetCandidateDirectories(
                    [],
                    settingsStore.Current.AdditionalPlatformDirectories));
        });
        services.AddSingleton<IOneCServiceCandidateInventory>(sp =>
            new WindowsOneCServiceCandidateInventory(sp.GetRequiredService<IOneCAdministrationToolInventory>()));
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

        services.AddSingleton<PooledRasSessionFactory>(sp =>
        {
            var settingsStore = sp.GetRequiredService<IAppSettingsStore>();
            var inner = new TemporaryRasSessionFactory(() =>
            {
                var current = settingsStore.Current;
                return new OneCRasTimeoutOptions(
                    TimeSpan.FromSeconds(current.RasStartupTimeoutSeconds),
                    TimeSpan.FromSeconds(current.RacCommandTimeoutSeconds),
                    TimeSpan.FromSeconds(current.RacCreateInfobaseTimeoutSeconds));
            });
            var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(settingsStore.Current.RasPoolIdleTtlMinutes));
            settingsStore.SettingsChanged += (_, updated) =>
                pool.UpdateIdleTtl(TimeSpan.FromMinutes(updated.RasPoolIdleTtlMinutes));
            return pool;
        });
        services.AddSingleton<IOneCRasSessionFactory>(sp => sp.GetRequiredService<PooledRasSessionFactory>());
        services.AddSingleton<IOneCInfobaseClient, RacInfobaseClient>();
        services.AddSingleton<IOneCServerSessionClient, RacServerSessionClient>();
        services.AddSingleton<IOneCClusterClient, RacClusterClient>();
        services.AddSingleton<IOneCLicenseClient, RacLicenseClient>();
        services.AddSingleton<IOneCLocalLicenseInventory>(sp =>
        {
            var settingsStore = sp.GetRequiredService<IAppSettingsStore>();
            return new WindowsLocalLicenseInventory(
                () => settingsStore.Current.AdditionalPlatformDirectories,
                static warning => Logger.Warning("LocalLicenseInventory", warning));
        });
        services.AddSingleton<IOneCServerConnectionTester, RacServerConnectionTester>();
        services.AddSingleton<OneCInfobaseInventoryReader>();
        services.AddSingleton<OneCServerSessionInventoryReader>();
        services.AddSingleton<OneCClusterInventoryReader>();
        services.AddSingleton<OneCLicenseInventoryReader>();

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

        services.AddSingleton<IBackupCredentialStore>(_ => new DpapiBackupCredentialStore(
            Path.Combine(localDirectory, "backup-credentials.dat"),
            static warning => Logger.Warning("BackupCredentialStore", warning)));
        services.AddSingleton<IBackupHistoryStore>(_ => new JsonBackupHistoryStore(
            Path.Combine(localDirectory, "backup-history.json"),
            static warning => Logger.Warning("BackupHistoryStore", warning)));
        services.AddSingleton<IBackupJobStore>(_ => new JsonBackupJobStore(
            Path.Combine(roamingDirectory, "backup-jobs.json"),
            static warning => Logger.Warning("BackupJobStore", warning)));
        services.AddSingleton<WindowsTaskSchedulerService>();
        services.AddSingleton<IWindowsTaskSchedulerService>(sp => new ElevatedWorkerTaskSchedulerController(
            sp.GetRequiredService<WindowsTaskSchedulerService>(),
            sp.GetRequiredService<ElevatedWorkerOneCServiceController>()));
        services.AddSingleton<IBackupRetentionService>(sp =>
            new BackupRetentionService(sp.GetRequiredService<IBackupHistoryStore>()));
        services.AddSingleton<IBackupEventLogService>(sp =>
        {
            var worker = sp.GetRequiredService<ElevatedWorkerOneCServiceController>();
            return new WindowsEventLogBackupNotifier(ct => worker.RegisterEventLogSourceAsync(ct));
        });
        services.AddSingleton<IBackupToolLocator>(sp =>
            new BackupToolLocator(sp.GetRequiredService<IOneCAdministrationToolInventory>()));
        services.AddSingleton<ISqlBackupEngine, SqlBackupEngine>();
        services.AddSingleton<IIbcmdBackupEngine, IbcmdBackupEngine>();
        services.AddSingleton<OneCBackupOrchestrator>(sp =>
        {
            var settingsStore = sp.GetRequiredService<IAppSettingsStore>();
            return new OneCBackupOrchestrator(
                sp.GetRequiredService<IBackupToolLocator>(),
                sp.GetRequiredService<ISqlBackupEngine>(),
                sp.GetRequiredService<IIbcmdBackupEngine>(),
                sp.GetRequiredService<IOneCInfobaseClient>(),
                sp.GetRequiredService<IOneCServerSessionClient>(),
                sp.GetRequiredService<IBackupHistoryStore>(),
                sp.GetRequiredService<IBackupCredentialStore>(),
                sp.GetRequiredService<IBackupRetentionService>(),
                sp.GetRequiredService<IBackupEventLogService>(),
                () => settingsStore.Current.BackupEventLogEnabled);
        });

        services.AddSingleton<ClustersPageViewModel>();
        services.AddSingleton<InfobasesPageViewModel>();
        services.AddSingleton<BackupsPageViewModel>();
        services.AddSingleton<SessionsPageViewModel>();
        services.AddSingleton<LicensesPageViewModel>(sp => new LicensesPageViewModel(
            sp.GetRequiredService<OneCLicenseInventoryReader>(),
            sp.GetRequiredService<ServerConnectionRegistry>(),
            sp.GetRequiredService<IOneCLocalLicenseInventory>()));
        services.AddSingleton<OverviewPageViewModel>();
        services.AddTransient<AgentsPageViewModel>();
        services.AddTransient<ProcessesPageViewModel>();
        services.AddTransient<SettingsPageViewModel>();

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
