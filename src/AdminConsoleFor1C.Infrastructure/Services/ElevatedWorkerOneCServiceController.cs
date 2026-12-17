using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class ElevatedWorkerOneCServiceController : IOneCServiceController
{
    private const int OperationCanceledByUserErrorCode = 1223;
    private static readonly TimeSpan DefaultRegistrationPipeTimeout = TimeSpan.FromSeconds(30);
    // Slightly exceeds the worker's 3-minute internal timeout so a TimeoutException result can be flushed over the pipe.
    private static readonly TimeSpan DefaultOperationTimeout = TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultExitTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultPostExitResultGrace = TimeSpan.FromSeconds(1);

    private readonly string workerPath;
    private readonly bool useElevation;
    private readonly TimeSpan registrationPipeTimeout;
    private readonly TimeSpan operationTimeout;
    private readonly TimeSpan exitTimeout;
    private readonly TimeSpan postExitResultGrace;
    private readonly IReadOnlyList<string>? extraLeadingArguments;

    public ElevatedWorkerOneCServiceController(string workerPath)
        : this(workerPath, useElevation: true)
    {
    }

    internal ElevatedWorkerOneCServiceController(
        string workerPath,
        bool useElevation,
        TimeSpan? registrationPipeTimeout = null,
        TimeSpan? operationTimeout = null,
        TimeSpan? exitTimeout = null,
        TimeSpan? postExitResultGrace = null,
        IReadOnlyList<string>? extraLeadingArguments = null)
    {
        this.workerPath = string.IsNullOrWhiteSpace(workerPath)
            ? throw new ArgumentException("Не указан путь к elevated worker.", nameof(workerPath))
            : workerPath;
        this.useElevation = useElevation;
        this.registrationPipeTimeout = registrationPipeTimeout ?? DefaultRegistrationPipeTimeout;
        this.operationTimeout = operationTimeout ?? DefaultOperationTimeout;
        this.exitTimeout = exitTimeout ?? DefaultExitTimeout;
        this.postExitResultGrace = postExitResultGrace ?? DefaultPostExitResultGrace;
        this.extraLeadingArguments = extraLeadingArguments;
    }

    public Task StartAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(OneCServiceControlAction.Start, serviceName, cancellationToken);
    }

    public Task RegisterAsync(OneCServiceRegistrationRequest request, string? password = null, CancellationToken cancellationToken = default)
    {
        var errors = request.Validate();
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors));
        if (request.Account == OneCServiceAccount.WindowsUser && string.IsNullOrEmpty(password))
            throw new ArgumentException("Укажите пароль учетной записи Windows.");

        return ExecuteAsync(OneCServiceControlAction.Register, request.ServiceName, cancellationToken, request,
            request.Account == OneCServiceAccount.WindowsUser ? password : null);
    }

    public Task StopAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(OneCServiceControlAction.Stop, serviceName, cancellationToken);
    }

    public Task RestartAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(OneCServiceControlAction.Restart, serviceName, cancellationToken);
    }

    public Task DeleteAsync(OneCServiceDeletionRequest request, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(OneCServiceControlAction.Delete, request.ServiceName, cancellationToken, deletion: request);
    }

    private async Task ExecuteAsync(
        OneCServiceControlAction action,
        string serviceName,
        CancellationToken cancellationToken,
        OneCServiceRegistrationRequest? registration = null,
        string? password = null,
        OneCServiceDeletionRequest? deletion = null)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            throw new ArgumentException("Не указано имя службы Windows.", nameof(serviceName));
        }

        if (!File.Exists(workerPath))
        {
            throw new FileNotFoundException("Не найден elevated worker для управления службами.", workerPath);
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var resultPipe = ElevatedWorkerResultPipe.CreateServer(out var resultPipeName);
        string? registrationPipeName = null;
        using var registrationPipe = registration is null ? null : ServiceRegistrationPipe.CreateServer(out registrationPipeName);
        using var process = StartWorker(action, serviceName, resultPipeName, registrationPipeName, deletion);

        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operationCts.CancelAfter(operationTimeout);
        using var resultCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
        using var exitMonitorCts = new CancellationTokenSource();

        var exitTask = process.WaitForExitAsync(exitMonitorCts.Token);
        var receiveTask = ElevatedWorkerResultPipe.ReceiveAsync(resultPipe, process.Id, resultCts.Token);

        try
        {
            if (registrationPipe is not null)
            {
                await SendRegistrationAsync(
                    registrationPipe,
                    process.Id,
                    registration!,
                    password,
                    receiveTask,
                    exitTask,
                    operationCts.Token,
                    cancellationToken);
                registrationPipe.Dispose();
            }

            var result = await ReceiveResultAsync(receiveTask, exitTask, resultCts, operationCts.Token, cancellationToken);
            await WaitForWorkerExitAsync(exitTask, cancellationToken);
            ValidateResult(process.ExitCode, result);
        }
        catch
        {
            resultCts.Cancel();
            exitMonitorCts.Cancel();
            registrationPipe?.Dispose();
            resultPipe.Dispose();
            TryTerminateWorker(process);
            ObserveTask(receiveTask);
            ObserveTask(exitTask);
            throw;
        }
    }

    private async Task SendRegistrationAsync(
        NamedPipeServerStream registrationPipe,
        int workerProcessId,
        OneCServiceRegistrationRequest registration,
        string? password,
        Task<ElevatedWorkerCommandResult> receiveTask,
        Task exitTask,
        CancellationToken operationToken,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(operationToken, cancellationToken);
        timeoutCts.CancelAfter(registrationPipeTimeout);
        var sendTask = ServiceRegistrationPipe.SendAsync(registrationPipe, workerProcessId, registration, password, timeoutCts.Token);
        var completed = await Task.WhenAny(sendTask, exitTask);
        if (completed != sendTask)
        {
            timeoutCts.Cancel();
            ObserveTask(sendTask);
            return;
        }

        try
        {
            await sendTask;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Не удалось передать параметры регистрации процессу с правами администратора.");
        }
        catch (IOException)
        {
            if (!receiveTask.IsCompleted && !exitTask.IsCompleted)
            {
                using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                graceCts.CancelAfter(postExitResultGrace);
                try
                {
                    await Task.WhenAny(receiveTask, exitTask).WaitAsync(graceCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                }
            }

            if (receiveTask.IsCompletedSuccessfully && !receiveTask.Result.Success)
            {
                return;
            }

            if (exitTask.IsCompleted && !receiveTask.IsCompletedSuccessfully)
            {
                return;
            }

            throw;
        }
    }

    private async Task<ElevatedWorkerCommandResult?> ReceiveResultAsync(
        Task<ElevatedWorkerCommandResult> receiveTask,
        Task exitTask,
        CancellationTokenSource resultCts,
        CancellationToken operationToken,
        CancellationToken cancellationToken)
    {
        var completed = await Task.WhenAny(receiveTask, exitTask);
        if (completed == exitTask && !receiveTask.IsCompleted)
        {
            resultCts.CancelAfter(postExitResultGrace);
            try
            {
                return await receiveTask;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        try
        {
            return await receiveTask;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && operationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Превышено время ожидания ответа от elevated worker.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private async Task WaitForWorkerExitAsync(Task exitTask, CancellationToken cancellationToken)
    {
        if (exitTask.IsCompleted)
        {
            await exitTask;
            return;
        }

        using var exitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        exitCts.CancelAfter(exitTimeout);
        try
        {
            await exitTask.WaitAsync(exitCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Elevated worker не завершился за отведённое время.");
        }
    }

    private Process StartWorker(
        OneCServiceControlAction action,
        string serviceName,
        string resultPipe,
        string? registrationPipe,
        OneCServiceDeletionRequest? deletion)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = useElevation,
            CreateNoWindow = !useElevation,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        if (useElevation)
        {
            startInfo.Verb = "runas";
        }

        if (extraLeadingArguments is not null)
        {
            foreach (var argument in extraLeadingArguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        startInfo.ArgumentList.Add("service");
        startInfo.ArgumentList.Add(ToWorkerActionName(action));
        startInfo.ArgumentList.Add("--name");
        startInfo.ArgumentList.Add(serviceName);
        startInfo.ArgumentList.Add("--result-pipe");
        startInfo.ArgumentList.Add(resultPipe);
        startInfo.ArgumentList.Add("--parent-pid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (registrationPipe is not null)
        {
            startInfo.ArgumentList.Add("--registration-pipe");
            startInfo.ArgumentList.Add(registrationPipe);
        }
        if (deletion is not null)
        {
            startInfo.ArgumentList.Add("--deletion");
            startInfo.ArgumentList.Add(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(deletion)));
        }

        try
        {
            return Process.Start(startInfo)
                ?? throw new InvalidOperationException("Не удалось запустить elevated worker.");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == OperationCanceledByUserErrorCode)
        {
            throw new OperationCanceledException("Действие отменено пользователем.", exception);
        }
    }

    internal static void ValidateResult(int exitCode, ElevatedWorkerCommandResult? result)
    {
        if (result is null)
        {
            throw new InvalidOperationException($"Elevated worker завершился с кодом {exitCode}, но не передал результат действия.");
        }

        if (!result.Success)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? $"Elevated worker завершился с кодом {exitCode}."
                : result.ErrorMessage);
        }

        if (exitCode != 0)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? $"Elevated worker завершился с ошибкой (код {exitCode}), несмотря на подтверждение результата."
                : result.ErrorMessage);
        }
    }

    private static void TryTerminateWorker(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // An unelevated caller cannot terminate an elevated worker (ERROR_ACCESS_DENIED);
            // closing the pipes above lets the worker fail fast on its own timeout.
        }
    }

    private static void ObserveTask(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static string ToWorkerActionName(OneCServiceControlAction action)
    {
        return action switch
        {
            OneCServiceControlAction.Start => "start",
            OneCServiceControlAction.Stop => "stop",
            OneCServiceControlAction.Restart => "restart",
            OneCServiceControlAction.Delete => "delete",
            OneCServiceControlAction.Register => "register",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };
    }
}
