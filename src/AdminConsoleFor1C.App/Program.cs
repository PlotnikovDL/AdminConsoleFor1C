using System.Runtime.CompilerServices;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.App;

public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], ElevatedWorkerCommandRunner.ModeArgument, StringComparison.Ordinal))
        {
            var workerArgs = args.Length == 1 ? [] : args[1..];
            // Execute on a thread-pool (MTA) thread before WinUI/XAML starts so WMI/service calls do not run on an STA thread.
            return Task.Run(() => ElevatedWorkerCommandRunner.RunAsync(workerArgs)).GetAwaiter().GetResult();
        }

        StartWinUiApplication();
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StartWinUiApplication()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
