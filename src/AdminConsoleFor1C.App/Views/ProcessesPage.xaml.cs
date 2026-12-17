using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class ProcessesPage : Page
{
    private readonly ProcessesPageViewModel viewModel;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool isPageActive;
    private bool dialogOpen;
    private bool sampledCpuOnce;

    public ProcessesPage()
    {
        InitializeComponent();

        viewModel = App.Services.GetRequiredService<ProcessesPageViewModel>();
        DataContext = viewModel;

        Loaded += ProcessesPage_Loaded;
        Unloaded += ProcessesPage_Unloaded;
        timer.Tick += async (_, _) =>
        {
            if (isPageActive && viewModel.IsAutoRefreshEnabled && !dialogOpen && !viewModel.IsRefreshing && !viewModel.IsActionRunning)
                await viewModel.RefreshAsync();
        };
    }

    private async void ProcessesPage_Loaded(object sender, RoutedEventArgs e)
    {
        isPageActive = true;
        await viewModel.RefreshAsync();
        if (!isPageActive) return;
        timer.Start();

        // Trigger one non-blocking follow-up sample so CPU % is populated automatically after initial load.
        if (!sampledCpuOnce && viewModel.ProcessCount > 0)
        {
            sampledCpuOnce = true;
            await Task.Delay(1000);
            if (isPageActive && !dialogOpen && !viewModel.IsRefreshing && !viewModel.IsActionRunning)
                await viewModel.RefreshAsync();
        }
    }

    private void ProcessesPage_Unloaded(object sender, RoutedEventArgs e)
    {
        isPageActive = false;
        timer.Stop();
    }

    private async void TerminateProcess_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || viewModel.IsActionRunning || sender is not FrameworkElement { DataContext: OneCProcessItemViewModel process })
            return;

        dialogOpen = true;
        try
        {
            var serviceLine = string.IsNullOrWhiteSpace(process.RelatedServiceDisplayName)
                ? string.Empty
                : $"\nСлужба: {process.RelatedServiceDisplayName}";
            var elevationNote = viewModel.WillPromptForElevation
                ? "\n\nWindows запросит права администратора."
                : string.Empty;
            var confirmed = await AdminDialogHelpers.ConfirmActionAsync(
                XamlRoot,
                "Завершить процесс 1С?",
                $"{process.ProcessName} (PID {process.ProcessId})\n{process.RoleText} · RAM: {process.MemoryText} · Время работы: {process.UptimeText}{serviceLine}\n\nПринудительное завершение может прервать активные сеансы и транзакции.{elevationNote}",
                "Завершить процесс");
            if (confirmed)
                await viewModel.TerminateProcessAsync(process);
        }
        finally
        {
            dialogOpen = false;
        }
    }
}
