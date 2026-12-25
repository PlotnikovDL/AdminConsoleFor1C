using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Diagnostics;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

public static class ElevatedWorkerCommandRunner
{
    public const string ModeArgument = "--elevated-worker";

    public static Task<int> RunAsync(string[] args)
        => RunAsync(args, controllerFactory: null);

    internal static async Task<int> RunAsync(string[] args, Func<IOneCServiceController>? controllerFactory)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Elevated worker поддерживается только в Windows.");
            return 1;
        }

        return await RunWindowsAsync(args, controllerFactory ?? CreateDefaultController);
    }

    [SupportedOSPlatform("windows")]
    private static IOneCServiceController CreateDefaultController() => new WindowsOneCServiceController();

    [SupportedOSPlatform("windows")]
    private static async Task<int> RunWindowsAsync(string[] args, Func<IOneCServiceController> controllerFactory)
    {
        if (args.Length >= 1 && string.Equals(args[0], "session", StringComparison.OrdinalIgnoreCase))
        {
            return await RunSessionModeAsync(args, controllerFactory);
        }

        ExtractResultEndpoint(args, out var resultPipe, out var parentProcessId);

        try
        {
            if (args.Length >= 2 && string.Equals(args[0], "process", StringComparison.OrdinalIgnoreCase))
            {
                var processCommand = ParseProcessCommand(args);
                resultPipe = processCommand.ResultPipe;
                parentProcessId = processCommand.ParentProcessId;

                using var processTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                var controller = controllerFactory();
                await controller.TerminateProcessAsync(
                    processCommand.ProcessId,
                    processCommand.ProcessName,
                    processCommand.StartTimeUtcTicks,
                    processTimeout.Token);
                var ok = await TryWriteResultAsync(resultPipe, parentProcessId, new ElevatedWorkerCommandResult(true, null));
                return ok ? 0 : 1;
            }

            if (args.Length >= 2 && string.Equals(args[0], "task", StringComparison.OrdinalIgnoreCase))
            {
                var taskCommand = ParseTaskCommand(args);
                resultPipe = taskCommand.ResultPipe;
                parentProcessId = taskCommand.ParentProcessId;

                using var taskTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                await ExecuteTaskCommandAsync(taskCommand, taskTimeout.Token);
                var ok = await TryWriteResultAsync(resultPipe, parentProcessId, new ElevatedWorkerCommandResult(true, null));
                return ok ? 0 : 1;
            }

            if (args.Length >= 2 && string.Equals(args[0], "eventlog", StringComparison.OrdinalIgnoreCase))
            {
                var eventLogCommand = ParseEventLogCommand(args);
                resultPipe = eventLogCommand.ResultPipe;
                parentProcessId = eventLogCommand.ParentProcessId;

                WindowsEventLogBackupNotifier.RegisterSourceDirect();
                var ok = await TryWriteResultAsync(resultPipe, parentProcessId, new ElevatedWorkerCommandResult(true, null));
                return ok ? 0 : 1;
            }

            var command = ParseCommand(args);
            resultPipe = command.ResultPipe;
            parentProcessId = command.ParentProcessId;

            using var operationTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await ExecuteCommandAsync(command, controllerFactory(), operationTimeout.Token);
            }
            catch (OperationCanceledException) when (operationTimeout.IsCancellationRequested)
            {
                throw new TimeoutException("Превышено время ожидания выполнения повышенного действия.");
            }
            var sent = await TryWriteResultAsync(resultPipe, parentProcessId, new ElevatedWorkerCommandResult(true, null));
            return sent ? 0 : 1;
        }
        catch (Exception exception)
        {
            var message = SecretRedactor.RedactCommandLineSecrets(BuildExceptionMessage(exception));
            var payloadMessage = TruncateForResultPipe(message);
            await TryWriteResultAsync(resultPipe, parentProcessId, new ElevatedWorkerCommandResult(false, payloadMessage));
            Console.Error.WriteLine(message);
            return 1;
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<int> RunSessionModeAsync(string[] args, Func<IOneCServiceController> controllerFactory)
    {
        string? pipeName = null;
        var parentPid = 0;
        for (var index = 1; index < args.Length; index++)
        {
            var name = args[index];
            if (index + 1 >= args.Length)
            {
                Console.Error.WriteLine($"Не указано значение параметра {name}.");
                return 1;
            }
            var value = args[++index];
            if (name == "--pipe") pipeName = value;
            else if (name == "--parent-pid" && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                parentPid = parsed;
            else
            {
                Console.Error.WriteLine($"Неизвестный параметр {name}.");
                return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(pipeName) || parentPid <= 0)
        {
            Console.Error.WriteLine("Не указаны параметры сессии повышенного действия.");
            return 1;
        }

        using var shutdownCts = new CancellationTokenSource();
        var watchTask = WatchParentProcessAsync(parentPid, shutdownCts);

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
            connectCts.CancelAfter(TimeSpan.FromSeconds(30));
            await using var pipe = await ElevatedWorkerSessionPipe.ConnectClientAsync(pipeName, parentPid, connectCts.Token);

            var controller = controllerFactory();
            while (!shutdownCts.IsCancellationRequested)
            {
                ElevatedWorkerSessionRequest? request;
                using (var idleCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token))
                {
                    idleCts.CancelAfter(ElevatedWorkerSessionPipe.DefaultIdleTimeout);
                    try
                    {
                        request = await ElevatedWorkerSessionPipe.ReadMessageAsync<ElevatedWorkerSessionRequest>(pipe, idleCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (IOException)
                    {
                        break;
                    }
                }

                if (request is null || string.Equals(request.Action, "shutdown", StringComparison.OrdinalIgnoreCase))
                    break;

                ElevatedWorkerCommandResult response;
                try
                {
                    using var opCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
                    opCts.CancelAfter(TimeSpan.FromMinutes(3));
                    await ExecuteSessionRequestAsync(controller, request, opCts.Token);
                    response = new ElevatedWorkerCommandResult(true, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !shutdownCts.IsCancellationRequested)
                {
                    var raw = BuildExceptionMessage(ex);
                    var redacted = SecretRedactor.Redact(SecretRedactor.RedactCommandLineSecrets(raw), request.Password);
                    response = new ElevatedWorkerCommandResult(false, TruncateForResultPipe(redacted));
                }
                finally
                {
                    request.Password = null;
                }

                try
                {
                    await ElevatedWorkerSessionPipe.WriteMessageAsync(pipe, response, shutdownCts.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    break;
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(SecretRedactor.RedactCommandLineSecrets(BuildExceptionMessage(ex)));
            return 1;
        }
        finally
        {
            shutdownCts.Cancel();
            await watchTask;
        }
    }

    private static async Task WatchParentProcessAsync(int parentPid, CancellationTokenSource shutdownCts)
    {
        try
        {
            using var parent = Process.GetProcessById(parentPid);
            await parent.WaitForExitAsync(shutdownCts.Token);
        }
        catch (Exception)
        {
        }
        finally
        {
            try { shutdownCts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task ExecuteSessionRequestAsync(
        IOneCServiceController controller,
        ElevatedWorkerSessionRequest request,
        CancellationToken cancellationToken)
    {
        switch (request.Action.ToLowerInvariant())
        {
            case "ping":
                return;
            case "start":
                await controller.StartAsync(request.ServiceName ?? string.Empty, cancellationToken);
                return;
            case "stop":
                await controller.StopAsync(request.ServiceName ?? string.Empty, cancellationToken);
                return;
            case "restart":
                await controller.RestartAsync(request.ServiceName ?? string.Empty, cancellationToken);
                return;
            case "register":
                if (request.Registration is null)
                    throw new InvalidOperationException("Не получены параметры регистрации службы.");
                await controller.RegisterAsync(request.Registration, request.Password, cancellationToken);
                return;
            case "update":
                if (request.Update is null)
                    throw new InvalidOperationException("Не получены параметры изменения службы.");
                await controller.UpdateAsync(request.Update, request.Password, cancellationToken);
                return;
            case "delete":
                if (request.Deletion is null)
                    throw new InvalidOperationException("Не получены параметры удаления службы.");
                await controller.DeleteAsync(request.Deletion, cancellationToken);
                return;
            case "terminate-process":
                await controller.TerminateProcessAsync(
                    request.ProcessId,
                    request.ExpectedProcessName ?? string.Empty,
                    request.ExpectedStartTimeUtcTicks,
                    cancellationToken);
                return;
            case "task-register":
                if (request.TaskRegistration is null)
                    throw new InvalidOperationException("Не получены параметры регистрации задачи Планировщика.");
                await new WindowsTaskSchedulerService().RegisterOrUpdateTaskAsync(
                    request.TaskRegistration,
                    request.Password,
                    cancellationToken);
                return;
            case "task-set-enabled":
                await new WindowsTaskSchedulerService().SetTaskEnabledAsync(
                    request.TaskName ?? string.Empty,
                    request.TaskEnabled,
                    cancellationToken);
                return;
            case "task-delete":
                await new WindowsTaskSchedulerService().DeleteTaskAsync(
                    request.TaskName ?? string.Empty,
                    cancellationToken);
                return;
            case "eventlog-register-source":
                WindowsEventLogBackupNotifier.RegisterSourceDirect();
                return;
            default:
                throw new InvalidOperationException($"Неизвестное действие сессии: {request.Action}.");
        }
    }

    private static void ExtractResultEndpoint(string[] args, out string? resultPipe, out int parentProcessId)
    {
        resultPipe = null;
        parentProcessId = 0;

        for (var index = 2; index + 1 < args.Length; index++)
        {
            var name = args[index];
            var value = args[index + 1];
            if (string.Equals(name, "--result-pipe", StringComparison.Ordinal))
            {
                resultPipe = value;
                index++;
            }
            else if (string.Equals(name, "--parent-pid", StringComparison.Ordinal))
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                    parentProcessId = parsed;
                index++;
            }
            else if (name is "--name" or "--registration-pipe" or "--deletion" or "--pid" or "--process-name" or "--start-ticks" or "--task-name")
            {
                index++;
            }
        }
    }

    private static ElevatedWorkerProcessCommand ParseProcessCommand(string[] args)
    {
        if (!string.Equals(args[1], "terminate", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Неизвестное действие с процессом.");

        uint pid = 0;
        string? processName = null;
        long? startTicks = null;
        string? resultPipe = null;
        var parentPid = 0;

        for (var index = 2; index < args.Length; index++)
        {
            var name = args[index];
            if (index + 1 >= args.Length)
                throw new InvalidOperationException($"Не указано значение параметра {name}.");
            var value = args[++index];
            switch (name)
            {
                case "--pid":
                    if (!uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid) || pid == 0 || pid > int.MaxValue)
                        throw new InvalidOperationException("Некорректный PID процесса.");
                    break;
                case "--process-name":
                    processName = value;
                    break;
                case "--start-ticks":
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTicks))
                        throw new InvalidOperationException("Некорректная метка времени запуска процесса.");
                    startTicks = parsedTicks;
                    break;
                case "--result-pipe":
                    resultPipe = value;
                    break;
                case "--parent-pid":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parentPid) || parentPid <= 0)
                        throw new InvalidOperationException("Некорректный идентификатор родительского процесса.");
                    break;
                default:
                    throw new InvalidOperationException($"Неизвестный параметр {name}.");
            }
        }

        if (pid == 0 || string.IsNullOrWhiteSpace(processName))
            throw new InvalidOperationException("Не указаны PID или имя процесса.");
        if (string.IsNullOrWhiteSpace(resultPipe) || parentPid <= 0)
            throw new InvalidOperationException("Не указан канал результата повышенного действия.");

        return new ElevatedWorkerProcessCommand(pid, processName, startTicks, resultPipe, parentPid);
    }

    private static ElevatedWorkerCommand ParseCommand(string[] args)
    {
        if (args.Length < 2
            || !string.Equals(args[0], "service", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Неизвестная команда повышенного действия.");
        }

        var action = args[1].ToLowerInvariant() switch
        {
            "start" => OneCServiceControlAction.Start,
            "stop" => OneCServiceControlAction.Stop,
            "restart" => OneCServiceControlAction.Restart,
            "delete" => OneCServiceControlAction.Delete,
            "register" => OneCServiceControlAction.Register,
            "update" => OneCServiceControlAction.Update,
            _ => throw new InvalidOperationException("Неизвестное действие со службой.")
        };

        string? serviceName = null;
        string? resultPipe = null;
        string? registration = null;
        string? deletion = null;
        var parentProcessId = 0;

        for (var index = 2; index < args.Length; index++)
        {
            var name = args[index];
            if (index + 1 >= args.Length)
                throw new InvalidOperationException($"Не указано значение параметра {name}.");

            var value = args[++index];
            switch (name)
            {
                case "--name":
                    serviceName = value;
                    break;
                case "--result-pipe":
                    resultPipe = value;
                    break;
                case "--registration-pipe":
                    registration = value;
                    break;
                case "--parent-pid":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parentProcessId)
                        || parentProcessId <= 0)
                        throw new InvalidOperationException("Некорректный идентификатор родительского процесса.");
                    break;
                case "--deletion":
                    deletion = value;
                    break;
                default:
                    throw new InvalidOperationException($"Неизвестный параметр {name}.");
            }
        }

        if (string.IsNullOrWhiteSpace(serviceName))
            throw new InvalidOperationException("Не указано имя службы Windows.");
        if (string.IsNullOrWhiteSpace(resultPipe))
            throw new InvalidOperationException("Не указан канал результата повышенного действия.");
        if (parentProcessId <= 0)
            throw new InvalidOperationException("Не указан идентификатор родительского процесса.");

        return new ElevatedWorkerCommand(action, serviceName, resultPipe, registration, parentProcessId, deletion);
    }

    [SupportedOSPlatform("windows")]
    private static async Task ExecuteCommandAsync(
        ElevatedWorkerCommand command,
        IOneCServiceController controller,
        CancellationToken cancellationToken)
    {
        switch (command.Action)
        {
            case OneCServiceControlAction.Register:
                if (string.IsNullOrWhiteSpace(command.Registration))
                    throw new InvalidOperationException("Не указан канал передачи параметров регистрации.");
                var payload = await ServiceRegistrationPipe.ReceiveAsync(command.Registration, command.ParentProcessId, cancellationToken);
                try
                {
                    if (payload.Request is null)
                        throw new InvalidOperationException("Не получены параметры регистрации.");
                    if (!string.Equals(payload.Request.ServiceName, command.ServiceName, StringComparison.Ordinal))
                        throw new InvalidOperationException("Имя службы не совпадает с параметрами регистрации.");
                    await controller.RegisterAsync(payload.Request, payload.Password, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException && !string.IsNullOrEmpty(payload.Password))
                {
                    var redacted = SecretRedactor.Redact(BuildExceptionMessage(exception), payload.Password);
                    throw new InvalidOperationException(redacted);
                }
                finally
                {
                    payload.Password = null;
                }
                break;
            case OneCServiceControlAction.Update:
                if (string.IsNullOrWhiteSpace(command.Registration))
                    throw new InvalidOperationException("Не указан канал передачи параметров изменения.");
                var updatePayload = await ServiceRegistrationPipe.ReceiveUpdateAsync(command.Registration, command.ParentProcessId, cancellationToken);
                try
                {
                    if (!string.Equals(updatePayload.Request.OriginalServiceName, command.ServiceName, StringComparison.Ordinal))
                        throw new InvalidOperationException("Имя службы не совпадает с параметрами изменения.");
                    await controller.UpdateAsync(updatePayload.Request, updatePayload.Password, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException && !string.IsNullOrEmpty(updatePayload.Password))
                {
                    var redacted = SecretRedactor.Redact(BuildExceptionMessage(exception), updatePayload.Password);
                    throw new InvalidOperationException(redacted);
                }
                finally
                {
                    updatePayload.Password = null;
                }
                break;
            case OneCServiceControlAction.Start:
                await controller.StartAsync(command.ServiceName, cancellationToken);
                break;
            case OneCServiceControlAction.Stop:
                await controller.StopAsync(command.ServiceName, cancellationToken);
                break;
            case OneCServiceControlAction.Restart:
                await controller.RestartAsync(command.ServiceName, cancellationToken);
                break;
            case OneCServiceControlAction.Delete:
                var deletion = JsonSerializer.Deserialize<OneCServiceDeletionRequest>(Convert.FromBase64String(
                    command.Deletion ?? throw new InvalidOperationException("Не получены параметры удаления.")))
                    ?? throw new InvalidOperationException("Не получены параметры удаления.");
                if (deletion.ServiceName != command.ServiceName)
                    throw new InvalidOperationException("Имя службы не совпадает с подтверждением удаления.");
                await controller.DeleteAsync(deletion, cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command.Action, null);
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<bool> TryWriteResultAsync(string? resultPipe, int parentProcessId, ElevatedWorkerCommandResult result)
    {
        if (string.IsNullOrWhiteSpace(resultPipe) || parentProcessId <= 0)
            return false;

        try
        {
            await ElevatedWorkerResultPipe.SendAsync(resultPipe, parentProcessId, result);
            return true;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Не удалось передать результат повышенного действия: {BuildExceptionMessage(exception)}");
            return false;
        }
    }

    private static string TruncateForResultPipe(string message)
    {
        if (string.IsNullOrEmpty(message))
            return message;

        var candidate = new ElevatedWorkerCommandResult(false, message);
        if (JsonSerializer.SerializeToUtf8Bytes(candidate).Length <= ElevatedWorkerResultPipe.MaximumPayloadLength)
            return message;

        const string suffix = "...";
        var low = 0;
        var high = message.Length;
        while (low < high)
        {
            var mid = low + (high - low + 1) / 2;
            var length = mid;
            if (length > 0 && length < message.Length && char.IsHighSurrogate(message[length - 1]))
                length--;

            var probe = message[..length] + suffix;
            if (JsonSerializer.SerializeToUtf8Bytes(new ElevatedWorkerCommandResult(false, probe)).Length
                <= ElevatedWorkerResultPipe.MaximumPayloadLength)
                low = mid;
            else
                high = mid - 1;
        }

        if (low > 0 && low < message.Length && char.IsHighSurrogate(message[low - 1]))
            low--;

        return message[..low] + suffix;
    }

    private static string BuildExceptionMessage(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message)
                && !messages.Contains(current.Message, StringComparer.Ordinal))
            {
                messages.Add(current.Message);
            }
        }

        return string.Join(" ", messages);
    }

    private sealed record ElevatedWorkerCommand(
        OneCServiceControlAction Action,
        string ServiceName,
        string ResultPipe,
        string? Registration,
        int ParentProcessId,
        string? Deletion);

    private sealed record ElevatedWorkerProcessCommand(
        uint ProcessId,
        string ProcessName,
        long? StartTimeUtcTicks,
        string ResultPipe,
        int ParentProcessId);

    private sealed record ElevatedWorkerTaskCommand(
        string Action,
        string? TaskName,
        string? RegistrationPipe,
        string ResultPipe,
        int ParentProcessId);

    private sealed record ElevatedWorkerEventLogCommand(
        string ResultPipe,
        int ParentProcessId);

    private static ElevatedWorkerTaskCommand ParseTaskCommand(string[] args)
    {
        var action = args[1].ToLowerInvariant();
        if (action is not ("register" or "enable" or "disable" or "delete"))
            throw new InvalidOperationException("Неизвестное действие с задачей Планировщика Windows.");

        string? taskName = null;
        string? registrationPipe = null;
        string? resultPipe = null;
        var parentPid = 0;

        for (var index = 2; index < args.Length; index++)
        {
            var name = args[index];
            if (index + 1 >= args.Length)
                throw new InvalidOperationException($"Не указано значение параметра {name}.");
            var value = args[++index];
            switch (name)
            {
                case "--task-name":
                    taskName = value;
                    break;
                case "--registration-pipe":
                    registrationPipe = value;
                    break;
                case "--result-pipe":
                    resultPipe = value;
                    break;
                case "--parent-pid":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parentPid) || parentPid <= 0)
                        throw new InvalidOperationException("Некорректный идентификатор родительского процесса.");
                    break;
                default:
                    throw new InvalidOperationException($"Неизвестный параметр {name}.");
            }
        }

        if (string.IsNullOrWhiteSpace(resultPipe) || parentPid <= 0)
            throw new InvalidOperationException("Не указан канал результата повышенного действия.");
        if (action == "register" && string.IsNullOrWhiteSpace(registrationPipe))
            throw new InvalidOperationException("Не указан канал передачи параметров задачи Планировщика.");
        if (action != "register" && string.IsNullOrWhiteSpace(taskName))
            throw new InvalidOperationException("Не указано имя задачи Планировщика Windows.");

        return new ElevatedWorkerTaskCommand(action, taskName, registrationPipe, resultPipe, parentPid);
    }

    private static ElevatedWorkerEventLogCommand ParseEventLogCommand(string[] args)
    {
        if (!string.Equals(args[1], "register-source", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Неизвестное действие с Журналом событий Windows.");

        string? resultPipe = null;
        var parentPid = 0;
        for (var index = 2; index < args.Length; index++)
        {
            var name = args[index];
            if (index + 1 >= args.Length)
                throw new InvalidOperationException($"Не указано значение параметра {name}.");
            var value = args[++index];
            switch (name)
            {
                case "--result-pipe":
                    resultPipe = value;
                    break;
                case "--parent-pid":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parentPid) || parentPid <= 0)
                        throw new InvalidOperationException("Некорректный идентификатор родительского процесса.");
                    break;
                default:
                    throw new InvalidOperationException($"Неизвестный параметр {name}.");
            }
        }

        if (string.IsNullOrWhiteSpace(resultPipe) || parentPid <= 0)
            throw new InvalidOperationException("Не указан канал результата повышенного действия.");

        return new ElevatedWorkerEventLogCommand(resultPipe, parentPid);
    }

    [SupportedOSPlatform("windows")]
    private static async Task ExecuteTaskCommandAsync(ElevatedWorkerTaskCommand command, CancellationToken cancellationToken)
    {
        var scheduler = new WindowsTaskSchedulerService();
        switch (command.Action)
        {
            case "register":
                var payload = await ServiceRegistrationPipe.ReceiveTaskRegistrationAsync(
                    command.RegistrationPipe!,
                    command.ParentProcessId,
                    cancellationToken);
                try
                {
                    await scheduler.RegisterOrUpdateTaskAsync(payload.Request, payload.Password, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !string.IsNullOrEmpty(payload.Password))
                {
                    var redacted = SecretRedactor.Redact(BuildExceptionMessage(ex), payload.Password);
                    throw new InvalidOperationException(redacted);
                }
                finally
                {
                    payload.Password = null;
                }
                break;

            case "enable":
                await scheduler.SetTaskEnabledAsync(command.TaskName!, enabled: true, cancellationToken);
                break;

            case "disable":
                await scheduler.SetTaskEnabledAsync(command.TaskName!, enabled: false, cancellationToken);
                break;

            case "delete":
                await scheduler.DeleteTaskAsync(command.TaskName!, cancellationToken);
                break;
        }
    }
}
