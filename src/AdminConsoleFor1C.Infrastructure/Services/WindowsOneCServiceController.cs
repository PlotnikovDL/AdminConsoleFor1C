using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class WindowsOneCServiceController : IOneCServiceController
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceChangeConfigAccess = 0x0002;
    private const uint ServiceDeleteAccess = 0x00010000;
    private const uint ServiceNoChange = 0xFFFFFFFF;

    private readonly IOneCServiceInventory serviceInventory;
    private readonly IOneCProcessInventory processInventory;
    private readonly Action<string, CancellationToken> startAction;
    private readonly Action<string, CancellationToken> stopAction;
    private readonly TimeSpan commandTimeout;
    private readonly TimeSpan pollInterval;

    public WindowsOneCServiceController()
        : this(new WindowsOneCServiceInventory(), new WindowsOneCProcessInventory(), StartService, StopService, CommandTimeout, PollInterval)
    {
    }

    internal WindowsOneCServiceController(
        IOneCServiceInventory serviceInventory,
        IOneCProcessInventory processInventory,
        Action<string, CancellationToken>? startAction = null,
        Action<string, CancellationToken>? stopAction = null,
        TimeSpan? commandTimeout = null,
        TimeSpan? pollInterval = null)
    {
        this.serviceInventory = serviceInventory;
        this.processInventory = processInventory;
        this.startAction = startAction ?? StartService;
        this.stopAction = stopAction ?? StopService;
        this.commandTimeout = commandTimeout ?? CommandTimeout;
        this.pollInterval = pollInterval ?? PollInterval;
    }

    public async Task RegisterAsync(OneCServiceRegistrationRequest request, string? password = null, CancellationToken cancellationToken = default)
    {
        // Re-read in the elevated process: the UI snapshot may already be stale.
        var services = await serviceInventory.GetServicesAsync(cancellationToken);
        var errors = request.Validate(services);
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors));
        if (request.RequiresPassword && string.IsNullOrEmpty(password))
            throw new ArgumentException("Укажите пароль учетной записи Windows.");

        await Task.Run(() => RegisterService(request, password, cancellationToken), cancellationToken);
    }

    public async Task UpdateAsync(OneCServiceUpdateRequest request, string? password = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (services, current) = await EnsureOneCServiceAsync(request.OriginalServiceName, cancellationToken);
        if (current.Kind is not (OneCServiceKind.ServerAgent or OneCServiceKind.AdministrationServer))
            throw new InvalidOperationException("Редактирование поддерживается только для служб агента сервера и RAS.");
        if (!string.Equals(current.RawCommandLine, request.ExpectedCommandLine, StringComparison.Ordinal))
            throw new InvalidOperationException("Параметры службы изменились. Откройте окно редактирования заново.");

        var errors = request.Validate(services);
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors));
        if (request.Configuration.ServiceKind != current.Kind)
            throw new InvalidOperationException("Нельзя изменить тип существующей службы. Зарегистрируйте новую службу.");
        if (request.ChangeAccount && request.Configuration.RequiresPassword && string.IsNullOrEmpty(password))
            throw new ArgumentException("Укажите пароль учетной записи Windows.");

        await Task.Run(() => UpdateService(request, current, password, cancellationToken), cancellationToken);
    }

    public Task TerminateProcessAsync(uint processId, string expectedProcessName, long? expectedStartTimeUtcTicks, CancellationToken cancellationToken = default)
    {
        if (processId == 0 || processId > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(processId), "Некорректный идентификатор процесса.");
        if (!OneCProcessInfo.IsKnownOneCProcessName(expectedProcessName))
            throw new InvalidOperationException($"Завершение разрешено только для распознанных процессов 1С. Процесс «{expectedProcessName}» отклонен.");

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Process process;
            try
            {
                process = Process.GetProcessById((int)processId);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException($"Процесс PID {processId} уже завершён.");
            }

            using (process)
            {
                var expectedStem = Path.GetFileNameWithoutExtension(expectedProcessName.Trim());
                string actualName;
                try { actualName = process.ProcessName; }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                { throw new InvalidOperationException($"Процесс PID {processId} уже завершён или недоступен.", ex); }

                if (!string.Equals(actualName, expectedStem, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"PID {processId} теперь принадлежит другому процессу («{actualName}»). Завершение отменено.");

                if (expectedStartTimeUtcTicks is { } expectedTicks)
                {
                    DateTime actualStartUtc;
                    try { actualStartUtc = process.StartTime.ToUniversalTime(); }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                    { throw new InvalidOperationException($"Не удалось проверить время запуска процесса PID {processId}. {ex.Message}", ex); }

                    if (Math.Abs(actualStartUtc.Ticks - expectedTicks) > TimeSpan.FromSeconds(2).Ticks)
                        throw new InvalidOperationException($"PID {processId} был переиспользован другим экземпляром процесса. Обновите список.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                process.Kill(entireProcessTree: false);
                process.WaitForExit(5000);
            }
        }, cancellationToken);
    }

    private static void RegisterService(OneCServiceRegistrationRequest request, string? password, CancellationToken cancellationToken)
    {
        var isRas = request.ServiceKind == OneCServiceKind.AdministrationServer;
        if (!File.Exists(request.ExecutablePath))
            throw new FileNotFoundException(isRas ? "Файл ras.exe не найден." : "Файл ragent.exe не найден.", request.ExecutablePath);

        if (!isRas)
        {
            if (File.Exists(request.DataDirectory))
                throw new InvalidOperationException("Указанный путь каталога данных указывает на файл.");
            if (Directory.Exists(request.DataDirectory) && !request.AllowExistingDataDirectory)
                throw new InvalidOperationException("Каталог данных уже существует. Укажите новый каталог для новой службы.");
        }

        var occupiedPort = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .FirstOrDefault(endpoint => request.UsesPort(endpoint.Port));
        if (occupiedPort is not null)
            throw new InvalidOperationException($"TCP-порт {occupiedPort.Port} уже занят. Измените порты новой службы.");

        cancellationToken.ThrowIfCancellationRequested();
        var needsLogon = request.Account is OneCServiceAccount.WindowsUser or OneCServiceAccount.GroupManagedServiceAccount;
        using var logon = needsLogon
            ? WindowsServiceLogon.Prepare(request.UserName!, request.RequiresPassword ? password : null, request.IsGroupManagedServiceAccount)
            : null;
        const uint scManagerCreateService = 0x0002;
        const uint serviceQueryStatus = 0x0004;
        const uint serviceWin32OwnProcess = 0x0010;
        const uint serviceErrorNormal = 0x0001;
        var manager = NativeMethods.OpenSCManager(null, null, scManagerCreateService);
        if (manager == IntPtr.Zero)
            throw CreateLastWin32Exception();

        var createdDirectory = false;
        var registered = false;
        try
        {
            if (!isRas)
            {
                createdDirectory = EnsureDataDirectoryWithAccess(
                    request.DataDirectory,
                    request.AllowExistingDataDirectory,
                    ResolveAccountSid(request.Account, logon));
            }

            var service = NativeMethods.CreateService(manager, request.ServiceName, request.DisplayName,
                serviceQueryStatus, serviceWin32OwnProcess, (uint)request.EffectiveStartMode,
                serviceErrorNormal, request.BuildCommandLine(), null, IntPtr.Zero, null,
                logon?.AccountName ?? request.ServiceStartName,
                request.RequiresPassword ? password : null);
            if (service == IntPtr.Zero)
                throw CreateLastWin32Exception();
            registered = true;
            logon?.Complete();
            NativeMethods.CloseServiceHandle(service);
        }
        finally
        {
            NativeMethods.CloseServiceHandle(manager);
            if (createdDirectory && !registered)
            {
                // Non-recursive cleanup; preserve anything that appeared in the meantime.
                try { Directory.Delete(request.DataDirectory, recursive: false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static void UpdateService(OneCServiceUpdateRequest request, OneCServiceInfo current, string? password, CancellationToken cancellationToken)
    {
        var config = request.Configuration;
        var isRas = config.ServiceKind == OneCServiceKind.AdministrationServer;
        if (!File.Exists(config.ExecutablePath))
            throw new FileNotFoundException(isRas ? "Файл ras.exe не найден." : "Файл ragent.exe не найден.", config.ExecutablePath);

        if (!isRas && File.Exists(config.DataDirectory))
            throw new InvalidOperationException("Указанный путь каталога данных указывает на файл.");

        var keepingSameDirectory = !isRas && !string.IsNullOrWhiteSpace(current.DataDirectory)
            && string.Equals(Path.GetFullPath(current.DataDirectory).TrimEnd('\\'), Path.GetFullPath(config.DataDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        if (!isRas && !keepingSameDirectory && Directory.Exists(config.DataDirectory) && !config.AllowExistingDataDirectory)
            throw new InvalidOperationException("Новый каталог данных уже существует. Подтвердите его использование или выберите другой каталог.");

        var isRunning = string.Equals(current.State, "Running", StringComparison.OrdinalIgnoreCase);
        var currentPorts = CollectConfiguredPorts(current);
        var occupiedPort = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .FirstOrDefault(endpoint => config.UsesPort(endpoint.Port) && !(isRunning && currentPorts.Contains(endpoint.Port)));
        if (occupiedPort is not null)
            throw new InvalidOperationException($"TCP-порт {occupiedPort.Port} уже занят другим процессом.");

        cancellationToken.ThrowIfCancellationRequested();
        var needsLogon = request.ChangeAccount && config.Account is OneCServiceAccount.WindowsUser or OneCServiceAccount.GroupManagedServiceAccount;
        using var logon = needsLogon
            ? WindowsServiceLogon.Prepare(config.UserName!, config.RequiresPassword ? password : null, config.IsGroupManagedServiceAccount)
            : null;

        var manager = NativeMethods.OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero)
            throw CreateLastWin32Exception();

        var createdDirectory = false;
        var updated = false;
        try
        {
            if (!isRas)
            {
                SecurityIdentifier? sid = request.ChangeAccount
                    ? ResolveAccountSid(config.Account, logon)
                    : TryResolveAccountName(current.Account);
                if (!Directory.Exists(config.DataDirectory) || (sid is not null && (!keepingSameDirectory || request.ChangeAccount)))
                {
                    createdDirectory = EnsureDataDirectoryWithAccess(
                        config.DataDirectory,
                        allowExisting: keepingSameDirectory || config.AllowExistingDataDirectory,
                        sid);
                }
            }

            var service = NativeMethods.OpenService(manager, request.OriginalServiceName, ServiceChangeConfigAccess);
            if (service == IntPtr.Zero)
                throw CreateLastWin32Exception();

            try
            {
                string? startName = null;
                string? servicePassword = null;
                if (request.ChangeAccount)
                {
                    startName = logon?.AccountName ?? config.ServiceStartName ?? "LocalSystem";
                    servicePassword = ResolveChangeServiceConfigPassword(config, password);
                }

                if (!NativeMethods.ChangeServiceConfig(
                    service,
                    ServiceNoChange,
                    (uint)config.EffectiveStartMode,
                    ServiceNoChange,
                    config.BuildCommandLine(),
                    null,
                    IntPtr.Zero,
                    null,
                    startName,
                    servicePassword,
                    request.DisplayName))
                {
                    throw CreateLastWin32Exception();
                }

                updated = true;
                logon?.Complete();
            }
            finally
            {
                NativeMethods.CloseServiceHandle(service);
            }
        }
        finally
        {
            NativeMethods.CloseServiceHandle(manager);
            if (createdDirectory && !updated)
            {
                try { Directory.Delete(config.DataDirectory, recursive: false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static bool EnsureDataDirectoryWithAccess(string dataDirectory, bool allowExisting, SecurityIdentifier? accountSid)
    {
        var directory = new DirectoryInfo(dataDirectory);
        var created = false;
        if (!directory.Exists)
        {
            Directory.CreateDirectory(directory.Parent!.FullName);
            if (!NativeMethods.CreateDirectory(directory.FullName, IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                const int errorAlreadyExists = 183;
                if (!(allowExisting && error == errorAlreadyExists && Directory.Exists(directory.FullName)))
                    throw new Win32Exception(error);
            }
            else
            {
                created = true;
            }
            directory.Refresh();
        }
        else if (!allowExisting)
        {
            throw new InvalidOperationException("Каталог данных уже существует. Укажите новый каталог для новой службы.");
        }

        if (accountSid is not null)
        {
            var security = directory.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                accountSid,
                FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            directory.SetAccessControl(security);
        }

        return created;
    }

    private static SecurityIdentifier ResolveAccountSid(OneCServiceAccount account, WindowsServiceLogon? logon)
        => logon?.Sid ?? new SecurityIdentifier(account switch
        {
            OneCServiceAccount.NetworkService => WellKnownSidType.NetworkServiceSid,
            OneCServiceAccount.LocalService => WellKnownSidType.LocalServiceSid,
            _ => WellKnownSidType.LocalSystemSid
        }, null);

    private static SecurityIdentifier? TryResolveAccountName(string? accountName)
    {
        if (string.IsNullOrWhiteSpace(accountName)) return null;
        if (accountName.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase))
            return new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        try
        {
            var normalized = accountName.StartsWith(@".\", StringComparison.Ordinal)
                ? Environment.MachineName + accountName[1..]
                : accountName;
            return (SecurityIdentifier)new NTAccount(normalized).Translate(typeof(SecurityIdentifier));
        }
        catch (IdentityNotMappedException) { return null; }
        catch (SystemException) { return null; }
    }

    // Per Win32 ChangeServiceConfigW: gMSA/managed accounts require NULL; built-in accounts (LocalSystem/LocalService/NetworkService) expect empty string.
    internal static string? ResolveChangeServiceConfigPassword(OneCServiceRegistrationRequest config, string? password)
        => config.RequiresPassword
            ? password
            : config.IsGroupManagedServiceAccount ? null : string.Empty;

    internal static HashSet<int> CollectConfiguredPorts(OneCServiceInfo service)
    {
        var ports = new HashSet<int>();
        var isAgent = service.Kind == OneCServiceKind.ServerAgent;
        if (service.EffectiveAgentPort is { } agent) ports.Add(agent);
        if ((service.RegPort ?? (isAgent ? 1541 : (int?)null)) is { } reg) ports.Add(reg);
        if ((service.AdministrationServerPort ?? (service.Kind == OneCServiceKind.AdministrationServer ? 1545 : (int?)null)) is { } ras) ports.Add(ras);
        if ((service.DebugServerPort ?? (service.Kind == OneCServiceKind.DebugServer ? 1550 : (int?)null)) is { } debug) ports.Add(debug);
        foreach (var range in (service.PortRange ?? (isAgent ? "1560:1591" : string.Empty)).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = range.Split(':');
            if (int.TryParse(bounds[0], out var start) && int.TryParse(bounds[^1], out var end)
                && start is >= 1 and <= 65535 && end is >= 1 and <= 65535 && end - start <= 10000)
            {
                for (var p = start; p <= end; p++) ports.Add(p);
            }
        }
        return ports;
    }

    public async Task StartAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        await EnsureOneCServiceAsync(serviceName, cancellationToken);
        await Task.Run(() => startAction(serviceName, cancellationToken), cancellationToken);
    }

    public async Task StopAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        await EnsureOneCServiceAsync(serviceName, cancellationToken);
        await Task.Run(() => stopAction(serviceName, cancellationToken), cancellationToken);
    }

    public async Task RestartAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        var (services, service) = await EnsureOneCServiceAsync(serviceName, cancellationToken);
        var relatedIds = await CollectRelatedProcessIdsAsync(services, service, cancellationToken);
        await Task.Run(() => stopAction(serviceName, cancellationToken), cancellationToken);
        await WaitForProcessesExitAsync(
            relatedIds,
            dataDirectory: null,
            remaining => $"Не завершились процессы службы {service.DisplayNameText}: PID {string.Join(", ", remaining)}",
            cancellationToken);
        await EnsureOneCServiceAsync(serviceName, cancellationToken);
        await Task.Run(() => startAction(serviceName, cancellationToken), cancellationToken);
    }

    public async Task DeleteAsync(OneCServiceDeletionRequest request, CancellationToken cancellationToken = default)
    {
        var services = await serviceInventory.GetServicesAsync(cancellationToken);
        var directory = request.ValidateAndGetDataDirectory(services);
        if (directory is not null)
            await Task.Run(() => ServiceDataDirectoryDeletion.ValidateTree(directory), cancellationToken);

        var targetService = services.Single(s => string.Equals(s.Name, request.ServiceName, StringComparison.OrdinalIgnoreCase));
        var relatedIds = await CollectRelatedProcessIdsAsync(services, targetService, cancellationToken);
        await Task.Run(() => stopAction(request.ServiceName, cancellationToken), cancellationToken);
        await WaitForProcessesExitAsync(
            relatedIds,
            directory,
            static _ => "Процессы службы ещё работают. Удаление службы и каталога отменено.",
            cancellationToken);
        // Check the confirmation again after waiting for the service to stop.
        services = await serviceInventory.GetServicesAsync(cancellationToken);
        request.ValidateAndGetDataDirectory(services);
        await Task.Run(() => DeleteServiceByName(request.ServiceName, cancellationToken), cancellationToken);
        try
        {
            await Task.Run(() => WaitForServiceDeletion(request.ServiceName, cancellationToken), cancellationToken);
            if (directory is not null)
            {
                var remaining = await serviceInventory.GetServicesAsync(cancellationToken);
                // Reuse the snapshot only for the deleted service; check all other services live.
                request.ValidateAndGetDataDirectory(remaining.Append(services.Single(s =>
                    string.Equals(s.Name, request.ServiceName, StringComparison.OrdinalIgnoreCase))).ToArray());
                await Task.Run(() => ServiceDataDirectoryDeletion.Delete(directory), cancellationToken);
            }
        }
        catch (Exception exception)
        {
            var message = directory is null
                ? "Служба помечена на удаление, но Windows ещё не подтвердила завершение операции."
                : $"Служба удалена или помечена на удаление, но очистка каталога «{directory}» не завершена.";
            throw new InvalidOperationException($"{message} {exception.Message}", exception);
        }
    }

    private async Task<(IReadOnlyList<OneCServiceInfo> Services, OneCServiceInfo Service)> EnsureOneCServiceAsync(
        string serviceName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            throw new ArgumentException("Не указано имя службы Windows.", nameof(serviceName));
        }

        var services = await serviceInventory.GetServicesAsync(cancellationToken);
        var service = services.SingleOrDefault(s => string.Equals(s.Name, serviceName, StringComparison.OrdinalIgnoreCase));
        if (service is null
            || service.Kind == OneCServiceKind.Unknown
            || string.IsNullOrWhiteSpace(service.ExecutablePath)
            || OneCServiceCommandLineParser.GetKind(service.Name, service.DisplayName, service.ExecutablePath) == OneCServiceKind.Unknown
            || (!string.IsNullOrWhiteSpace(service.RawCommandLine)
                && OneCServiceCommandLineParser.GetKind(
                    service.Name,
                    service.DisplayName,
                    OneCServiceCommandLineParser.Parse(service.RawCommandLine).ExecutablePath) == OneCServiceKind.Unknown))
        {
            throw new InvalidOperationException(
                $"Служба «{serviceName}» не найдена среди распознанных служб 1С. Управление сторонними и системными службами Windows запрещено.");
        }

        return (services, service);
    }

    private async Task<HashSet<uint>> CollectRelatedProcessIdsAsync(
        IReadOnlyList<OneCServiceInfo> services,
        OneCServiceInfo service,
        CancellationToken cancellationToken)
    {
        var processes = await processInventory.GetProcessesAsync(cancellationToken);
        var relatedIds = new HashSet<uint>();
        if (service.ProcessId is > 0)
        {
            relatedIds.Add(service.ProcessId.Value);
        }

        foreach (var process in OneCServiceProcessCorrelator.Correlate(services, processes))
        {
            if (process.ProcessId > 0
                && string.Equals(process.RelatedServiceName, service.Name, StringComparison.OrdinalIgnoreCase))
            {
                relatedIds.Add(process.ProcessId);
            }
        }

        while (true)
        {
            var children = processes
                .Where(p => p.ParentProcessId is { } parent && relatedIds.Contains(parent))
                .Select(p => p.ProcessId)
                .Where(id => id > 0 && !relatedIds.Contains(id))
                .ToArray();
            if (children.Length == 0)
            {
                break;
            }

            relatedIds.UnionWith(children);
        }

        return relatedIds;
    }

    private async Task WaitForProcessesExitAsync(
        IReadOnlySet<uint> relatedIds,
        string? dataDirectory,
        Func<IReadOnlyList<uint>, string> buildTimeoutMessage,
        CancellationToken cancellationToken)
    {
        if (relatedIds.Count == 0 && string.IsNullOrWhiteSpace(dataDirectory))
        {
            return;
        }

        var deadline = DateTimeOffset.UtcNow.Add(commandTimeout);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var processes = await processInventory.GetProcessesAsync(cancellationToken);
            var remaining = processes
                .Where(p => relatedIds.Contains(p.ProcessId)
                    || (dataDirectory is not null
                        && !string.IsNullOrWhiteSpace(p.DataDirectory)
                        && (string.Equals(p.DataDirectory.TrimEnd('\\'), dataDirectory, StringComparison.OrdinalIgnoreCase)
                            || p.DataDirectory.StartsWith(dataDirectory + "\\", StringComparison.OrdinalIgnoreCase))))
                .Select(p => p.ProcessId)
                .Order()
                .ToArray();

            if (remaining.Length == 0)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new System.TimeoutException(buildTimeoutMessage(remaining));
            }

            await Task.Delay(pollInterval, cancellationToken);
        }
    }

    private static void WaitForServiceDeletion(string serviceName, CancellationToken cancellationToken)
    {
        var manager = NativeMethods.OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero) throw CreateLastWin32Exception();
        try
        {
            var deadline = DateTimeOffset.UtcNow.Add(CommandTimeout);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var service = NativeMethods.OpenService(manager, serviceName, 0x0004);
                if (service != IntPtr.Zero) NativeMethods.CloseServiceHandle(service);
                else
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == 1060) return; // ERROR_SERVICE_DOES_NOT_EXIST
                    if (error != 1072) throw new Win32Exception(error); // ERROR_SERVICE_MARKED_FOR_DELETE
                }
                if (DateTimeOffset.UtcNow >= deadline)
                    throw new System.TimeoutException("Windows ещё удерживает службу. Закройте её свойства в оснастках управления - каталог сохранён.");
                Thread.Sleep(PollInterval);
            }
        }
        finally { NativeMethods.CloseServiceHandle(manager); }
    }

    private static void StartService(string serviceName, CancellationToken cancellationToken)
    {
        using var service = OpenServiceController(serviceName);
        StartService(service, cancellationToken);
    }

    private static void StopService(string serviceName, CancellationToken cancellationToken)
    {
        using var service = OpenServiceController(serviceName);
        StopService(service, cancellationToken);
    }

    private static ServiceController OpenServiceController(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            throw new ArgumentException("Не указано имя службы Windows.", nameof(serviceName));
        }

        return new ServiceController(serviceName);
    }

    private static void DeleteServiceByName(string serviceName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            throw new ArgumentException("Не указано имя службы Windows.", nameof(serviceName));
        }

        using (var service = OpenServiceController(serviceName))
        {
            StopService(service, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var serviceControlManager = NativeMethods.OpenSCManager(
            lpMachineName: null,
            lpDatabaseName: null,
            dwDesiredAccess: ScManagerConnect);
        if (serviceControlManager == IntPtr.Zero)
        {
            throw CreateLastWin32Exception();
        }

        try
        {
            var service = NativeMethods.OpenService(
                hSCManager: serviceControlManager,
                lpServiceName: serviceName,
                dwDesiredAccess: ServiceDeleteAccess);
            if (service == IntPtr.Zero)
            {
                throw CreateLastWin32Exception();
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!NativeMethods.DeleteService(service))
                {
                    throw CreateLastWin32Exception();
                }
            }
            finally
            {
                NativeMethods.CloseServiceHandle(service);
            }
        }
        finally
        {
            NativeMethods.CloseServiceHandle(serviceControlManager);
        }
    }

    private static void StartService(ServiceController service, CancellationToken cancellationToken)
    {
        service.Refresh();

        if (service.Status == ServiceControllerStatus.Running)
        {
            return;
        }

        if (service.Status == ServiceControllerStatus.StartPending)
        {
            WaitForStatus(service, ServiceControllerStatus.Running, cancellationToken);
            return;
        }

        if (service.Status == ServiceControllerStatus.StopPending)
        {
            WaitForStatus(service, ServiceControllerStatus.Stopped, cancellationToken);
        }

        service.Start();
        WaitForStatus(service, ServiceControllerStatus.Running, cancellationToken);
    }

    private static void StopService(ServiceController service, CancellationToken cancellationToken)
    {
        service.Refresh();

        if (service.Status == ServiceControllerStatus.Stopped)
        {
            return;
        }

        if (service.Status == ServiceControllerStatus.StopPending)
        {
            WaitForStatus(service, ServiceControllerStatus.Stopped, cancellationToken);
            return;
        }

        if (!service.CanStop)
        {
            throw new InvalidOperationException("Служба не поддерживает остановку через диспетчер служб Windows.");
        }

        service.Stop();
        WaitForStatus(service, ServiceControllerStatus.Stopped, cancellationToken);
    }

    private static void WaitForStatus(
        ServiceController service,
        ServiceControllerStatus expectedStatus,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.Add(CommandTimeout);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            service.Refresh();

            if (service.Status == expectedStatus)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new System.TimeoutException($"Служба не перешла в состояние {expectedStatus} за {CommandTimeout.TotalSeconds:0} секунд.");
            }

            Thread.Sleep(PollInterval);
        }
    }

    private static Win32Exception CreateLastWin32Exception()
    {
        return new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateDirectory(string path, IntPtr securityAttributes);

        [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateService(
            IntPtr manager, string serviceName, string displayName, uint desiredAccess,
            uint serviceType, uint startType, uint errorControl, string binaryPath,
            string? loadOrderGroup, IntPtr tagId, string? dependencies, string? account, string? password);

        [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr OpenSCManager(
            string? lpMachineName,
            string? lpDatabaseName,
            uint dwDesiredAccess);

        [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr OpenService(
            IntPtr hSCManager,
            string lpServiceName,
            uint dwDesiredAccess);

        [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ChangeServiceConfig(
            IntPtr service, uint serviceType, uint startType, uint errorControl,
            string? binaryPath, string? loadOrderGroup, IntPtr tagId, string? dependencies,
            string? account, string? password, string? displayName);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteService(IntPtr hService);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseServiceHandle(IntPtr hSCObject);
    }
}
