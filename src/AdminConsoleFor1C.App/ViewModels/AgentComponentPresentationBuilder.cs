using System.Collections.ObjectModel;
using AdminConsoleFor1C.Core.Services;
using FluentIcons.Common;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed class AgentComponentPresentationBuilder
{
    public IReadOnlyList<AgentComponentItemViewModel> BuildComponents(
        IReadOnlyList<OneCServiceInfo> services,
        IReadOnlyList<OneCProcessInfo> processes)
    {
        var components = new List<AgentComponentItemViewModel>();
        var correlatedProcesses = OneCServiceProcessCorrelator.Correlate(services, processes);

        foreach (var service in services)
        {
            var relatedProcesses = correlatedProcesses
                .Where(process => string.Equals(process.RelatedServiceName, service.Name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(static process => process.Kind)
                .ThenBy(static process => process.ProcessId)
                .ToList();

            components.Add(BuildComponent(service, relatedProcesses));
        }

        return components
            .OrderBy(static component => component.SortOrder)
            .ThenBy(static component => OneCServiceOrdering.GetPortPriority(component.ServiceKind, component.PrimaryPort))
            .ThenBy(static component => component.PrimaryPort ?? int.MaxValue)
            .ThenBy(static component => component.Version, OneCPlatformVersionComparer.Instance)
            .ThenBy(static component => component.ServiceDisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static component => component.ServiceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<OneCProcessItemViewModel> BuildProcessItems(
        IReadOnlyList<OneCProcessInfo> processes,
        bool serviceCorrelationAvailable = true)
    {
        return processes
            .OrderBy(static process => process.Kind)
            .ThenBy(static process => process.ProcessId)
            .Select(process => BuildProcessItem(process, serviceCorrelationAvailable))
            .ToList();
    }

    public IReadOnlyList<AgentServiceCandidateItemViewModel> BuildServiceCandidateItems(
        IReadOnlyList<OneCServerAgentServiceCandidate> candidates)
    {
        return candidates
            .Select(BuildServiceCandidateItem)
            .ToList();
    }

    private static AgentServiceCandidateItemViewModel BuildServiceCandidateItem(
        OneCServerAgentServiceCandidate candidate)
    {
        var versionText = candidate.VersionText == "-"
            ? "Версия: -"
            : $"Версия: {candidate.VersionText}";

        return new AgentServiceCandidateItemViewModel
        {
            Title = "ragent.exe",
            SummaryDescription = candidate.ExecutablePathText,
            ExecutablePathText = candidate.ExecutablePathText,
            StatusSummaryText = "Не зарегистрирован",
            StatusKind = AgentStatusKind.Information,
            TechnicalSummaryText = versionText,
            Icon = Icon.AppFolder
        };
    }

    private static AgentComponentItemViewModel BuildComponent(
        OneCServiceInfo service,
        IReadOnlyList<OneCProcessInfo> processes)
    {
        var processItems = processes
            .Select(process => BuildProcessItem(process))
            .ToList();

        var primaryPortSummaryText = GetPrimaryServicePortSummaryText(service);
        var versionSummaryText = GetVersionSummaryText(service.VersionText);
        var startModeSummaryText = $"Запуск: {service.StartModeDisplayName}";
        var (primaryDetails, technicalDetails) = BuildServiceDetailGroups(service, processes);
        var allDetails = primaryDetails.Concat(technicalDetails).ToList();

        return new AgentComponentItemViewModel
        {
            Id = GetServiceComponentId(service),
            Title = GetServiceTitle(service),
            SummaryDescription = GetServiceDisplayNameSummaryText(service),
            StatusText = service.StateDisplayName,
            ProcessSummaryText = AgentComponentTextFormatter.FormatLinkedProcessCount(processes.Count),
            StatusSummaryText = service.StateDisplayName,
            StatusKind = GetServiceStatusKind(service),
            PrimaryPortSummaryText = primaryPortSummaryText,
            VersionSummaryText = versionSummaryText,
            StartModeSummaryText = startModeSummaryText,
            TechnicalSummaryText = $"{primaryPortSummaryText} {versionSummaryText}",
            SortOrder = service.Kind switch
            {
                OneCServiceKind.ServerAgent => 0,
                OneCServiceKind.AdministrationServer => 10,
                OneCServiceKind.DebugServer => 20,
                OneCServiceKind.RepositoryServer => 30,
                OneCServiceKind.StandaloneServer => 40,
                _ => 100
            },
            Icon = service.Kind switch
            {
                OneCServiceKind.ServerAgent => Icon.Server,
                OneCServiceKind.AdministrationServer => Icon.ServerPlay,
                OneCServiceKind.DebugServer => Icon.DeveloperBoardLightning,
                OneCServiceKind.RepositoryServer => Icon.Database,
                OneCServiceKind.StandaloneServer => Icon.ServerMultiple,
                _ => Icon.Server
            },
            Details = allDetails,
            PrimaryDetails = primaryDetails,
            TechnicalDetails = technicalDetails,
            Processes = processItems,
            ServiceName = service.Name,
            ServiceDisplayName = service.DisplayNameText,
            ServiceKind = service.Kind,
            PrimaryPort = service.PrimaryPort,
            Version = service.Version,
            DataDirectory = service.DataDirectory,
            BinDirectory = string.IsNullOrWhiteSpace(service.ExecutablePath) ? null : Path.GetDirectoryName(service.ExecutablePath),
            IsKnownOneCService = service.Kind != OneCServiceKind.Unknown,
            CanStartService = CanStart(service),
            CanStopService = CanStop(service),
            CanRestartService = CanRestart(service)
        };
    }

    private static AgentStatusKind GetServiceStatusKind(OneCServiceInfo service)
    {
        return service.State switch
        {
            "Running" => AgentStatusKind.Success,
            "Start Pending" or "Continue Pending" or "Pause Pending" or "Paused" or "Stop Pending" => AgentStatusKind.Attention,
            _ => AgentStatusKind.Neutral
        };
    }

    private static OneCProcessItemViewModel BuildProcessItem(OneCProcessInfo process, bool serviceCorrelationAvailable = true)
    {
        var nowUtc = process.SampledAtUtc ?? DateTimeOffset.UtcNow;
        var uptime = process.StartedAtUtc is { } started && nowUtc >= started
            ? nowUtc - started
            : TimeSpan.Zero;
        var uptimeText = process.StartedAtUtc is null ? "-" : FormatUptime(uptime);
        var memoryText = ServerSessionRow.FormatBytes(process.WorkingSetBytes);
        var cpuText = process.CpuUsagePercent is { } cpu ? $"{cpu:0.0}%" : "-";
        var primaryPort = process.Kind switch
        {
            OneCProcessKind.ServerAgent => process.EffectiveAgentPort,
            OneCProcessKind.ClusterManager => process.ClusterPort,
            OneCProcessKind.WorkerProcess => process.WorkerPort,
            OneCProcessKind.AdministrationServer => process.AdministrationServerPort,
            OneCProcessKind.DebugServer => process.DebugServerPort,
            OneCProcessKind.RepositoryServer => process.RepositoryPort,
            OneCProcessKind.StandaloneServer => process.StandalonePort,
            _ => process.ListeningPorts.Count > 0 ? process.ListeningPorts[0] : (int?)null
        };
        var subtitle = !string.IsNullOrWhiteSpace(process.RelatedServiceDisplayName)
            ? $"{process.Name} · {process.RelatedServiceDisplayName}"
            : process.Name;

        return new OneCProcessItemViewModel
        {
            ProcessId = process.ProcessId,
            ProcessName = process.Name,
            Kind = process.Kind,
            Title = process.KindDisplayName,
            Description = subtitle,
            ProcessIdText = $"PID {process.ProcessIdText}",
            RoleText = process.RoleText,
            RelatedServiceName = process.RelatedServiceName,
            RelatedServiceDisplayName = process.RelatedServiceDisplayName,
            PrimaryPort = primaryPort,
            WorkingSetBytes = process.WorkingSetBytes ?? -1,
            MemoryText = memoryText,
            CpuUsagePercent = process.CpuUsagePercent ?? -1,
            CpuText = cpuText,
            StartedAtUtc = process.StartedAtUtc,
            Uptime = uptime,
            UptimeText = uptimeText,
            SearchIndex = $"{process.Name} {process.KindDisplayName} {process.ProcessId} {process.RoleText} {process.RelatedServiceDisplayName} {process.RelatedServiceName} {process.Version} {process.Arguments}",
            Icon = GetProcessIcon(process.Kind),
            Details = new ObservableCollection<OneCProcessDetailItemViewModel>(BuildProcessDetails(process, serviceCorrelationAvailable, memoryText, cpuText, uptimeText))
        };
    }

    private static Icon GetProcessIcon(OneCProcessKind kind)
    {
        return kind switch
        {
            OneCProcessKind.ServerAgent => Icon.ServerPlay,
            OneCProcessKind.AdministrationServer => Icon.ServerPlay,
            OneCProcessKind.DebugServer => Icon.DeveloperBoardLightning,
            OneCProcessKind.ClusterManager => Icon.ServerMultiple,
            OneCProcessKind.WorkerProcess => Icon.Box,
            OneCProcessKind.RepositoryServer => Icon.Database,
            OneCProcessKind.StandaloneServer => Icon.ServerMultiple,
            _ => Icon.AppGeneric
        };
    }

    private static string GetServiceTitle(OneCServiceInfo service)
    {
        return service.Kind switch
        {
            OneCServiceKind.ServerAgent => $"Агент сервера 1С · {service.EffectiveAgentPort}",
            OneCServiceKind.AdministrationServer => service.AdministrationServerPort is { } rasPort
                ? $"Сервер администрирования · {rasPort}"
                : "Сервер администрирования",
            OneCServiceKind.DebugServer => service.DebugServerPort is { } debugPort
                ? $"Сервер отладки · {debugPort}"
                : "Сервер отладки",
            _ => service.KindDisplayName
        };
    }

    private static string GetPrimaryServicePortSummaryText(OneCServiceInfo service)
    {
        return service.Kind switch
        {
            OneCServiceKind.ServerAgent => $"Агент: {service.EffectiveAgentPort}",
            OneCServiceKind.AdministrationServer => service.AdministrationServerPort is null ? "RAS: -" : $"RAS: {service.AdministrationServerPort}",
            OneCServiceKind.DebugServer => service.DebugServerPort is null ? "Отладка HTTP: -" : $"Отладка HTTP: {service.DebugServerPort}",
            _ => service.PortsText == "-" ? "Порты: -" : service.PortsText.Replace(Environment.NewLine, ", ")
        };
    }

    private static string GetVersionSummaryText(string versionText)
    {
        return versionText == "-" ? "Версия: -" : $"Версия: {versionText}";
    }

    private static string GetServiceDisplayNameSummaryText(OneCServiceInfo service)
    {
        var displayName = service.DisplayNameText;
        if (displayName == "-")
            return string.IsNullOrWhiteSpace(service.Name) ? displayName : $"Служба: {service.Name}";
        if (!string.IsNullOrWhiteSpace(service.Name)
            && !string.Equals(displayName, service.Name, StringComparison.OrdinalIgnoreCase))
            return $"{displayName} · Диспетчер задач: {service.Name}";
        return displayName;
    }

    private static bool CanStart(OneCServiceInfo service)
    {
        return service.Kind != OneCServiceKind.Unknown
            && !string.IsNullOrWhiteSpace(service.Name)
            && string.Equals(service.State, "Stopped", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(service.StartMode, "Disabled", StringComparison.OrdinalIgnoreCase);
    }

    private static bool CanStop(OneCServiceInfo service)
    {
        return service.Kind != OneCServiceKind.Unknown
            && !string.IsNullOrWhiteSpace(service.Name)
            && string.Equals(service.State, "Running", StringComparison.OrdinalIgnoreCase);
    }

    private static bool CanRestart(OneCServiceInfo service)
    {
        return CanStop(service);
    }

    private static string GetServiceComponentId(OneCServiceInfo service)
    {
        if (!string.IsNullOrWhiteSpace(service.Name))
        {
            return $"service:{service.Name}";
        }

        return $"service:{service.Kind}:{service.DisplayNameText}";
    }

    private static (IReadOnlyList<AgentComponentDetailItemViewModel> Primary, IReadOnlyList<AgentComponentDetailItemViewModel> Technical) BuildServiceDetailGroups(
        OneCServiceInfo service,
        IReadOnlyList<OneCProcessInfo> processes)
    {
        var primary = new List<AgentComponentDetailItemViewModel>();
        var technical = new List<AgentComponentDetailItemViewModel>();

        AddComponentDetail(primary, "Службы Windows", "Отображаемое имя службы", service.DisplayNameText, Icon.Server, includeEmpty: true);
        AddComponentDetail(primary, "Версия", "Версия платформы 1С", service.VersionText, Icon.AppGeneric);
        AddServicePortDetails(primary, service);
        AddComponentDetail(primary, "Тип запуска", "Тип запуска службы Windows", service.StartModeDisplayName, Icon.ArrowClockwise);

        if (processes.Count > 0)
        {
            AddComponentDetail(
                primary,
                "Связанные процессы",
                "Подробности доступны в разделе Процессы",
                AgentComponentTextFormatter.FormatLinkedProcessCount(processes.Count),
                Icon.AppsListDetail);
        }

        AddComponentDetail(technical, "Диспетчер задач", "Системное имя службы", service.Name, Icon.TaskListSquare, includeEmpty: true);
        AddComponentDetail(technical, "PID службы", "Идентификатор процесса службы", service.ProcessIdText, Icon.NumberSymbol);
        AddComponentDetail(technical, "Запуск от имени", "Пользователь службы", service.AccountText, Icon.Person);
        AddComponentDetail(technical, "Каталог данных", "Рабочий каталог сервера", service.DataDirectoryText, Icon.Folder);
        AddComponentDetail(technical, "Исполняемый файл", "Путь к файлу службы", service.ExecutablePathText, Icon.AppFolder);
        AddComponentDetail(technical, "Аргументы", "Параметры запуска", service.ArgumentsText, Icon.Code);

        return (primary, technical);
    }

    private static IReadOnlyList<OneCProcessDetailItemViewModel> BuildProcessDetails(
        OneCProcessInfo process,
        bool serviceCorrelationAvailable,
        string memoryText,
        string cpuText,
        string uptimeText)
    {
        var details = new List<OneCProcessDetailItemViewModel>();

        AddProcessDetail(details, "Процесс", "Имя исполняемого файла", process.Name, Icon.AppGeneric, includeEmpty: true);
        AddProcessDetail(details, "PID", "Идентификатор процесса", process.ProcessIdText, Icon.NumberSymbol, includeEmpty: true);
        AddProcessDetail(details, "Родитель", "PID родительского процесса", process.ParentProcessIdText, Icon.ArrowFlowUpRightRectangleMultiple);
        AddProcessDetail(details, "Роль", "Назначение процесса 1С", process.RoleText, Icon.TaskListSquare);
        AddProcessDetail(details, "Память (RAM)", "Рабочий набор процесса", memoryText, Icon.Ram);
        AddProcessDetail(details, "CPU", "Загрузка процессора между замерами", cpuText, Icon.Gauge);
        AddProcessDetail(details, "Время работы", "С момента запуска процесса", uptimeText, Icon.Clock);
        if (process.StartedAtUtc is { } startedUtc)
            AddProcessDetail(details, "Запущен", "Локальное время запуска", startedUtc.ToLocalTime().ToString("G"), Icon.CalendarClock);
        AddProcessDetail(details, "Службы Windows", "Отображаемое имя службы",
            serviceCorrelationAvailable ? process.RelatedServiceDisplayName ?? "Не сопоставлен со службой" : "Сведения о службах недоступны", Icon.Server);
        AddProcessDetail(details, "Диспетчер задач", "Системное имя службы", process.RelatedServiceName ?? "-", Icon.TaskListSquare);
        AddProcessDetail(details, "Владелец", "Пользователь процесса", process.OwnerText, Icon.Person);
        AddProcessDetail(details, "Версия", "Версия платформы 1С", process.VersionText, Icon.AppGeneric);
        AddProcessPortDetails(details, process);
        if (process.ListeningPorts.Count > 1)
            AddProcessDetail(details, "Все TCP-порты", "IPv4 и IPv6 в состоянии LISTEN", string.Join(", ", process.ListeningPorts), Icon.SerialPort);
        AddProcessDetail(details, "Каталог данных", "Рабочий каталог процесса", ToDisplayText(process.DataDirectory), Icon.Folder);
        AddProcessDetail(details, "Исполняемый файл", "Путь к файлу процесса", process.ExecutablePathText, Icon.AppFolder);
        AddProcessDetail(details, "Аргументы", "Параметры запуска", process.ArgumentsText, Icon.Code);

        return details;
    }

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalSeconds < 60) return $"{(int)uptime.TotalSeconds} с";
        if (uptime.TotalHours < 1) return $"{uptime.Minutes} м {uptime.Seconds:D2} с";
        if (uptime.TotalDays < 1) return $"{(int)uptime.TotalHours} ч {uptime.Minutes:D2} м";
        return $"{(int)uptime.TotalDays} д {uptime.Hours:D2} ч {uptime.Minutes:D2} м";
    }

    private static void AddServicePortDetails(
        List<AgentComponentDetailItemViewModel> details,
        OneCServiceInfo service)
    {
        AddComponentDetail(details, "Агент", "Порт агента кластера", service.AgentPortText, Icon.SerialPort);
        AddComponentDetail(details, "Кластер", "Порт главного менеджера кластера", service.RegPortText, Icon.ServerMultiple);
        AddComponentDetail(details, "RAS", "Порт сервера администрирования", service.AdministrationServerPortText, Icon.ServerPlay);
        AddComponentDetail(details, "Целевой агент", "Адрес агента кластера для RAS", ToDisplayText(service.TargetAgentAddress), Icon.ServerLink);
        AddComponentDetail(details, "Отладка HTTP", "Порт сервера отладки", service.DebugServerPortText, Icon.DeveloperBoardLightning);
        AddComponentDetail(details, "Рабочие процессы", "Диапазон портов рабочих процессов", service.PortRangeText, Icon.Box);
    }

    private static void AddProcessPortDetails(
        List<OneCProcessDetailItemViewModel> details,
        OneCProcessInfo process)
    {
        AddProcessDetail(details, "Агент", "Порт агента кластера", process.EffectiveAgentPort?.ToString() ?? "-", Icon.SerialPort);
        AddProcessDetail(details, "Кластер", "Порт главного менеджера кластера", process.ClusterPort?.ToString() ?? "-", Icon.ServerMultiple);
        AddProcessDetail(details, "Рабочий", "Порт рабочего процесса", process.WorkerPort?.ToString() ?? "-", Icon.Box);
        AddProcessDetail(details, "RAS", "Порт сервера администрирования", process.AdministrationServerPort?.ToString() ?? "-", Icon.ServerPlay);
        AddProcessDetail(details, "Отладка HTTP", "Порт сервера отладки", process.DebugServerPort?.ToString() ?? "-", Icon.DeveloperBoardLightning);
        AddProcessDetail(details, "Хранилище", "Порт сервера хранилища", process.RepositoryPort?.ToString() ?? "-", Icon.Database);
        AddProcessDetail(details, "Автономный", "Порт автономного сервера", process.StandalonePort?.ToString() ?? "-", Icon.ServerMultiple);
        AddProcessDetail(details, "Рабочие процессы", "Диапазон портов рабочих процессов", ToDisplayText(process.PortRange), Icon.Box);
    }

    private static void AddComponentDetail(
        List<AgentComponentDetailItemViewModel> details,
        string title,
        string description,
        string value,
        Icon icon,
        bool includeEmpty = false)
    {
        if (!includeEmpty && (string.IsNullOrWhiteSpace(value) || value == "-"))
        {
            return;
        }

        details.Add(new AgentComponentDetailItemViewModel
        {
            Title = title,
            Description = description,
            Value = string.IsNullOrWhiteSpace(value) ? "-" : value,
            Icon = icon
        });
    }

    private static void AddProcessDetail(
        List<OneCProcessDetailItemViewModel> details,
        string title,
        string description,
        string value,
        Icon icon,
        bool includeEmpty = false)
    {
        if (!includeEmpty && (string.IsNullOrWhiteSpace(value) || value == "-"))
        {
            return;
        }

        details.Add(new OneCProcessDetailItemViewModel
        {
            Title = title,
            Description = description,
            Value = string.IsNullOrWhiteSpace(value) ? "-" : value,
            Icon = icon
        });
    }

    private static string ToDisplayText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "-" : value;
    }
}
