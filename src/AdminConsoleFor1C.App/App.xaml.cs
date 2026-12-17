using AdminConsoleFor1C.Infrastructure.Services;
using Microsoft.UI.Xaml;

namespace AdminConsoleFor1C.App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private static bool globalHandlersRegistered;
    private Window? _window;

    internal static RollingFileLogger Logger { get; } = new(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AdminConsoleFor1C",
            "Logs"));

    /// <summary>
    /// Initializes the singleton application object.
    /// </summary>
    public App()
    {
        RegisterGlobalExceptionHandlers();
        InitializeComponent();
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Logger.Info("App", $"Starting {ApplicationVersion.WindowTitle}.");
        _window = new MainWindow();
        _window.Activate();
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
