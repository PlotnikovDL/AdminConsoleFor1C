using System.Collections.ObjectModel;
using System.Diagnostics;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Collections;
using AdminConsoleFor1C.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class AgentsPageViewModel : ObservableObject
{
    private static readonly TimeSpan RelatedProcessExitTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan RelatedProcessExitPollInterval = TimeSpan.FromMilliseconds(500);

    private readonly IOneCServiceInventory serviceInventory;
    private readonly IOneCProcessInventory processInventory;
    private readonly IOneCServiceCandidateInventory serviceCandidateInventory;
    private readonly IOneCServiceController serviceController;
    private readonly AgentComponentPresentationBuilder componentBuilder;
    private readonly IWindowsUserAccountInventory userAccountInventory;
    private readonly IOneCAdministrationToolInventory toolInventory;
    private readonly ServerConnectionRegistry connectionRegistry;
    private readonly AppNavigationService navigationService;
    private readonly IElevatedSessionController elevatedSession;
    private IReadOnlyList<OneCServiceInfo> knownServices = [];
    private IReadOnlyList<string> knownRasPaths = [];

    public AgentsPageViewModel(
        IOneCServiceInventory serviceInventory,
        IOneCProcessInventory processInventory,
        IOneCServiceCandidateInventory serviceCandidateInventory,
        IOneCServiceController serviceController,
        AgentComponentPresentationBuilder componentBuilder,
        IWindowsUserAccountInventory userAccountInventory,
        IOneCAdministrationToolInventory toolInventory,
        ServerConnectionRegistry connectionRegistry,
        AppNavigationService navigationService,
        IElevatedSessionController elevatedSession)
    {
        this.serviceInventory = serviceInventory;
        this.processInventory = processInventory;
        this.serviceCandidateInventory = serviceCandidateInventory;
        this.serviceController = serviceController;
        this.componentBuilder = componentBuilder;
        this.userAccountInventory = userAccountInventory;
        this.toolInventory = toolInventory;
        this.connectionRegistry = connectionRegistry;
        this.navigationService = navigationService;
        this.elevatedSession = elevatedSession;
    }

    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(RefreshProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(ServiceCandidatesListVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(ServiceCandidatesListVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [ObservableProperty]
    public partial bool HasLoaded { get; set; }

    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [ObservableProperty]
    public partial int ServiceCount { get; set; }

    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [ObservableProperty]
    public partial int RunningServiceCount { get; set; }

    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [ObservableProperty]
    public partial int ProcessCount { get; set; }

    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(ServiceCandidatesListVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [ObservableProperty]
    public partial int ServiceCandidateCount { get; set; }

    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [ObservableProperty]
    public partial DateTimeOffset? LastRefreshedAt { get; set; }

    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ErrorInfoBarVisibility))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(ServiceCandidatesListVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyStateVisibility))]
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    [NotifyPropertyChangedFor(nameof(HasServiceOperationMessage))]
    [NotifyPropertyChangedFor(nameof(ServiceOperationInfoBarVisibility))]
    [ObservableProperty]
    public partial string? ServiceOperationMessage { get; set; }

    [ObservableProperty]
    public partial string ServiceOperationTitle { get; set; } = "Управление службой";

    [ObservableProperty]
    public partial InfoBarSeverity ServiceOperationSeverity { get; set; } = InfoBarSeverity.Informational;

    [NotifyPropertyChangedFor(nameof(IsServiceActionRunning))]
    [ObservableProperty]
    public partial string? ActiveServiceComponentId { get; set; }

    public ObservableCollection<AgentComponentItemViewModel> Components { get; } = [];

    public ObservableCollection<AgentServiceCandidateItemViewModel> ServiceCandidates { get; } = [];

    [NotifyPropertyChangedFor(nameof(PageTitle))]
    [NotifyPropertyChangedFor(nameof(ComponentPageTitle))]
    [NotifyPropertyChangedFor(nameof(ComponentStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderBreadcrumbs))]
    [NotifyPropertyChangedFor(nameof(HeaderCurrentTitle))]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(OverviewVisibility))]
    [NotifyPropertyChangedFor(nameof(ComponentDetailsVisibility))]
    [NotifyPropertyChangedFor(nameof(BreadcrumbVisibility))]
    [ObservableProperty]
    public partial AgentComponentItemViewModel? SelectedComponent { get; set; }

    private AgentsPageRoute currentRoute = AgentsPageRoute.Overview;
    private bool isChangingRoute;

    public string PageTitle => SelectedComponent?.Title ?? "Службы";

    public string OverviewPageTitle => "Службы";

    public string OverviewStatusText => GetOverviewStatusText();

    public string ComponentPageTitle => SelectedComponent?.Title ?? "Служба";

    public string ComponentStatusText => SelectedComponent is null
        ? string.Empty
        : $"{SelectedComponent.StatusText}, {SelectedComponent.ProcessSummaryText}";

    public IReadOnlyList<AgentsBreadcrumbItem> HeaderBreadcrumbs => currentRoute switch
    {
        AgentsPageRoute.ComponentDetails =>
        [
            new(OverviewPageTitle, AgentsPageRoute.Overview),
            new(ComponentPageTitle, AgentsPageRoute.ComponentDetails)
        ],
        _ => []
    };

    public string HeaderCurrentTitle => currentRoute switch
    {
        AgentsPageRoute.ComponentDetails => ComponentPageTitle,
        _ => OverviewPageTitle
    };

    public string HeaderSubtitle => currentRoute switch
    {
        AgentsPageRoute.ComponentDetails => ComponentStatusText,
        _ => OverviewStatusText
    };

    public Visibility HeaderOverviewTitleVisibility => currentRoute == AgentsPageRoute.Overview
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string EmptyStateDescription =>
        "На этом компьютере не обнаружены службы Windows и установки сервера 1С без службы. Проверьте установку сервера или обновите список.";

    public string StatusText
    {
        get
        {
            if (IsRefreshing)
            {
                return HasLoaded ? BuildOverviewStatusText() : "Обновление списка служб";
            }

            if (HasError)
            {
                return "Не удалось обновить сведения о службах";
            }

            if (!HasLoaded)
            {
                return "Сведения о службах еще не загружены";
            }

            if (SelectedComponent is { } component)
            {
                return $"{component.StatusText}, {component.ProcessSummaryText}";
            }

            return Components.Count == 0 && ServiceCandidateCount == 0
                ? "Нет данных о службах"
                : BuildOverviewStatusText();
        }
    }

    public string ComponentsStatusText => IsRefreshing ? "Обновление" : "Службы 1С не найдены";

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool HasServiceOperationMessage => !string.IsNullOrWhiteSpace(ServiceOperationMessage);

    public bool IsServiceActionRunning => !string.IsNullOrWhiteSpace(ActiveServiceComponentId);

    public bool CanRegisterService => HasLoaded && !HasError && !IsRefreshing && !IsServiceActionRunning;

    public bool CanRunQuickActions => !IsRefreshing && !IsServiceActionRunning;

    public bool IsProcessElevated => elevatedSession.IsProcessElevated;

    public bool IsElevatedSessionActive => elevatedSession.IsSessionActive;

    public bool WillPromptForElevation => elevatedSession.WillPromptForElevation;

    public Visibility ElevationToggleVisibility => IsProcessElevated ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ElevatedBadgeVisibility => IsProcessElevated ? Visibility.Visible : Visibility.Collapsed;

    public string ElevationToggleLabel => IsElevatedSessionActive ? "Завершить сессию UAC" : "Режим администратора";

    public string ElevationToggleToolTip => IsElevatedSessionActive
        ? "Сессионный worker с правами администратора активен (повторные запросы UAC отключены). Нажмите, чтобы завершить сессию."
        : "Запустить один сессионный elevated worker (один запрос UAC на время работы, автозавершение через 15 минут простоя или при закрытии).";

    public void RefreshElevationState()
    {
        OnPropertyChanged(nameof(IsProcessElevated));
        OnPropertyChanged(nameof(IsElevatedSessionActive));
        OnPropertyChanged(nameof(WillPromptForElevation));
        OnPropertyChanged(nameof(ElevationToggleVisibility));
        OnPropertyChanged(nameof(ElevatedBadgeVisibility));
        OnPropertyChanged(nameof(ElevationToggleLabel));
        OnPropertyChanged(nameof(ElevationToggleToolTip));
    }

    public async Task ToggleElevatedSessionAsync()
    {
        if (IsProcessElevated || IsServiceActionRunning) return;
        ActiveServiceComponentId = "elevation-session";
        try
        {
            if (elevatedSession.IsSessionActive)
            {
                await elevatedSession.StopSessionAsync();
                ServiceOperationTitle = "Режим администратора";
                ServiceOperationSeverity = InfoBarSeverity.Informational;
                ServiceOperationMessage = "Сессионный elevated worker завершён. Следующие операции снова запросят UAC.";
            }
            else
            {
                await elevatedSession.StartSessionAsync();
                ServiceOperationTitle = "Режим администратора";
                ServiceOperationSeverity = InfoBarSeverity.Success;
                ServiceOperationMessage = "Сессия повышенных прав активна. Повторные запросы UAC не потребуются до закрытия приложения или 15 минут простоя.";
            }
        }
        catch (OperationCanceledException ex)
        {
            ServiceOperationTitle = "Режим администратора";
            ServiceOperationSeverity = InfoBarSeverity.Warning;
            ServiceOperationMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ServiceOperationTitle = "Режим администратора";
            ServiceOperationSeverity = InfoBarSeverity.Error;
            ServiceOperationMessage = ex.Message;
        }
        finally
        {
            ActiveServiceComponentId = null;
            RefreshElevationState();
        }
    }

    public bool CanEditSelectedService => CanRegisterService && SelectedComponent?.CanEditService == true && SelectedService is not null;

    public OneCServiceInfo? FindService(string? serviceName) => knownServices.FirstOrDefault(service =>
        string.Equals(service.Name, serviceName, StringComparison.OrdinalIgnoreCase));

    public Task ExecuteQuickServiceActionAsync(AgentComponentItemViewModel component, OneCServiceControlAction action)
        => ExecuteServiceActionAsync(component, action);

    public async Task OpenInfobasesAsync(AgentComponentItemViewModel component)
    {
        var serverId = await ResolveServerIdAsync(component);
        navigationService.NavigateToInfobases(serverId);
    }

    public async Task OpenSessionsAsync(AgentComponentItemViewModel component)
    {
        var serverId = await ResolveServerIdAsync(component);
        navigationService.NavigateToSessions(serverId);
    }

    private async Task<Guid?> ResolveServerIdAsync(AgentComponentItemViewModel component)
    {
        try
        {
            if (!connectionRegistry.IsLoaded)
                await connectionRegistry.LoadAsync();
            var match = connectionRegistry.Entries.FirstOrDefault(e =>
                !string.IsNullOrWhiteSpace(component.ServiceName)
                && string.Equals(e.LocalService?.Name, component.ServiceName, StringComparison.OrdinalIgnoreCase));
            match ??= connectionRegistry.Entries.FirstOrDefault(e =>
                component.PrimaryPort is { } port
                && e.Profile.RasMode == OneCRasConnectionMode.LocalManaged
                && ServerConnectionPresentation.IsLocalHost(e.Profile.Host, Environment.MachineName)
                && e.Profile.AgentPort == port);
            return match?.Profile.Id;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void OpenDirectory(string? path, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            ServiceOperationTitle = label;
            ServiceOperationSeverity = InfoBarSeverity.Warning;
            ServiceOperationMessage = string.IsNullOrWhiteSpace(path)
                ? $"Путь ({label}) не указан для этой службы."
                : $"Каталог не найден: {path}";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ServiceOperationTitle = label;
            ServiceOperationSeverity = InfoBarSeverity.Error;
            ServiceOperationMessage = $"Не удалось открыть каталог «{path}»: {ex.Message}";
        }
    }

    public bool CanDeleteSelectedService => CanRegisterService
        && SelectedComponent?.CanManageService == true
        && SelectedService is { Kind: not OneCServiceKind.Unknown };

    public OneCServiceInfo? SelectedService => knownServices.FirstOrDefault(service =>
        string.Equals(service.Name, SelectedComponent?.ServiceName, StringComparison.OrdinalIgnoreCase));

    public async Task DeleteServiceAsync(OneCServiceDeletionRequest request)
    {
        if (!CanDeleteSelectedService)
            throw new InvalidOperationException("Дождитесь завершения текущего действия со службой.");
        request.ValidateAndGetDataDirectory(knownServices);
        ActiveServiceComponentId = SelectedComponent!.Id;
        try
        {
            await serviceController.DeleteAsync(request);
            ServiceOperationTitle = "Служба удалена";
            ServiceOperationSeverity = InfoBarSeverity.Success;
            ServiceOperationMessage = request.DataDirectory is null
                ? $"{request.ServiceName}. Каталог данных сохранён."
                : $"{request.ServiceName}. Удалён каталог: {request.DataDirectory}";
        }
        catch (Exception exception)
        {
            ServiceOperationTitle = "Удаление службы";
            ServiceOperationSeverity = InfoBarSeverity.Error;
            ServiceOperationMessage = exception.Message;
            throw;
        }
        finally
        {
            await RefreshAsync();
            ActiveServiceComponentId = null;
        }
    }

    public ServiceRegistrationViewModel CreateRegistrationViewModel(string? executablePath = null, OneCServiceInfo? editingService = null)
    {
        var ragentPaths = ServiceCandidates.Select(candidate => candidate.ExecutablePathText)
            .Concat(knownServices.Where(service => service.Kind == OneCServiceKind.ServerAgent)
                .Select(service => service.ExecutablePath).OfType<string>());
        var rasPaths = knownRasPaths
            .Concat(knownServices.Where(service => service.Kind == OneCServiceKind.AdministrationServer)
                .Select(service => service.ExecutablePath).OfType<string>())
            .Concat(ragentPaths.Select(static p =>
            {
                var dir = Path.GetDirectoryName(p);
                return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, "ras.exe");
            }).Where(static p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).OfType<string>());
        return new ServiceRegistrationViewModel(
            knownServices,
            ragentPaths,
            rasPaths,
            executablePath,
            userAccountInventory,
            editingService,
            WillPromptForElevation);
    }

    public async Task UpdateServiceAsync(OneCServiceUpdateRequest request, string? password = null, bool isCurrentlyRunning = false)
    {
        if (!CanRegisterService)
            throw new InvalidOperationException("Дождитесь обновления списка и завершения текущего действия со службой.");

        ActiveServiceComponentId = request.OriginalServiceName;
        try
        {
            await serviceController.UpdateAsync(request, password);
            ServiceOperationTitle = "Служба обновлена";
            ServiceOperationSeverity = InfoBarSeverity.Success;
            ServiceOperationMessage = $"{request.DisplayName} ({request.OriginalServiceName})."
                + (isCurrentlyRunning ? " Перезапустите службу, чтобы новые параметры вступили в силу." : string.Empty);
            await RefreshAsync();
        }
        finally
        {
            ActiveServiceComponentId = null;
        }
    }

    public async Task RegisterServiceAsync(OneCServiceRegistrationRequest request, string? password = null)
    {
        if (!CanRegisterService)
            throw new InvalidOperationException("Дождитесь обновления списка и завершения текущего действия со службой.");

        ActiveServiceComponentId = request.ServiceName;
        try
        {
            await serviceController.RegisterAsync(request, password);
            ServiceOperationTitle = "Служба зарегистрирована";
            ServiceOperationSeverity = InfoBarSeverity.Success;
            ServiceOperationMessage = $"{request.DisplayName} ({request.ServiceName}). Для запуска откройте сведения о службе.";
            await RefreshAsync();
        }
        finally
        {
            ActiveServiceComponentId = null;
        }
    }

    public Visibility ErrorInfoBarVisibility => HasError
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility ServiceOperationInfoBarVisibility => HasServiceOperationMessage
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility RefreshProgressVisibility => IsRefreshing
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility ComponentsListVisibility => Components.Count > 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility ServiceCandidatesListVisibility => HasLoaded && !HasError && ServiceCandidates.Count > 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility EmptyStateVisibility => HasLoaded
        && !IsRefreshing
        && !HasError
        && Components.Count == 0
        && ServiceCandidates.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility OverviewVisibility => SelectedComponent is null
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility ComponentDetailsVisibility => SelectedComponent is not null
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility BreadcrumbVisibility => currentRoute == AgentsPageRoute.Overview
        ? Visibility.Collapsed
        : Visibility.Visible;

    public Visibility SelectedComponentServiceActionsVisibility => SelectedComponent?.CanManageService == true
        ? Visibility.Visible
        : Visibility.Collapsed;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        var selectedComponentId = SelectedComponent?.Id;

        try
        {
            ErrorText = null;

            var servicesTask = serviceInventory.GetServicesAsync();
            var processesTask = processInventory.GetProcessesAsync();

            await Task.WhenAll(servicesTask, processesTask);

            var services = await servicesTask;
            var processes = await processesTask;
            var candidates = await serviceCandidateInventory.GetServerAgentCandidatesAsync(services);
            try
            {
                var knownExePaths = services.Select(static s => s.ExecutablePath).OfType<string>().ToArray();
                var tools = await toolInventory.GetToolsAsync(knownExePaths);
                knownRasPaths = tools.Where(static t => t.Kind == OneCAdministrationToolKind.Ras)
                    .Select(static t => t.FilePath).ToArray();
            }
            catch (Exception)
            {
                knownRasPaths = [];
            }
            var components = componentBuilder.BuildComponents(services, processes);
            var candidateItems = componentBuilder.BuildServiceCandidateItems(candidates);
            knownServices = services;

            ObservableCollectionReconciler.SyncByKey(
                Components,
                components,
                static c => c.Id,
                static (a, b) => a.HasSamePresentation(b),
                StringComparer.OrdinalIgnoreCase);

            ObservableCollectionReconciler.SyncByKey(
                ServiceCandidates,
                candidateItems,
                static c => c.ExecutablePathText,
                EqualityComparer<AgentServiceCandidateItemViewModel>.Default.Equals,
                StringComparer.OrdinalIgnoreCase);

            ServiceCount = services.Count;
            RunningServiceCount = services.Count(static service =>
                string.Equals(service.State, "Running", StringComparison.OrdinalIgnoreCase));
            ProcessCount = components.Sum(static component => component.Processes.Count);
            ServiceCandidateCount = candidates.Count;
            LastRefreshedAt = DateTimeOffset.Now;
            HasLoaded = true;
            RestoreSelectedComponent(selectedComponentId);
            NotifyComponentStateChanged();
        }
        catch (Exception exception)
        {
            ErrorText = exception.Message;
            HasLoaded = true;
            NotifyComponentStateChanged();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private bool CanRefresh() => !IsRefreshing;

    partial void OnIsRefreshingChanged(bool value)
    {
        RefreshCommand.NotifyCanExecuteChanged();
        NotifyServiceControlCommandsCanExecuteChanged();
    }

    partial void OnActiveServiceComponentIdChanged(string? value)
    {
        NotifyServiceControlCommandsCanExecuteChanged();
    }

    partial void OnSelectedComponentChanged(AgentComponentItemViewModel? value)
    {
        NotifyServiceControlCommandsCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedComponentServiceActionsVisibility));
        NotifyHeaderStateChanged();
    }

    [RelayCommand]
    private void OpenComponentDetails(AgentComponentItemViewModel component)
    {
        ChangeRoute(() =>
        {
            currentRoute = AgentsPageRoute.ComponentDetails;
            SelectedComponent = component;
        });
    }

    public bool TrySelectServiceByName(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return false;
        var match = Components.FirstOrDefault(c =>
            !string.IsNullOrWhiteSpace(c.ServiceName)
            && string.Equals(c.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return false;
        OpenComponentDetails(match);
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanStartSelectedService))]
    private Task StartSelectedServiceAsync()
    {
        return ExecuteSelectedServiceActionAsync(OneCServiceControlAction.Start);
    }

    [RelayCommand(CanExecute = nameof(CanStopSelectedService))]
    private Task StopSelectedServiceAsync()
    {
        return ExecuteSelectedServiceActionAsync(OneCServiceControlAction.Stop);
    }

    [RelayCommand(CanExecute = nameof(CanRestartSelectedService))]
    private Task RestartSelectedServiceAsync()
    {
        return ExecuteSelectedServiceActionAsync(OneCServiceControlAction.Restart);
    }

    public bool TryNavigateToBreadcrumb(AgentsBreadcrumbItem item, out AgentsPageRoute route)
    {
        route = item.Route;

        if (route == currentRoute)
        {
            return false;
        }

        if (route == AgentsPageRoute.Overview)
        {
            ChangeRoute(() =>
            {
                currentRoute = AgentsPageRoute.Overview;
                SelectedComponent = null;
            });

            return true;
        }

        if (route == AgentsPageRoute.ComponentDetails && SelectedComponent is not null)
        {
            ChangeRoute(() =>
            {
                currentRoute = AgentsPageRoute.ComponentDetails;
            });

            return true;
        }

        return false;
    }

    private void ChangeRoute(Action change)
    {
        isChangingRoute = true;

        try
        {
            change();
        }
        finally
        {
            isChangingRoute = false;
            NotifyHeaderStateChanged();
        }
    }

    private bool CanStartSelectedService()
    {
        return CanRunServiceAction() && SelectedComponent?.CanStartService == true;
    }

    private bool CanStopSelectedService()
    {
        return CanRunServiceAction() && SelectedComponent?.CanStopService == true;
    }

    private bool CanRestartSelectedService()
    {
        return CanRunServiceAction() && SelectedComponent?.CanRestartService == true;
    }

    private Task ExecuteSelectedServiceActionAsync(OneCServiceControlAction action)
    {
        return SelectedComponent is null
            ? Task.CompletedTask
            : ExecuteServiceActionAsync(SelectedComponent, action);
    }

    private bool CanRunServiceAction()
    {
        return !IsRefreshing && !IsServiceActionRunning;
    }

    private async Task ExecuteServiceActionAsync(
        AgentComponentItemViewModel component,
        OneCServiceControlAction action)
    {
        if (!component.CanManageService || string.IsNullOrWhiteSpace(component.ServiceName))
        {
            return;
        }

        ActiveServiceComponentId = component.Id;
        ServiceOperationTitle = GetServiceActionTitle(action);
        ServiceOperationSeverity = InfoBarSeverity.Informational;
        ServiceOperationMessage = $"{GetServiceActionProgressText(action)}: {component.ServiceDisplayName} ({component.ServiceName})";

        try
        {
            var relatedProcessIds = component.Processes
                .Select(static process => process.ProcessId)
                .Where(static processId => processId != 0)
                .ToHashSet();

            await ExecuteServiceControllerActionAsync(action, component, relatedProcessIds);

            ServiceOperationSeverity = InfoBarSeverity.Success;
            ServiceOperationMessage = $"{GetServiceActionSuccessText(action)}: {component.ServiceDisplayName} ({component.ServiceName})";

            await RefreshAsync();
        }
        catch (OperationCanceledException exception)
        {
            ServiceOperationSeverity = InfoBarSeverity.Warning;
            ServiceOperationMessage = exception.Message;
        }
        catch (Exception exception)
        {
            ServiceOperationSeverity = InfoBarSeverity.Error;
            ServiceOperationMessage = exception.Message;
        }
        finally
        {
            ActiveServiceComponentId = null;
        }
    }

    private async Task ExecuteServiceControllerActionAsync(
        OneCServiceControlAction action,
        AgentComponentItemViewModel component,
        IReadOnlySet<uint> relatedProcessIds)
    {
        var serviceName = component.ServiceName;
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            return;
        }

        switch (action)
        {
            case OneCServiceControlAction.Start:
                await serviceController.StartAsync(serviceName);
                break;

            case OneCServiceControlAction.Stop:
                await serviceController.StopAsync(serviceName);
                await WaitForRelatedProcessesExitAsync(component, relatedProcessIds);
                break;

            case OneCServiceControlAction.Restart:
                await serviceController.RestartAsync(serviceName);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    private async Task WaitForRelatedProcessesExitAsync(
        AgentComponentItemViewModel component,
        IReadOnlySet<uint> relatedProcessIds)
    {
        if (relatedProcessIds.Count == 0)
        {
            return;
        }

        var deadline = DateTimeOffset.UtcNow.Add(RelatedProcessExitTimeout);
        ServiceOperationMessage =
            $"Ожидается завершение процессов службы Windows: {FormatProcessIds(relatedProcessIds)}";

        while (true)
        {
            var processes = await processInventory.GetProcessesAsync();
            var remainingProcessIds = processes
                .Select(static process => process.ProcessId)
                .Where(relatedProcessIds.Contains)
                .Order()
                .ToArray();

            if (remainingProcessIds.Length == 0)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"Не завершились процессы службы {component.ServiceDisplayName}: {FormatProcessIds(remainingProcessIds)}");
            }

            ServiceOperationMessage =
                $"Ожидается завершение процессов службы Windows: {FormatProcessIds(remainingProcessIds)}";

            await Task.Delay(RelatedProcessExitPollInterval);
        }
    }

    private void RestoreSelectedComponent(string? componentId)
    {
        if (componentId is null)
        {
            SelectedComponent = null;
            return;
        }

        var component = FindComponent(componentId);
        SelectedComponent = component;
    }

    private AgentComponentItemViewModel? FindComponent(string componentId)
    {
        return Components.FirstOrDefault(candidate => string.Equals(
            candidate.Id,
            componentId,
            StringComparison.Ordinal));
    }

    private string GetOverviewStatusText()
    {
        if (IsRefreshing)
        {
            return HasLoaded ? BuildOverviewStatusText() : "Обновление списка служб";
        }

        if (HasError)
        {
            return "Не удалось обновить сведения о службах";
        }

        if (!HasLoaded)
        {
            return "Сведения о службах еще не загружены";
        }

        return Components.Count == 0 && ServiceCandidateCount == 0
            ? "Нет данных о службах"
            : BuildOverviewStatusText();
    }

    private string BuildOverviewStatusText()
    {
        var statusParts = new List<string>();
        if (ServiceCount > 0)
        {
            statusParts.Add(AgentComponentTextFormatter.FormatRunningServiceSummary(ServiceCount, RunningServiceCount));
            statusParts.Add(AgentComponentTextFormatter.FormatLinkedProcessCount(ProcessCount));
        }
        if (ServiceCount == 0 && ServiceCandidateCount > 0)
        {
            statusParts.Add(AgentComponentTextFormatter.FormatServerAgentCandidateCount(ServiceCandidateCount));
        }

        var statusText = statusParts.Count == 0
            ? "Нет данных о службах"
            : string.Join(", ", statusParts);

        return LastRefreshedAt is null
            ? statusText
            : $"{statusText}. Обновлено: {LastRefreshedAt.Value:HH:mm}";
    }

    private void NotifyServiceControlCommandsCanExecuteChanged()
    {
        OnPropertyChanged(nameof(CanRegisterService));
        OnPropertyChanged(nameof(CanRunQuickActions));
        OnPropertyChanged(nameof(CanEditSelectedService));
        OnPropertyChanged(nameof(CanDeleteSelectedService));
        StartSelectedServiceCommand.NotifyCanExecuteChanged();
        StopSelectedServiceCommand.NotifyCanExecuteChanged();
        RestartSelectedServiceCommand.NotifyCanExecuteChanged();
    }

    private void NotifyComponentStateChanged()
    {
        OnPropertyChanged(nameof(CanRegisterService));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(OverviewStatusText));
        OnPropertyChanged(nameof(ComponentsListVisibility));
        OnPropertyChanged(nameof(ServiceCandidatesListVisibility));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(ComponentsStatusText));
        NotifyHeaderStateChanged();
    }

    private void NotifyHeaderStateChanged()
    {
        if (isChangingRoute)
        {
            return;
        }

        OnPropertyChanged(nameof(HeaderBreadcrumbs));
        OnPropertyChanged(nameof(HeaderCurrentTitle));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(HeaderOverviewTitleVisibility));
        OnPropertyChanged(nameof(BreadcrumbVisibility));
    }

    private static string FormatProcessIds(IEnumerable<uint> processIds)
    {
        return "PID " + string.Join(", ", processIds.Order());
    }

    private static string GetServiceActionTitle(OneCServiceControlAction action)
    {
        return action switch
        {
            OneCServiceControlAction.Start => "Запуск службы",
            OneCServiceControlAction.Stop => "Остановка службы",
            OneCServiceControlAction.Restart => "Перезапуск службы",
            _ => "Управление службой"
        };
    }

    private static string GetServiceActionProgressText(OneCServiceControlAction action)
    {
        return action switch
        {
            OneCServiceControlAction.Start => "Запускается служба Windows",
            OneCServiceControlAction.Stop => "Останавливается служба Windows",
            OneCServiceControlAction.Restart => "Перезапускается служба Windows",
            _ => "Выполняется действие со службой Windows"
        };
    }

    private static string GetServiceActionSuccessText(OneCServiceControlAction action)
    {
        return action switch
        {
            OneCServiceControlAction.Start => "Служба Windows запущена",
            OneCServiceControlAction.Stop => "Служба Windows остановлена",
            OneCServiceControlAction.Restart => "Служба Windows перезапущена",
            _ => "Действие со службой Windows выполнено"
        };
    }
}

public enum AgentsPageRoute
{
    Overview,
    ComponentDetails
}

public sealed record AgentsBreadcrumbItem(string Title, AgentsPageRoute Route)
{
    public override string ToString() => Title;
}
