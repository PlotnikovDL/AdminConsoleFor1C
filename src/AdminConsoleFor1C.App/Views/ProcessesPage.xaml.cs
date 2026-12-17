using System.ComponentModel;
using AdminConsoleFor1C.App.Dialogs;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Views;

public sealed partial class ProcessesPage : Page, ISectionShortcutHandler
{
    private readonly ProcessesPageViewModel viewModel;
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(AppSettings.DefaultProcessesAutoRefreshSeconds) };
    private bool isPageActive;
    private bool dialogOpen;
    private bool sampledCpuOnce;

    public ProcessesPage()
    {
        InitializeComponent();

        viewModel = App.Services.GetRequiredService<ProcessesPageViewModel>();
        DataContext = viewModel;
        ApplySettings(settingsStore.Current);

        Loaded += ProcessesPage_Loaded;
        Unloaded += ProcessesPage_Unloaded;
        timer.Tick += async (_, _) =>
        {
            if (isPageActive && viewModel.IsAutoRefreshEnabled && !dialogOpen && !viewModel.IsRefreshing && !viewModel.IsActionRunning)
                await viewModel.RefreshAsync();
        };
    }

    private void ApplySettings(AppSettings settings)
    {
        var seconds = settings.ProcessesAutoRefreshIntervalSeconds;
        timer.Interval = TimeSpan.FromSeconds(seconds);
        if (AutoRefreshLabel is not null)
            AutoRefreshLabel.Text = $"Авто ({seconds} с)";
        if (AutoRefreshToggle is not null)
            ToolTipService.SetToolTip(AutoRefreshToggle, $"Обновлять список процессов и загрузку CPU каждые {seconds} с");
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
    {
        DispatcherQueue?.TryEnqueue(() => ApplySettings(settings));
    }

    private async void ProcessesPage_Loaded(object sender, RoutedEventArgs e)
    {
        isPageActive = true;
        settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
        settingsStore.SettingsChanged += SettingsStore_SettingsChanged;
        viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        viewModel.PropertyChanged += ViewModel_PropertyChanged;
        ApplySettings(settingsStore.Current);
        SyncActionInfoBar();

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
        settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
        viewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(ProcessesPageViewModel.HasActionMessage))
            SyncActionInfoBar();
    }

    private void SyncActionInfoBar()
    {
        if (ActionInfoBar is not null && ActionInfoBar.IsOpen != viewModel.HasActionMessage)
            ActionInfoBar.IsOpen = viewModel.HasActionMessage;
    }

    private void ActionInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            viewModel.ActionMessage = null;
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

    public bool TryRefresh()
    {
        if (dialogOpen || !viewModel.RefreshCommand.CanExecute(null)) return false;
        viewModel.RefreshCommand.Execute(null);
        return true;
    }

    public bool TryFocusSearch()
    {
        if (ProcessSearchBox is null) return false;
        var focused = ProcessSearchBox.Focus(FocusState.Keyboard);
        ProcessSearchBox.SelectAll();
        return focused;
    }

    public bool TryHandleEscape()
    {
        if (!string.IsNullOrEmpty(viewModel.SearchText))
        {
            viewModel.SearchText = string.Empty;
            return true;
        }
        return false;
    }

    public bool TryHandleDelete() => false;

    public bool TryHandleCopy(bool includeHeaders) => false;
}
