using System.Globalization;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Diagnostics;
using AdminConsoleFor1C.Core.Services;
using AdminConsoleFor1C.Infrastructure.Services;

return await RunAsync(args);

static async Task<int> RunAsync(string[] args)
{
    ExtractResultEndpoint(args, out var resultPipe, out var parentProcessId);

    try
    {
        var command = ParseCommand(args);
        resultPipe = command.ResultPipe;
        parentProcessId = command.ParentProcessId;

        using var operationTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            await ExecuteCommandAsync(command, operationTimeout.Token);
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

static void ExtractResultEndpoint(string[] args, out string? resultPipe, out int parentProcessId)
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
            {
                parentProcessId = parsed;
            }
            index++;
        }
        else if (name is "--name" or "--registration-pipe" or "--deletion")
        {
            index++;
        }
    }
}

static ElevatedWorkerCommand ParseCommand(string[] args)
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
        {
            throw new InvalidOperationException($"Не указано значение параметра {name}.");
        }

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
                {
                    throw new InvalidOperationException("Некорректный идентификатор родительского процесса.");
                }
                break;
            case "--deletion":
                deletion = value;
                break;
            default:
                throw new InvalidOperationException($"Неизвестный параметр {name}.");
        }
    }

    if (string.IsNullOrWhiteSpace(serviceName))
    {
        throw new InvalidOperationException("Не указано имя службы Windows.");
    }

    if (string.IsNullOrWhiteSpace(resultPipe))
    {
        throw new InvalidOperationException("Не указан канал результата повышенного действия.");
    }

    if (parentProcessId <= 0)
    {
        throw new InvalidOperationException("Не указан идентификатор родительского процесса.");
    }

    return new ElevatedWorkerCommand(action, serviceName, resultPipe, registration, parentProcessId, deletion);
}

static async Task ExecuteCommandAsync(ElevatedWorkerCommand command, CancellationToken cancellationToken)
{
    var controller = new WindowsOneCServiceController();
    switch (command.Action)
    {
        case OneCServiceControlAction.Register:
            if (string.IsNullOrWhiteSpace(command.Registration))
                throw new InvalidOperationException("Не указан канал передачи параметров регистрации.");
            var payload = await ServiceRegistrationPipe.ReceiveAsync(command.Registration, command.ParentProcessId, cancellationToken);
            try
            {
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

static async Task<bool> TryWriteResultAsync(string? resultPipe, int parentProcessId, ElevatedWorkerCommandResult result)
{
    if (string.IsNullOrWhiteSpace(resultPipe) || parentProcessId <= 0)
    {
        return false;
    }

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

static string TruncateForResultPipe(string message)
{
    if (string.IsNullOrEmpty(message))
    {
        return message;
    }

    var candidate = new ElevatedWorkerCommandResult(false, message);
    if (JsonSerializer.SerializeToUtf8Bytes(candidate).Length <= ElevatedWorkerResultPipe.MaximumPayloadLength)
    {
        return message;
    }

    const string suffix = "...";
    var low = 0;
    var high = message.Length;
    while (low < high)
    {
        var mid = low + (high - low + 1) / 2;
        var length = mid;
        if (length > 0 && length < message.Length && char.IsHighSurrogate(message[length - 1]))
        {
            length--;
        }

        var probe = message[..length] + suffix;
        if (JsonSerializer.SerializeToUtf8Bytes(new ElevatedWorkerCommandResult(false, probe)).Length
            <= ElevatedWorkerResultPipe.MaximumPayloadLength)
        {
            low = mid;
        }
        else
        {
            high = mid - 1;
        }
    }

    if (low > 0 && low < message.Length && char.IsHighSurrogate(message[low - 1]))
    {
        low--;
    }

    return message[..low] + suffix;
}

static string BuildExceptionMessage(Exception exception)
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

internal sealed record ElevatedWorkerCommand(
    OneCServiceControlAction Action,
    string ServiceName,
    string ResultPipe,
    string? Registration,
    int ParentProcessId,
    string? Deletion);
