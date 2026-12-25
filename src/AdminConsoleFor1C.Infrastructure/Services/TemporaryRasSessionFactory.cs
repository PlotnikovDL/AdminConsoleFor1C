using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.Win32.SafeHandles;

namespace AdminConsoleFor1C.Infrastructure.Services;

public interface IOneCRasSessionHealth
{
    bool IsAlive { get; }
}

public readonly record struct OneCRasTimeoutOptions(
    TimeSpan RasStartupTimeout,
    TimeSpan RacCommandTimeout,
    TimeSpan RacCreateInfobaseTimeout)
{
    public static OneCRasTimeoutOptions Default { get; } = new(
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(120));
}

[SupportedOSPlatform("windows")]
public sealed class TemporaryRasSessionFactory : IOneCRasSessionFactory
{
    // FreePort releases its listener before RAS binds it; keep concurrent startups from reusing that port.
    private static readonly SemaphoreSlim startupGate = new(1);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);
    private readonly Func<OneCRasTimeoutOptions> timeoutProvider;

    private static OneCRasTimeoutOptions DefaultTimeoutProvider() => OneCRasTimeoutOptions.Default;

    public TemporaryRasSessionFactory(Func<OneCRasTimeoutOptions>? timeoutProvider = null)
    {
        this.timeoutProvider = timeoutProvider ?? DefaultTimeoutProvider;
    }

    public static string GetPlatformVersion(string directory) => GetPlatformVersion(directory, requireRas: true);

    public static string GetPlatformVersion(string directory, bool requireRas)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("Укажите полный путь к каталогу bin платформы.");
        string Read(string name)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path)) throw new FileNotFoundException($"В выбранной платформе не найден {name}.", path);
            var version = FileVersionInfo.GetVersionInfo(path);
            return $"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}.{version.FilePrivatePart}";
        }
        var rac = Read("rac.exe");
        if (requireRas && rac != Read("ras.exe"))
            throw new InvalidOperationException("Версии rac.exe и ras.exe в каталоге различаются.");
        return rac;
    }

    public async Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken)
    {
        profile.Validate();
        var requireRas = profile.RasMode == OneCRasConnectionMode.LocalManaged;
        if (GetPlatformVersion(profile.PlatformDirectory, requireRas) != profile.PlatformVersion)
            throw new InvalidOperationException("Версия платформы в сохранённом каталоге изменилась. Измените подключение.");

        if (profile.RasMode == OneCRasConnectionMode.RemoteServer)
            return new RemoteRasSession(profile, timeoutProvider);

        await startupGate.WaitAsync(cancellationToken);
        try
        {
            var session = new TemporaryRasSession(profile, timeoutProvider);
            try { await session.StartAsync(cancellationToken); return session; }
            catch { await session.DisposeAsync(); throw; }
        }
        finally { startupGate.Release(); }
    }

    private sealed class RemoteRasSession(OneCServerConnectionProfile profile, Func<OneCRasTimeoutOptions> timeoutProvider) : IOneCRasSession, IOneCRasSessionHealth, IDisposable
    {
        private int disposed;

        public bool IsAlive => Volatile.Read(ref disposed) == 0;

        public async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(!IsAlive, this);
            using var job = CreateOwnedJob();
            return await RunRacAsync(job, profile, profile.RasAddress, arguments, static () => false, ResolveTimeouts(timeoutProvider), token);
        }

        public void Dispose() => Interlocked.Exchange(ref disposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TemporaryRasSession(OneCServerConnectionProfile profile, Func<OneCRasTimeoutOptions> timeoutProvider) : IOneCRasSession, IOneCRasSessionHealth, IDisposable
    {
        private readonly SafeFileHandle job = CreateOwnedJob();
        private Process? ras;
        private Task<string>? rasOutput;
        private Task<string>? rasError;
        private int port;
        private int disposed;

        public bool IsAlive => Volatile.Read(ref disposed) == 0 && !job.IsClosed && !IsExited(Volatile.Read(ref ras));

        public async Task StartAsync(CancellationToken token)
        {
            port = FreePort();
            ras = StartOwned(job, profile.PlatformDirectory, "ras.exe", BuildRasArguments(port, profile.AgentAddress));
            rasOutput = ras.StandardOutput.ReadToEndAsync(CancellationToken.None);
            rasError = ras.StandardError.ReadToEndAsync(CancellationToken.None);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            var startupTimeout = ResolveTimeouts(timeoutProvider).RasStartupTimeout;
            timeout.CancelAfter(startupTimeout);
            try
            {
                while (true)
                {
                    if (ras.HasExited) throw new InvalidOperationException("Сервер администрирования не запустился: " + await ReadBoundedAsync(rasError, ShutdownTimeout));
                    using var client = new TcpClient();
                    try { await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token); break; }
                    catch (SocketException) { await Task.Delay(100, timeout.Token); }
                }
                await Task.Delay(200, timeout.Token);
                if (ras.HasExited) throw new InvalidOperationException("Сервер администрирования завершился: " + await ReadBoundedAsync(rasError, ShutdownTimeout));
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new TimeoutException($"Сервер администрирования не запустился за {(int)Math.Ceiling(startupTimeout.TotalSeconds)} с."); }
        }

        public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken token)
        {
            if (!IsAlive) throw new InvalidOperationException("Сервер администрирования завершился.");
            return RunRacAsync(job, profile, $"127.0.0.1:{port}", arguments, () => IsExited(Volatile.Read(ref ras)), ResolveTimeouts(timeoutProvider), token);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            job.Dispose(); // Kills only this operation's RAS/RAC, also on app termination.
            var process = Interlocked.Exchange(ref ras, null);
            var output = Interlocked.Exchange(ref rasOutput, null);
            var error = Interlocked.Exchange(ref rasError, null);
            if (process is not null)
            {
                try { KillOwned(process); }
                finally { process.Dispose(); }
            }
            ObserveTask(output);
            ObserveTask(error);
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            job.Dispose(); // Kills only this operation's RAS/RAC, also on app termination.
            var process = Interlocked.Exchange(ref ras, null);
            var output = Interlocked.Exchange(ref rasOutput, null);
            var error = Interlocked.Exchange(ref rasError, null);
            if (process is not null)
            {
                try { await TerminateAndDrainAsync(process, output, error, ShutdownTimeout); }
                finally { process.Dispose(); }
                return;
            }

            await DrainTaskAsync(output, ShutdownTimeout);
            await DrainTaskAsync(error, ShutdownTimeout);
        }
    }

    // Omit --monitor-* flags (introduced in 1C 8.3.25 for the unused OpenMetrics HTTP gateway)
    // so older ras.exe versions (such as 8.3.15-8.3.24) can start and port 1555 stays unbound.
    internal static string[] BuildRasArguments(int port, string agentAddress)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentAddress);
        return ["cluster", $"--port={port}", agentAddress];
    }

    private static OneCRasTimeoutOptions ResolveTimeouts(Func<OneCRasTimeoutOptions> provider)
    {
        try
        {
            var options = provider();
            return new OneCRasTimeoutOptions(
                options.RasStartupTimeout > TimeSpan.Zero ? options.RasStartupTimeout : OneCRasTimeoutOptions.Default.RasStartupTimeout,
                options.RacCommandTimeout > TimeSpan.Zero ? options.RacCommandTimeout : OneCRasTimeoutOptions.Default.RacCommandTimeout,
                options.RacCreateInfobaseTimeout > TimeSpan.Zero ? options.RacCreateInfobaseTimeout : OneCRasTimeoutOptions.Default.RacCreateInfobaseTimeout);
        }
        catch (Exception)
        {
            return OneCRasTimeoutOptions.Default;
        }
    }

    private static async Task<string> RunRacAsync(
        SafeFileHandle job,
        OneCServerConnectionProfile profile,
        string rasAddress,
        IReadOnlyList<string> arguments,
        Func<bool> isTransportDead,
        OneCRasTimeoutOptions timeouts,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var commandTimeout = arguments.Count >= 2 && arguments[0] == "infobase" && arguments[1] == "create"
            ? timeouts.RacCreateInfobaseTimeout
            : timeouts.RacCommandTimeout;
        var seconds = (int)Math.Ceiling(commandTimeout.TotalSeconds);
        timeout.CancelAfter(commandTimeout);
        using var process = StartOwned(job, profile.PlatformDirectory, "rac.exe", new[] { rasAddress }.Concat(arguments));
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var text = await output.WaitAsync(ShutdownTimeout, token);
            var diagnostic = await error.WaitAsync(ShutdownTimeout, token);
            if (process.ExitCode != 0)
            {
                var rawMessage = string.IsNullOrWhiteSpace(diagnostic) ? text.Trim() : diagnostic.Trim();
                var hasDiagnostic = !string.IsNullOrWhiteSpace(rawMessage);
                var isTransportFailure = isTransportDead();
                throw new RacCommandFailedException(
                    process.ExitCode,
                    hasDiagnostic ? rawMessage : $"Команда rac.exe завершилась с кодом {process.ExitCode} без сообщения.",
                    hasDiagnostic,
                    isTransportFailure);
            }
            return text;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException($"Сервер {profile.EndpointAddress} не ответил за {seconds} с."); }
        finally
        {
            await TerminateAndDrainAsync(process, output, error, ShutdownTimeout);
        }
    }

    private static Process StartOwned(SafeFileHandle job, string platformDirectory, string executable, IEnumerable<string> arguments)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding((int)GetOEMCP());
        var start = new ProcessStartInfo(Path.Combine(platformDirectory, executable))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = platformDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = encoding, StandardErrorEncoding = encoding
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new InvalidOperationException($"Не удалось запустить {executable}.");
        try
        {
            if (!AssignProcessToJobObject(job, process.Handle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return process;
        }
        catch
        {
            KillOwned(process);
            process.Dispose();
            throw;
        }
    }

    internal static async Task TerminateAndDrainAsync(Process process, Task<string>? output, Task<string>? error, TimeSpan timeout)
    {
        KillOwned(process);
        using var shutdown = new CancellationTokenSource(timeout);
        try { await process.WaitForExitAsync(shutdown.Token); }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or Win32Exception or ObjectDisposedException) { }
        await DrainTaskAsync(output, shutdown.Token);
        await DrainTaskAsync(error, shutdown.Token);
    }

    private static async Task DrainTaskAsync(Task? task, TimeSpan timeout)
    {
        if (task is null) return;
        using var shutdown = new CancellationTokenSource(timeout);
        await DrainTaskAsync(task, shutdown.Token);
    }

    private static async Task DrainTaskAsync(Task? task, CancellationToken token)
    {
        if (task is null) return;
        try { await task.WaitAsync(token); }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            ObserveTask(task);
        }
    }

    private static async Task<string> ReadBoundedAsync(Task<string>? task, TimeSpan timeout)
    {
        if (task is null) return string.Empty;
        try { return (await task.WaitAsync(timeout)).Trim(); }
        catch (Exception)
        {
            ObserveTask(task);
            return string.Empty;
        }
    }

    private static void ObserveTask(Task? task)
    {
        if (task is null) return;
        if (task.IsCompleted)
        {
            if (task.IsFaulted) _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    internal static void KillOwned(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    private static bool IsExited(Process? process)
    {
        if (process is null) return true;
        try { return process.HasExited; }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException or Win32Exception) { return true; }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static SafeFileHandle CreateOwnedJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var info = new JobExtendedLimits { Basic = new JobBasicLimits { Flags = 0x2000 } };
        if (SetInformationJobObject(job, 9, ref info, (uint)Marshal.SizeOf<JobExtendedLimits>())) return job;
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        job.Dispose();
        throw error;
    }

    [StructLayout(LayoutKind.Sequential)] private struct JobBasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters
    { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct JobExtendedLimits
    {
        public JobBasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobExtendedLimits info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern uint GetOEMCP();
}

public sealed class RacCommandFailedException(
    int exitCode,
    string message,
    bool hasDiagnosticOutput = true,
    bool isTransportFailure = false)
    : InvalidOperationException(message)
{
    public int ExitCode { get; } = exitCode;
    public bool HasDiagnosticOutput { get; } = hasDiagnosticOutput;
    public bool IsTransportFailure { get; } = isTransportFailure;
}
