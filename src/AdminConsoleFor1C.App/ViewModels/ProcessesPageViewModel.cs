using System.Collections.ObjectModel;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Collections;
using AdminConsoleFor1C.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed record ProcessKindFilterOption(OneCProcessKind? Kind, string Label)
{
    public override string ToString() => Label;
}

public enum ProcessSortMode
{
    KindAndPid,
    MemoryDescending,
    CpuDescending,
    UptimeDescending,
    PortAscending,
    ServiceName
}

public sealed record ProcessSortOption(ProcessSortMode Mode, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class ProcessesPageViewModel : ObservableObject
{
    private readonly OneCProcessInventoryReader inventoryReader;
    private readonly IOneCServiceController serviceController;
    private readonly IElevatedSessionController elevatedSession;
    private readonly AgentComponentPresentationBuilder componentBuilder;
    private readonly Dictionary<(uint ProcessId, long StartedTicks), OneCProcessItemViewModel> processInstanceCache = [];
    private List<OneCProcessItemViewModel> allProcesses = [];

    public ProcessesPageViewModel(
        IOneCProcessInventory processInventory,
        IOneCServiceInventory serviceInventory,
        IOneCServiceController serviceController,
        IElevatedSessionController elevatedSession,
        AgentComponentPresentationBuilder componentBuilder)
    {
        inventoryReader = new(processInventory, serviceInventory);
        this.serviceController = serviceController;
        this.elevatedSession = elevatedSession;
        this.componentBuilder = componentBuilder;
        SelectedKindFilter = KindFilters[0];
        SelectedSort = SortOptions[0];
    }

    public ObservableCollection<OneCProcessItemViewModel> Processes { get; } = [];

    public IReadOnlyList<ProcessKindFilterOption> KindFilters { get; } =
    [
        new(null, "Все типы"),
        new(OneCProcessKind.ServerAgent, "Агент сервера (ragent)"),
        new(OneCProcessKind.ClusterManager, "Менеджер кластера (rmngr)"),
        new(OneCProcessKind.WorkerProcess, "Рабочий процесс (rphost)"),
        new(OneCProcessKind.AdministrationServer, "Сервер администрирования (ras)"),
        new(OneCProcessKind.DebugServer, "Сервер отладки (dbgs)"),
        new(OneCProcessKind.RepositoryServer, "Сервер хранилища (crserver)"),
        new(OneCProcessKind.StandaloneServer, "Автономный сервер (ibsrv)")
    ];

    public IReadOnlyList<ProcessSortOption> SortOptions { get; } =
    [
        new(ProcessSortMode.KindAndPid, "По типу и PID"),
        new(ProcessSortMode.MemoryDescending, "По RAM (убыв.)"),
        new(ProcessSortMode.CpuDescending, "По CPU (убыв.)"),
        new(ProcessSortMode.UptimeDescending, "По времени работы (убыв.)"),
        new(ProcessSortMode.PortAscending, "По порту"),
        new(ProcessSortMode.ServiceName, "По службе")
    ];

    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(RefreshProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [ObservableProperty]
    public partial bool HasLoaded { get; set; }

    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [ObservableProperty]
    public partial int ProcessCount { get; set; }

    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ErrorInfoBarVisibility))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    [NotifyPropertyChangedFor(nameof(HasServiceCorrelationWarning))]
    [NotifyPropertyChangedFor(nameof(ServiceCorrelationWarningVisibility))]
    [ObservableProperty]
    public partial string? ServiceCorrelationWarningText { get; set; }

    [NotifyPropertyChangedFor(nameof(HasActionMessage))]
    [NotifyPropertyChangedFor(nameof(ActionInfoBarVisibility))]
    [ObservableProperty]
    public partial string? ActionMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity ActionSeverity { get; set; } = InfoBarSeverity.Informational;

    [ObservableProperty]
    public partial bool IsActionRunning { get; set; }

    [ObservableProperty]
    public partial bool IsAutoRefreshEnabled { get; set; }

    [ObservableProperty]
    public partial ProcessKindFilterOption? SelectedKindFilter { get; set; }

    [ObservableProperty]
    public partial ProcessSortOption? SelectedSort { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    public bool WillPromptForElevation => elevatedSession.WillPromptForElevation;

    public string HeaderSubtitle
    {
        get
        {
            if (IsRefreshing && !HasLoaded) return "Обновление списка процессов";
            if (HasError) return "Не удалось обновить процессы 1С";
            if (!HasLoaded) return "Сведения о процессах еще не загружены";
            if (allProcesses.Count == 0) return "Нет данных о процессах 1С";
            var totalMemory = allProcesses.Where(static p => p.WorkingSetBytes > 0).Sum(static p => p.WorkingSetBytes);
            var shown = Processes.Count == allProcesses.Count
                ? $"Найдено {AgentComponentTextFormatter.FormatProcessCount(allProcesses.Count)}"
                : $"Показано {Processes.Count} из {allProcesses.Count}";
            return totalMemory > 0
                ? $"{shown} · всего RAM: {ServerSessionRow.FormatBytes(totalMemory)}"
                : shown;
        }
    }

    public string ProcessesStatusText => IsRefreshing ? "Обновление" : "Нет данных о процессах 1С";
    public string EmptyStateHeader => allProcesses.Count == 0 ? "Процессы не найдены" : "По фильтру процессы не найдены";
    public string EmptyStateDescription => allProcesses.Count == 0
        ? "На этом компьютере не обнаружены процессы 1С"
        : "Измените тип процесса или строку поиска.";

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool HasServiceCorrelationWarning => !string.IsNullOrWhiteSpace(ServiceCorrelationWarningText);
    public bool HasActionMessage => !string.IsNullOrWhiteSpace(ActionMessage);

    public Visibility ServiceCorrelationWarningVisibility => HasServiceCorrelationWarning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ErrorInfoBarVisibility => HasError ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActionInfoBarVisibility => HasActionMessage ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RefreshProgressVisibility => IsRefreshing ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ProcessesListVisibility => Processes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyStateVisibility => HasLoaded && !IsRefreshing && !HasError && Processes.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;

        try
        {
            ErrorText = null;
            ServiceCorrelationWarningText = null;

            var snapshot = await inventoryReader.ReadAsync();
            if (!snapshot.IsServiceCorrelationAvailable)
            {
                ServiceCorrelationWarningText = "Список процессов загружен. Сведения о службах Windows недоступны, поэтому сопоставление со службами не выполнено."
                    + (string.IsNullOrWhiteSpace(snapshot.ServiceCorrelationError) ? string.Empty : $"\n{snapshot.ServiceCorrelationError}");
            }
            var built = componentBuilder.BuildProcessItems(snapshot.Processes, snapshot.IsServiceCorrelationAvailable);
            var activeKeys = new HashSet<(uint ProcessId, long StartedTicks)>(built.Count);
            var nextProcesses = new List<OneCProcessItemViewModel>(built.Count);
            foreach (var fresh in built)
            {
                var key = fresh.InstanceKey;
                activeKeys.Add(key);
                if (processInstanceCache.TryGetValue(key, out var existing))
                {
                    existing.UpdateFrom(fresh);
                    nextProcesses.Add(existing);
                }
                else
                {
                    processInstanceCache[key] = fresh;
                    nextProcesses.Add(fresh);
                }
            }
            foreach (var staleKey in processInstanceCache.Keys.Where(k => !activeKeys.Contains(k)).ToArray())
                processInstanceCache.Remove(staleKey);

            allProcesses = nextProcesses;
            ProcessCount = allProcesses.Count;
            HasLoaded = true;
            ApplyFilterAndSort();
        }
        catch (Exception exception)
        {
            ErrorText = exception.Message;
            HasLoaded = true;
            NotifyProcessStateChanged();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    public async Task TerminateProcessAsync(OneCProcessItemViewModel process)
    {
        if (IsActionRunning) return;
        IsActionRunning = true;
        ActionMessage = null;
        try
        {
            await serviceController.TerminateProcessAsync(
                process.ProcessId,
                process.ProcessName,
                process.StartedAtUtc?.UtcTicks);
            ActionSeverity = InfoBarSeverity.Success;
            ActionMessage = $"Процесс {process.ProcessName} (PID {process.ProcessId}) завершён.";
            await RefreshAsync();
        }
        catch (OperationCanceledException ex)
        {
            ActionSeverity = InfoBarSeverity.Warning;
            ActionMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ActionSeverity = InfoBarSeverity.Error;
            ActionMessage = ex.Message;
        }
        finally
        {
            IsActionRunning = false;
        }
    }

    private void ApplyFilterAndSort()
    {
        IEnumerable<OneCProcessItemViewModel> query = allProcesses;
        if (SelectedKindFilter?.Kind is { } kind)
            query = query.Where(p => p.Kind == kind);

        var search = SearchText.Trim();
        if (search.Length > 0)
            query = query.Where(p => p.SearchIndex.Contains(search, StringComparison.CurrentCultureIgnoreCase));

        query = (SelectedSort?.Mode ?? ProcessSortMode.KindAndPid) switch
        {
            ProcessSortMode.MemoryDescending => query.OrderByDescending(static p => p.WorkingSetBytes).ThenBy(static p => p.ProcessId),
            ProcessSortMode.CpuDescending => query.OrderByDescending(static p => p.CpuUsagePercent).ThenByDescending(static p => p.WorkingSetBytes),
            ProcessSortMode.UptimeDescending => query.OrderByDescending(static p => p.Uptime).ThenBy(static p => p.ProcessId),
            ProcessSortMode.PortAscending => query.OrderBy(static p => p.PrimaryPort ?? int.MaxValue).ThenBy(static p => p.Kind).ThenBy(static p => p.ProcessId),
            ProcessSortMode.ServiceName => query.OrderBy(static p => string.IsNullOrWhiteSpace(p.RelatedServiceDisplayName) ? 1 : 0)
                .ThenBy(static p => p.RelatedServiceDisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(static p => p.Kind)
                .ThenBy(static p => p.ProcessId),
            _ => query.OrderBy(static p => p.Kind).ThenBy(static p => p.PrimaryPort ?? int.MaxValue).ThenBy(static p => p.ProcessId)
        };

        var ordered = query.ToArray();
        ObservableCollectionReconciler.SyncByKey(
            Processes,
            ordered,
            static p => p.InstanceKey,
            static (a, b) => ReferenceEquals(a, b));

        NotifyProcessStateChanged();
    }

    private bool CanRefresh() => !IsRefreshing;

    partial void OnIsRefreshingChanged(bool value) => RefreshCommand.NotifyCanExecuteChanged();
    partial void OnSelectedKindFilterChanged(ProcessKindFilterOption? value) => ApplyFilterAndSort();
    partial void OnSelectedSortChanged(ProcessSortOption? value) => ApplyFilterAndSort();
    partial void OnSearchTextChanged(string value) => ApplyFilterAndSort();

    private void NotifyProcessStateChanged()
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(ProcessesStatusText));
        OnPropertyChanged(nameof(EmptyStateHeader));
        OnPropertyChanged(nameof(EmptyStateDescription));
        OnPropertyChanged(nameof(ProcessesListVisibility));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(WillPromptForElevation));
    }
}
