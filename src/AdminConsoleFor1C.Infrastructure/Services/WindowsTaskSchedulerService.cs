using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Xml.Linq;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class WindowsTaskSchedulerService : IWindowsTaskSchedulerService
{
    private const int TaskEnumHidden = 1;
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonPassword = 1;
    private const int TaskLogonInteractiveToken = 3;

    private const int HrAccessDenied = unchecked((int)0x80070005);
    private const int HrFileNotFound = unchecked((int)0x80070002);
    private const int HrPathNotFound = unchecked((int)0x80070003);
    private const int HrAlreadyExists = unchecked((int)0x800700B7);
    private const int HrLogonFailure = unchecked((int)0x8007052E);
    private const int HrLogonTypeNotGranted = unchecked((int)0x80070569);
    internal const int SchedSTaskHasNotRun = 0x00041303;

    public Task<IReadOnlyDictionary<string, BackupScheduledTaskState>> QueryManagedTasksAsync(
        CancellationToken cancellationToken = default)
        => Task.Run(() => QueryManagedTasksCore(), cancellationToken);

    public Task<BackupScheduledTaskState> GetTaskStateAsync(
        string taskName,
        CancellationToken cancellationToken = default)
    {
        var leaf = BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(taskName);
        return Task.Run(() => GetTaskStateCore(taskName.Trim(), leaf), cancellationToken);
    }

    public Task RegisterOrUpdateTaskAsync(
        BackupTaskRegistrationRequest request,
        string? windowsPassword = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var leaf = BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(request.TaskName);
        if (string.IsNullOrWhiteSpace(request.TaskXml))
            throw new ArgumentException("XML-описание задачи Планировщика не может быть пустым.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.UserId))
            throw new ArgumentException("Не указана учётная запись Windows для задачи Планировщика.", nameof(request));
        if (request.LogonMode == BackupSchedulerLogonMode.StoredPassword && string.IsNullOrEmpty(windowsPassword))
            throw new ArgumentException("Для запуска вне зависимости от входа пользователя укажите пароль учётной записи Windows.", nameof(windowsPassword));

        return Task.Run(() => RegisterOrUpdateTaskCore(leaf, request, windowsPassword), cancellationToken);
    }

    public Task SetTaskEnabledAsync(
        string taskName,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var leaf = BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(taskName);
        return Task.Run(() => SetTaskEnabledCore(leaf, enabled), cancellationToken);
    }

    public Task DeleteTaskAsync(
        string taskName,
        CancellationToken cancellationToken = default)
    {
        var leaf = BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(taskName);
        return Task.Run(() => DeleteTaskCore(leaf), cancellationToken);
    }

    private static IReadOnlyDictionary<string, BackupScheduledTaskState> QueryManagedTasksCore()
    {
        var result = new Dictionary<string, BackupScheduledTaskState>(StringComparer.OrdinalIgnoreCase);
        object? service = null;
        object? folder = null;
        object? tasks = null;
        try
        {
            service = ConnectTaskService();
            folder = TryGetManagedFolder(service);
            if (folder is null)
                return result;

            tasks = InvokeMethod(folder, "GetTasks", TaskEnumHidden);
            if (tasks is null)
                return result;

            var count = Convert.ToInt32(GetProperty(tasks, "Count"), CultureInfo.InvariantCulture);
            for (var i = 1; i <= count; i++)
            {
                object? task = null;
                try
                {
                    task = GetProperty(tasks, "Item", i);
                    if (task is null) continue;
                    var state = ReadTaskState(task);
                    result[state.TaskName] = state;
                }
                finally
                {
                    ReleaseCom(task);
                }
            }

            return result;
        }
        catch (Exception ex) when (UnwrapComException(ex) is { } comEx)
        {
            throw MapComException(comEx, "Не удалось прочитать список задач Планировщика Windows.");
        }
        finally
        {
            ReleaseCom(tasks);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    private static BackupScheduledTaskState GetTaskStateCore(string fullPath, string leaf)
    {
        object? service = null;
        object? folder = null;
        object? task = null;
        try
        {
            service = ConnectTaskService();
            folder = TryGetManagedFolder(service);
            if (folder is null)
                return new BackupScheduledTaskState { TaskName = fullPath, Exists = false, Status = BackupScheduledTaskStatus.NotRegistered };

            try
            {
                task = InvokeMethod(folder, "GetTask", leaf);
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                return new BackupScheduledTaskState { TaskName = fullPath, Exists = false, Status = BackupScheduledTaskStatus.NotRegistered };
            }

            return task is null
                ? new BackupScheduledTaskState { TaskName = fullPath, Exists = false, Status = BackupScheduledTaskStatus.NotRegistered }
                : ReadTaskState(task);
        }
        catch (Exception ex) when (UnwrapComException(ex) is { } comEx)
        {
            throw MapComException(comEx, $"Не удалось прочитать задачу Планировщика «{fullPath}».");
        }
        finally
        {
            ReleaseCom(task);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    private static void RegisterOrUpdateTaskCore(string leaf, BackupTaskRegistrationRequest request, string? windowsPassword)
    {
        object? service = null;
        object? rootFolder = null;
        object? folder = null;
        object? registered = null;
        try
        {
            service = ConnectTaskService();
            folder = TryGetManagedFolder(service);
            if (folder is null)
            {
                rootFolder = InvokeMethod(service, "GetFolder", "\\");
                try
                {
                    folder = InvokeMethod(rootFolder!, "CreateFolder", BackupTaskSchedulerXmlBuilder.TaskFolderName, Type.Missing);
                }
                catch (Exception ex) when (UnwrapComException(ex)?.HResult == HrAlreadyExists)
                {
                    folder = InvokeMethod(service, "GetFolder", BackupTaskSchedulerXmlBuilder.TaskFolderPath);
                }
            }

            var logonType = request.LogonMode == BackupSchedulerLogonMode.StoredPassword
                ? TaskLogonPassword
                : TaskLogonInteractiveToken;
            object? passwordArg = request.LogonMode == BackupSchedulerLogonMode.StoredPassword
                ? windowsPassword
                : null;

            registered = InvokeMethod(
                folder!,
                "RegisterTask",
                leaf,
                request.TaskXml,
                TaskCreateOrUpdate,
                request.UserId.Trim(),
                passwordArg,
                logonType,
                null);
        }
        catch (Exception ex) when (UnwrapComException(ex) is { } comEx)
        {
            throw MapComException(comEx, $"Не удалось зарегистрировать задачу Планировщика «{request.TaskName}».");
        }
        finally
        {
            ReleaseCom(registered);
            ReleaseCom(folder);
            ReleaseCom(rootFolder);
            ReleaseCom(service);
        }
    }

    private static void SetTaskEnabledCore(string leaf, bool enabled)
    {
        object? service = null;
        object? folder = null;
        object? task = null;
        try
        {
            service = ConnectTaskService();
            folder = TryGetManagedFolder(service)
                ?? throw new InvalidOperationException($"Папка Планировщика «{BackupTaskSchedulerXmlBuilder.TaskFolderPath}» не найдена.");
            task = InvokeMethod(folder, "GetTask", leaf)
                ?? throw new InvalidOperationException($"Задача Планировщика «{leaf}» не найдена.");
            SetProperty(task, "Enabled", enabled);
        }
        catch (Exception ex) when (UnwrapComException(ex) is { } comEx)
        {
            throw MapComException(comEx, "Не удалось изменить состояние задачи Планировщика Windows.");
        }
        finally
        {
            ReleaseCom(task);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    private static void DeleteTaskCore(string leaf)
    {
        object? service = null;
        object? folder = null;
        try
        {
            service = ConnectTaskService();
            folder = TryGetManagedFolder(service);
            if (folder is null)
                return;

            try
            {
                InvokeMethod(folder, "DeleteTask", leaf, 0);
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                Trace.WriteLine($"WindowsTaskSchedulerService delete skipped missing task '{leaf}': {ex.Message}");
            }
        }
        catch (Exception ex) when (UnwrapComException(ex) is { } comEx)
        {
            throw MapComException(comEx, "Не удалось удалить задачу Планировщика Windows.");
        }
        finally
        {
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    private static object ConnectTaskService()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("COM-служба Планировщика заданий Windows (Schedule.Service) недоступна.");
        var service = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Не удалось инициализировать Schedule.Service.");
        InvokeMethod(service, "Connect");
        return service;
    }

    private static object? TryGetManagedFolder(object service)
    {
        try
        {
            return InvokeMethod(service, "GetFolder", BackupTaskSchedulerXmlBuilder.TaskFolderPath);
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return null;
        }
    }

    private static BackupScheduledTaskState ReadTaskState(object task)
    {
        var path = Convert.ToString(GetProperty(task, "Path"), CultureInfo.InvariantCulture) ?? string.Empty;
        var enabled = Convert.ToBoolean(GetProperty(task, "Enabled"), CultureInfo.InvariantCulture);
        var stateCode = Convert.ToInt32(GetProperty(task, "State"), CultureInfo.InvariantCulture);
        var nextRun = ParseComDateTime(GetProperty(task, "NextRunTime"));
        var lastRun = ParseComDateTime(GetProperty(task, "LastRunTime"));
        var rawLastResult = Convert.ToInt32(GetProperty(task, "LastTaskResult"), CultureInfo.InvariantCulture);
        if (rawLastResult == SchedSTaskHasNotRun)
            lastRun = null;
        var lastResult = NormalizeLastTaskResult(lastRun, rawLastResult);
        var xml = Convert.ToString(GetProperty(task, "Xml"), CultureInfo.InvariantCulture);

        ParsePrincipalFromXml(xml, out var userId, out var logonMode);

        var status = stateCode switch
        {
            1 => BackupScheduledTaskStatus.Disabled,
            2 => BackupScheduledTaskStatus.Queued,
            3 => BackupScheduledTaskStatus.Ready,
            4 => BackupScheduledTaskStatus.Running,
            _ => enabled ? BackupScheduledTaskStatus.Unknown : BackupScheduledTaskStatus.Disabled
        };

        return new BackupScheduledTaskState
        {
            TaskName = path,
            Exists = true,
            Enabled = enabled,
            Status = status,
            NextRunTime = nextRun,
            LastRunTime = lastRun,
            LastTaskResult = lastResult,
            UserId = userId,
            LogonMode = logonMode
        };
    }

    internal static void ParsePrincipalFromXml(string? xml, out string? userId, out BackupSchedulerLogonMode? logonMode)
    {
        userId = null;
        logonMode = null;
        if (string.IsNullOrWhiteSpace(xml))
            return;

        try
        {
            var doc = XDocument.Parse(xml);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var author = doc.Root?.Element(ns + "RegistrationInfo")?.Element(ns + "Author")?.Value?.Trim();
            var principal = doc.Root?.Element(ns + "Principals")?.Element(ns + "Principal");
            if (principal is null)
                return;

            var rawUserId = principal.Element(ns + "UserId")?.Value?.Trim();
            userId = ResolveReadableUserId(rawUserId, author);
            var logon = principal.Element(ns + "LogonType")?.Value?.Trim();
            if (string.Equals(logon, "Password", StringComparison.OrdinalIgnoreCase))
                logonMode = BackupSchedulerLogonMode.StoredPassword;
            else if (string.Equals(logon, "InteractiveToken", StringComparison.OrdinalIgnoreCase))
                logonMode = BackupSchedulerLogonMode.InteractiveToken;
        }
        catch (System.Xml.XmlException ex)
        {
            Trace.WriteLine($"WindowsTaskSchedulerService XML parse skipped: {ex.Message}");
        }
    }

    private static string? ResolveReadableUserId(string? rawUserId, string? authorFallback)
    {
        if (string.IsNullOrWhiteSpace(rawUserId))
            return string.IsNullOrWhiteSpace(authorFallback) ? null : authorFallback;

        if (!rawUserId.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
            return rawUserId;

        try
        {
            var sid = new SecurityIdentifier(rawUserId);
            if (sid.Translate(typeof(NTAccount)) is NTAccount ntAccount && !string.IsNullOrWhiteSpace(ntAccount.Value))
                return ntAccount.Value;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or ArgumentException or SystemException)
        {
            Trace.WriteLine($"WindowsTaskSchedulerService SID translation skipped for '{rawUserId}': {ex.Message}");
        }

        return !string.IsNullOrWhiteSpace(authorFallback) && !authorFallback.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
            ? authorFallback
            : rawUserId;
    }

    internal static DateTimeOffset? ParseComDateTime(object? raw)
    {
        // Task Scheduler returns 1899-12-30 or 1999-11-30 00:00:00 as sentinel values when a task has never run or has no next run.
        if (raw is DateTime dt && dt.Year >= 2000)
            return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Local));
        return null;
    }

    internal static int? NormalizeLastTaskResult(DateTimeOffset? lastRun, int rawResult)
        => !lastRun.HasValue || rawResult == SchedSTaskHasNotRun ? null : rawResult;

    private static object? InvokeMethod(object target, string name, params object?[] args)
        => target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args, CultureInfo.InvariantCulture);

    private static object? GetProperty(object target, string name, params object?[] args)
        => target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args.Length == 0 ? null : args, CultureInfo.InvariantCulture);

    private static void SetProperty(object target, string name, object? value)
        => target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, [value], CultureInfo.InvariantCulture);

    private static bool IsNotFound(Exception ex)
    {
        if (ex is FileNotFoundException or DirectoryNotFoundException)
            return true;
        if (ex.InnerException is FileNotFoundException or DirectoryNotFoundException)
            return true;
        var comEx = UnwrapComException(ex);
        return comEx?.HResult is HrFileNotFound or HrPathNotFound;
    }

    private static COMException? UnwrapComException(Exception ex)
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is COMException com)
                return com;
        }
        return null;
    }

    private static Exception MapComException(COMException comEx, string context) => comEx.HResult switch
    {
        HrAccessDenied => new UnauthorizedAccessException($"{context} Требуются права администратора Windows.", comEx),
        HrLogonFailure => new InvalidOperationException("Неверное имя пользователя или пароль учётной записи Windows.", comEx),
        HrLogonTypeNotGranted => new InvalidOperationException("Учётной записи Windows не выдано право «Вход в качестве пакетного задания» (SeBatchLogonRight).", comEx),
        _ => new InvalidOperationException($"{context} (код COM 0x{comEx.HResult:X8}): {comEx.Message}", comEx)
    };

    private static void ReleaseCom(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
            Marshal.FinalReleaseComObject(comObject);
    }
}
