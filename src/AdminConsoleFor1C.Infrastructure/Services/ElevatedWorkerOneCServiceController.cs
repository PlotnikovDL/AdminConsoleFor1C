using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class ElevatedWorkerOneCServiceController : IOneCServiceController, IElevatedSessionController, IDisposable
{
    private const int OperationCanceledByUserErrorCode = 1223;
    private static readonly TimeSpan DefaultRegistrationPipeTimeout = TimeSpan.FromSeconds(30);
    // Slightly exceeds the worker's 3-minute internal timeout so a TimeoutException result can be flushed over the pipe.
    private static readonly TimeSpan DefaultOperationTimeout = TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultExitTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultPostExitResultGrace = TimeSpan.FromSeconds(1);

    private readonly string workerPath;
    private readonly bool useElevation;
    private readonly bool allowDirectWhenElevated;
    private readonly Func<bool> isElevatedProvider;
    private readonly IOneCServiceController? directControllerOverride;
    private readonly Lazy<IOneCServiceController> directController;
    private readonly TimeSpan registrationPipeTimeout;
    private readonly TimeSpan operationTimeout;
    private readonly TimeSpan exitTimeout;
    private readonly TimeSpan postExitResultGrace;
    private readonly IReadOnlyList<string>? extraLeadingArguments;
    private readonly SemaphoreSlim sessionGate = new(1, 1);

    private Process? sessionProcess;
    private NamedPipeServerStream? sessionPipe;
    private bool disposed;

    public ElevatedWorkerOneCServiceController(string workerPath)
        : this(workerPath, useElevation: true, allowDirectWhenElevated: true)
    {
    }

    internal ElevatedWorkerOneCServiceController(
        string workerPath,
        bool useElevation,
        TimeSpan? registrationPipeTimeout = null,
        TimeSpan? operationTimeout = null,
        TimeSpan? exitTimeout = null,
        TimeSpan? postExitResultGrace = null,
        IReadOnlyList<string>? extraLeadingArguments = null,
        bool allowDirectWhenElevated = false,
        Func<bool>? isElevatedProvider = null,
        IOneCServiceController? directController = null)
    {
        this.workerPath = string.IsNullOrWhiteSpace(workerPath)
            ? throw new ArgumentException("Не указан путь к elevated worker.", nameof(workerPath))
            : workerPath;
        this.useElevation = useElevation;
        this.allowDirectWhenElevated = allowDirectWhenElevated;
        this.isElevatedProvider = isElevatedProvider ?? ProcessElevation.IsCurrentProcessElevated;
        this.directControllerOverride = directController;
        this.directController = new Lazy<IOneCServiceController>(() => directControllerOverride ?? new WindowsOneCServiceController());
        this.registrationPipeTimeout = registrationPipeTimeout ?? DefaultRegistrationPipeTimeout;
        this.operationTimeout = operationTimeout ?? DefaultOperationTimeout;
        this.exitTimeout = exitTimeout ?? DefaultExitTimeout;
        this.postExitResultGrace = postExitResultGrace ?? DefaultPostExitResultGrace;
        this.extraLeadingArguments = extraLeadingArguments;
    }

    public bool IsProcessElevated => allowDirectWhenElevated && isElevatedProvider();

    public bool IsSessionActive
    {
        get
        {
            var process = sessionProcess;
            var pipe = sessionPipe;
            if (process is null || pipe is null) return false;
            try { return pipe.IsConnected && !process.HasExited; }
            catch (ObjectDisposedException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public event EventHandler? StateChanged;

    public async Task StartSessionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (IsProcessElevated) return;

        await sessionGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (IsSessionActive) return;
            DisposeSessionUnsafe();

            if (!File.Exists(workerPath))
                throw new FileNotFoundException("Не найден elevated worker для управления службами.", workerPath);

            var pipe = ElevatedWorkerSessionPipe.CreateServer(out var pipeName);
            Process? process = null;
            try
            {
                var startInfo = CreateBaseStartInfo();
                startInfo.ArgumentList.Add("session");
                startInfo.ArgumentList.Add("--pipe");
                startInfo.ArgumentList.Add(pipeName);
                startInfo.ArgumentList.Add("--parent-pid");
                startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                process = StartProcess(startInfo);

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(registrationPipeTimeout);
                using var exitMonitorCts = new CancellationTokenSource();
                var connectTask = pipe.WaitForConnectionAsync(connectCts.Token);
                var exitTask = process.WaitForExitAsync(exitMonitorCts.Token);
                var finished = await Task.WhenAny(connectTask, exitTask);
                if (finished != connectTask)
                {
                    connectCts.Cancel();
                    ObserveTask(connectTask);
                    await exitTask;
                    throw new InvalidOperationException($"Elevated worker завершился при запуске сессии (код {process.ExitCode}).");
                }
                exitMonitorCts.Cancel();
                ObserveTask(exitTask);
                await connectTask;
                ServiceRegistrationPipe.VerifyClientProcessId(
                    pipe.SafePipeHandle,
                    process.Id,
                    "К каналу сессии повышенного действия подключился неожиданный процесс.");

                sessionPipe = pipe;
                sessionProcess = process;
                process.EnableRaisingEvents = true;
                process.Exited += OnSessionProcessExited;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                pipe.Dispose();
                if (process is not null) { TryTerminateWorker(process); process.Dispose(); }
                throw new TimeoutException("Превышено время ожидания подключения сессионного elevated worker.");
            }
            catch
            {
                pipe.Dispose();
                if (process is not null) { TryTerminateWorker(process); process.Dispose(); }
                throw;
            }
        }
        finally
        {
            sessionGate.Release();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task StopSessionAsync(CancellationToken cancellationToken = default)
    {
        if (disposed) return;
        await sessionGate.WaitAsync(cancellationToken);
        try
        {
            await StopSessionUnsafeAsync(cancellationToken);
        }
        finally
        {
            sessionGate.Release();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSessionProcessExited(object? sender, EventArgs e)
    {
        if (disposed) return;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task StartAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        if (IsProcessElevated) return directController.Value.StartAsync(serviceName, cancellationToken);
        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest { Action = "start", ServiceName = serviceName },
            () => ExecuteAsync(OneCServiceControlAction.Start, serviceName, cancellationToken),
            cancellationToken);
    }

    public Task RegisterAsync(OneCServiceRegistrationRequest request, string? password = null, CancellationToken cancellationToken = default)
    {
        var errors = request.Validate();
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors));
        if (request.RequiresPassword && string.IsNullOrEmpty(password))
            throw new ArgumentException("Укажите пароль учетной записи Windows.");

        var effectivePassword = request.RequiresPassword ? password : null;
        if (IsProcessElevated) return directController.Value.RegisterAsync(request, effectivePassword, cancellationToken);
        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest
            {
                Action = "register",
                ServiceName = request.ServiceName,
                Registration = request,
                Password = effectivePassword
            },
            () => ExecuteAsync(OneCServiceControlAction.Register, request.ServiceName, cancellationToken, registration: request, password: effectivePassword),
            cancellationToken);
    }

    public Task UpdateAsync(OneCServiceUpdateRequest request, string? password = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = request.Validate();
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors));
        if (request.ChangeAccount && request.Configuration.RequiresPassword && string.IsNullOrEmpty(password))
            throw new ArgumentException("Укажите пароль учетной записи Windows.");

        var effectivePassword = request.ChangeAccount && request.Configuration.RequiresPassword ? password : null;
        if (IsProcessElevated) return directController.Value.UpdateAsync(request, effectivePassword, cancellationToken);
        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest
            {
                Action = "update",
                ServiceName = request.OriginalServiceName,
                Update = request,
                Password = effectivePassword
            },
            () => ExecuteAsync(OneCServiceControlAction.Update, request.OriginalServiceName, cancellationToken, update: request, password: effectivePassword),
            cancellationToken);
    }

    public Task StopAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        if (IsProcessElevated) return directController.Value.StopAsync(serviceName, cancellationToken);
        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest { Action = "stop", ServiceName = serviceName },
            () => ExecuteAsync(OneCServiceControlAction.Stop, serviceName, cancellationToken),
            cancellationToken);
    }

    public Task RestartAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        if (IsProcessElevated) return directController.Value.RestartAsync(serviceName, cancellationToken);
        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest { Action = "restart", ServiceName = serviceName },
            () => ExecuteAsync(OneCServiceControlAction.Restart, serviceName, cancellationToken),
            cancellationToken);
    }

    public Task DeleteAsync(OneCServiceDeletionRequest request, CancellationToken cancellationToken = default)
    {
        if (IsProcessElevated) return directController.Value.DeleteAsync(request, cancellationToken);
        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest { Action = "delete", ServiceName = request.ServiceName, Deletion = request },
            () => ExecuteAsync(OneCServiceControlAction.Delete, request.ServiceName, cancellationToken, deletion: request),
            cancellationToken);
    }

    public Task TerminateProcessAsync(uint processId, string expectedProcessName, long? expectedStartTimeUtcTicks, CancellationToken cancellationToken = default)
    {
        if (processId == 0 || processId > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(processId), "Некорректный идентификатор процесса.");
        if (!OneCProcessInfo.IsKnownOneCProcessName(expectedProcessName))
            throw new InvalidOperationException($"Завершение разрешено только для распознанных процессов 1С. Процесс «{expectedProcessName}» отклонен.");

        if (IsProcessElevated)
            return directController.Value.TerminateProcessAsync(processId, expectedProcessName, expectedStartTimeUtcTicks, cancellationToken);

        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest
            {
                Action = "terminate-process",
                ProcessId = processId,
                ExpectedProcessName = expectedProcessName,
                ExpectedStartTimeUtcTicks = expectedStartTimeUtcTicks
            },
            () => ExecuteProcessTerminateAsync(processId, expectedProcessName, expectedStartTimeUtcTicks, cancellationToken),
            cancellationToken);
    }

    public Task RegisterBackupTaskAsync(
        BackupTaskRegistrationRequest request,
        string? windowsPassword = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(request.TaskName);
        var effectivePassword = request.LogonMode == BackupSchedulerLogonMode.StoredPassword ? windowsPassword : null;

        if (IsProcessElevated)
            return new WindowsTaskSchedulerService().RegisterOrUpdateTaskAsync(request, effectivePassword, cancellationToken);

        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest
            {
                Action = "task-register",
                TaskRegistration = request,
                Password = effectivePassword
            },
            () => ExecuteTaskRegisterOneShotAsync(request, effectivePassword, cancellationToken),
            cancellationToken);
    }

    public Task SetBackupTaskEnabledAsync(
        string taskName,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(taskName);

        if (IsProcessElevated)
            return new WindowsTaskSchedulerService().SetTaskEnabledAsync(taskName, enabled, cancellationToken);

        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest
            {
                Action = "task-set-enabled",
                TaskName = taskName.Trim(),
                TaskEnabled = enabled
            },
            () => ExecuteSimpleOneShotAsync(["task", enabled ? "enable" : "disable", "--task-name", taskName.Trim()], cancellationToken),
            cancellationToken);
    }

    public Task DeleteBackupTaskAsync(
        string taskName,
        CancellationToken cancellationToken = default)
    {
        BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(taskName);

        if (IsProcessElevated)
            return new WindowsTaskSchedulerService().DeleteTaskAsync(taskName, cancellationToken);

        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest
            {
                Action = "task-delete",
                TaskName = taskName.Trim()
            },
            () => ExecuteSimpleOneShotAsync(["task", "delete", "--task-name", taskName.Trim()], cancellationToken),
            cancellationToken);
    }

    public Task RegisterEventLogSourceAsync(CancellationToken cancellationToken = default)
    {
        if (IsProcessElevated)
        {
            WindowsEventLogBackupNotifier.RegisterSourceDirect();
            return Task.CompletedTask;
        }

        return ExecuteServiceOrSessionAsync(
            new ElevatedWorkerSessionRequest { Action = "eventlog-register-source" },
            () => ExecuteSimpleOneShotAsync(["eventlog", "register-source"], cancellationToken),
            cancellationToken);
    }

    private async Task ExecuteServiceOrSessionAsync(
        ElevatedWorkerSessionRequest sessionRequest,
        Func<Task> oneShotFallback,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (sessionProcess is null && sessionPipe is null)
        {
            await oneShotFallback();
            return;
        }

        var sessionClosed = false;
        await sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (IsSessionActive && sessionPipe is { } pipe)
            {
                try
                {
                    using var opCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    opCts.CancelAfter(operationTimeout);
                    await ElevatedWorkerSessionPipe.WriteMessageAsync(pipe, sessionRequest, opCts.Token);
                    var result = await ElevatedWorkerSessionPipe.ReadMessageAsync<ElevatedWorkerCommandResult>(pipe, opCts.Token)
                        ?? throw new InvalidOperationException("Сессионный elevated worker закрыл канал без ответа.");
                    if (!result.Success)
                    {
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorMessage)
                            ? "Elevated worker вернул ошибку."
                            : result.ErrorMessage);
                    }
                    return;
                }
                catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException)
                {
                    DisposeSessionUnsafe();
                    sessionClosed = true;
                    throw new InvalidOperationException("Сессия повышенных прав была прервана. Включите режим администратора снова или повторите действие.", ex);
                }
                catch (OperationCanceledException)
                {
                    // Any cancellation mid-request leaves the duplex pipe framing/response order undefined; reset the session.
                    DisposeSessionUnsafe();
                    sessionClosed = true;
                    if (!cancellationToken.IsCancellationRequested)
                        throw new TimeoutException("Превышено время ожидания ответа от сессионного elevated worker.");
                    throw;
                }
                finally
                {
                    sessionRequest.Password = null;
                }
            }

            if (sessionProcess is not null || sessionPipe is not null)
            {
                DisposeSessionUnsafe();
                sessionClosed = true;
            }
        }
        finally
        {
            sessionGate.Release();
            if (sessionClosed) StateChanged?.Invoke(this, EventArgs.Empty);
        }

        await oneShotFallback();
    }

    private async Task ExecuteAsync(
        OneCServiceControlAction action,
        string serviceName,
        CancellationToken cancellationToken,
        OneCServiceRegistrationRequest? registration = null,
        OneCServiceUpdateRequest? update = null,
        string? password = null,
        OneCServiceDeletionRequest? deletion = null)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            throw new ArgumentException("Не указано имя службы Windows.", nameof(serviceName));
        if (!File.Exists(workerPath))
            throw new FileNotFoundException("Не найден elevated worker для управления службами.", workerPath);

        cancellationToken.ThrowIfCancellationRequested();

        var needsPayloadPipe = registration is not null || update is not null;
        using var resultPipe = ElevatedWorkerResultPipe.CreateServer(out var resultPipeName);
        string? registrationPipeName = null;
        using var registrationPipe = needsPayloadPipe ? ServiceRegistrationPipe.CreateServer(out registrationPipeName) : null;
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
                    registration,
                    update,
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

    private async Task ExecuteTaskRegisterOneShotAsync(
        BackupTaskRegistrationRequest request,
        string? password,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(workerPath))
            throw new FileNotFoundException("Не найден elevated worker для Планировщика заданий Windows.", workerPath);

        cancellationToken.ThrowIfCancellationRequested();

        using var resultPipe = ElevatedWorkerResultPipe.CreateServer(out var resultPipeName);
        using var registrationPipe = ServiceRegistrationPipe.CreateServer(out var registrationPipeName);

        var startInfo = CreateBaseStartInfo();
        startInfo.ArgumentList.Add("task");
        startInfo.ArgumentList.Add("register");
        startInfo.ArgumentList.Add("--registration-pipe");
        startInfo.ArgumentList.Add(registrationPipeName);
        startInfo.ArgumentList.Add("--result-pipe");
        startInfo.ArgumentList.Add(resultPipeName);
        startInfo.ArgumentList.Add("--parent-pid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        using var process = StartProcess(startInfo);
        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operationCts.CancelAfter(operationTimeout);
        using var resultCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
        using var exitMonitorCts = new CancellationTokenSource();

        var exitTask = process.WaitForExitAsync(exitMonitorCts.Token);
        var receiveTask = ElevatedWorkerResultPipe.ReceiveAsync(resultPipe, process.Id, resultCts.Token);

        try
        {
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token, cancellationToken))
            {
                timeoutCts.CancelAfter(registrationPipeTimeout);
                var sendTask = ServiceRegistrationPipe.SendTaskRegistrationAsync(registrationPipe, process.Id, request, password, timeoutCts.Token);
                var completed = await Task.WhenAny(sendTask, exitTask);
                if (completed == sendTask)
                {
                    await sendTask;
                }
                else
                {
                    timeoutCts.Cancel();
                    ObserveTask(sendTask);
                }
            }
            registrationPipe.Dispose();

            var result = await ReceiveResultAsync(receiveTask, exitTask, resultCts, operationCts.Token, cancellationToken);
            await WaitForWorkerExitAsync(exitTask, cancellationToken);
            ValidateResult(process.ExitCode, result);
        }
        catch
        {
            resultCts.Cancel();
            exitMonitorCts.Cancel();
            registrationPipe.Dispose();
            resultPipe.Dispose();
            TryTerminateWorker(process);
            ObserveTask(receiveTask);
            ObserveTask(exitTask);
            throw;
        }
    }

    private async Task ExecuteSimpleOneShotAsync(IReadOnlyList<string> leadingArgs, CancellationToken cancellationToken)
    {
        if (!File.Exists(workerPath))
            throw new FileNotFoundException("Не найден elevated worker для повышенного действия.", workerPath);

        cancellationToken.ThrowIfCancellationRequested();

        using var resultPipe = ElevatedWorkerResultPipe.CreateServer(out var resultPipeName);
        var startInfo = CreateBaseStartInfo();
        foreach (var arg in leadingArgs)
            startInfo.ArgumentList.Add(arg);
        startInfo.ArgumentList.Add("--result-pipe");
        startInfo.ArgumentList.Add(resultPipeName);
        startInfo.ArgumentList.Add("--parent-pid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        using var process = StartProcess(startInfo);
        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operationCts.CancelAfter(operationTimeout);
        using var resultCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
        using var exitMonitorCts = new CancellationTokenSource();

        var exitTask = process.WaitForExitAsync(exitMonitorCts.Token);
        var receiveTask = ElevatedWorkerResultPipe.ReceiveAsync(resultPipe, process.Id, resultCts.Token);

        try
        {
            var result = await ReceiveResultAsync(receiveTask, exitTask, resultCts, operationCts.Token, cancellationToken);
            await WaitForWorkerExitAsync(exitTask, cancellationToken);
            ValidateResult(process.ExitCode, result);
        }
        catch
        {
            resultCts.Cancel();
            exitMonitorCts.Cancel();
            resultPipe.Dispose();
            TryTerminateWorker(process);
            ObserveTask(receiveTask);
            ObserveTask(exitTask);
            throw;
        }
    }

    private async Task ExecuteProcessTerminateAsync(
        uint processId,
        string expectedProcessName,
        long? expectedStartTimeUtcTicks,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(workerPath))
            throw new FileNotFoundException("Не найден elevated worker для управления процессами.", workerPath);

        cancellationToken.ThrowIfCancellationRequested();

        using var resultPipe = ElevatedWorkerResultPipe.CreateServer(out var resultPipeName);
        var startInfo = CreateBaseStartInfo();
        startInfo.ArgumentList.Add("process");
        startInfo.ArgumentList.Add("terminate");
        startInfo.ArgumentList.Add("--pid");
        startInfo.ArgumentList.Add(processId.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--process-name");
        startInfo.ArgumentList.Add(expectedProcessName);
        if (expectedStartTimeUtcTicks is { } ticks)
        {
            startInfo.ArgumentList.Add("--start-ticks");
            startInfo.ArgumentList.Add(ticks.ToString(CultureInfo.InvariantCulture));
        }
        startInfo.ArgumentList.Add("--result-pipe");
        startInfo.ArgumentList.Add(resultPipeName);
        startInfo.ArgumentList.Add("--parent-pid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        using var process = StartProcess(startInfo);
        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operationCts.CancelAfter(operationTimeout);
        using var resultCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
        using var exitMonitorCts = new CancellationTokenSource();

        var exitTask = process.WaitForExitAsync(exitMonitorCts.Token);
        var receiveTask = ElevatedWorkerResultPipe.ReceiveAsync(resultPipe, process.Id, resultCts.Token);

        try
        {
            var result = await ReceiveResultAsync(receiveTask, exitTask, resultCts, operationCts.Token, cancellationToken);
            await WaitForWorkerExitAsync(exitTask, cancellationToken);
            ValidateResult(process.ExitCode, result);
        }
        catch
        {
            resultCts.Cancel();
            exitMonitorCts.Cancel();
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
        OneCServiceRegistrationRequest? registration,
        OneCServiceUpdateRequest? update,
        string? password,
        Task<ElevatedWorkerCommandResult> receiveTask,
        Task exitTask,
        CancellationToken operationToken,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(operationToken, cancellationToken);
        timeoutCts.CancelAfter(registrationPipeTimeout);
        var sendTask = update is not null
            ? ServiceRegistrationPipe.SendUpdateAsync(registrationPipe, workerProcessId, update, password, timeoutCts.Token)
            : ServiceRegistrationPipe.SendAsync(registrationPipe, workerProcessId, registration!, password, timeoutCts.Token);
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
            throw new TimeoutException("Не удалось передать параметры процессу с правами администратора.");
        }
        catch (IOException)
        {
            if (!receiveTask.IsCompleted && !exitTask.IsCompleted)
            {
                using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                graceCts.CancelAfter(postExitResultGrace);
                try { await Task.WhenAny(receiveTask, exitTask).WaitAsync(graceCts.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            }

            if (receiveTask.IsCompletedSuccessfully && !receiveTask.Result.Success)
                return;
            if (exitTask.IsCompleted && !receiveTask.IsCompletedSuccessfully)
                return;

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
            try { return await receiveTask; }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
            catch (IOException) { return null; }
        }

        try { return await receiveTask; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && operationToken.IsCancellationRequested)
        { throw new TimeoutException("Превышено время ожидания ответа от elevated worker."); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        catch (IOException) { return null; }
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
        try { await exitTask.WaitAsync(exitCts.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("Elevated worker не завершился за отведённое время."); }
    }

    private ProcessStartInfo CreateBaseStartInfo()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = workerPath,
            UseShellExecute = useElevation,
            CreateNoWindow = !useElevation,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        if (useElevation)
            startInfo.Verb = "runas";

        if (extraLeadingArguments is not null)
        {
            foreach (var argument in extraLeadingArguments)
                startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add(ElevatedWorkerCommandRunner.ModeArgument);

        return startInfo;
    }

    private Process StartWorker(
        OneCServiceControlAction action,
        string serviceName,
        string resultPipe,
        string? registrationPipe,
        OneCServiceDeletionRequest? deletion)
    {
        var startInfo = CreateBaseStartInfo();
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

        return StartProcess(startInfo);
    }

    private static Process StartProcess(ProcessStartInfo startInfo)
    {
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

    private async Task StopSessionUnsafeAsync(CancellationToken cancellationToken)
    {
        if (sessionPipe is { } pipe && pipe.IsConnected)
        {
            try
            {
                using var shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                shutdownCts.CancelAfter(TimeSpan.FromSeconds(2));
                await ElevatedWorkerSessionPipe.WriteMessageAsync(
                    pipe,
                    new ElevatedWorkerSessionRequest { Action = "shutdown" },
                    shutdownCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
        DisposeSessionUnsafe();
    }

    private void DisposeSessionUnsafe()
    {
        var pipe = Interlocked.Exchange(ref sessionPipe, null);
        if (pipe is not null)
        {
            try { pipe.Dispose(); } catch (ObjectDisposedException) { } catch (IOException) { }
        }
        var process = Interlocked.Exchange(ref sessionProcess, null);
        if (process is not null)
        {
            try
            {
                process.Exited -= OnSessionProcessExited;
                if (!process.HasExited)
                {
                    if (!process.WaitForExit(1500))
                        TryTerminateWorker(process);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
            finally
            {
                process.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (sessionGate.Wait(TimeSpan.FromSeconds(3)))
        {
            try
            {
                // Run on the thread pool so synchronous shutdown from the UI thread cannot deadlock on a SynchronizationContext.
                if (!Task.Run(() => StopSessionUnsafeAsync(CancellationToken.None)).Wait(TimeSpan.FromSeconds(3)))
                    DisposeSessionUnsafe();
            }
            catch (Exception) { DisposeSessionUnsafe(); }
            finally { sessionGate.Release(); }
        }
        else
        {
            DisposeSessionUnsafe();
        }
        sessionGate.Dispose();
    }

    internal static void ValidateResult(int exitCode, ElevatedWorkerCommandResult? result)
    {
        if (result is null)
            throw new InvalidOperationException($"Elevated worker завершился с кодом {exitCode}, но не передал результат действия.");
        if (!result.Success)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? $"Elevated worker завершился с кодом {exitCode}."
                : result.ErrorMessage);
        if (exitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? $"Elevated worker завершился с ошибкой (код {exitCode}), несмотря на подтверждение результата."
                : result.ErrorMessage);
    }

    private static void TryTerminateWorker(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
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

    private static string ToWorkerActionName(OneCServiceControlAction action) => action switch
    {
        OneCServiceControlAction.Start => "start",
        OneCServiceControlAction.Stop => "stop",
        OneCServiceControlAction.Restart => "restart",
        OneCServiceControlAction.Delete => "delete",
        OneCServiceControlAction.Register => "register",
        OneCServiceControlAction.Update => "update",
        OneCServiceControlAction.TerminateProcess => "terminate",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    };
}
