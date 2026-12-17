using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class WindowsOneCProcessInventory : IOneCProcessInventory
{
    private const int ErrorInsufficientBuffer = 122;
    private const int AddressFamilyInterNetwork = 2;
    private const int AddressFamilyInterNetworkV6 = 23;

    private const string ProcessQuery =
        "SELECT Name, ProcessId, ParentProcessId, ExecutablePath, CommandLine, WorkingSetSize, KernelModeTime, UserModeTime, CreationDate "
        + "FROM Win32_Process WHERE "
        + "Name = 'ragent.exe' OR Name = 'rmngr.exe' OR Name = 'rphost.exe' OR Name = 'ras.exe' "
        + "OR Name = 'dbgs.exe' OR Name = 'crserver.exe' OR Name = 'ibsrv.exe'";

    private readonly object cpuSampleSync = new();
    private readonly Dictionary<uint, CpuSample> previousCpuSamples = [];

    private readonly record struct CpuSample(TimeSpan CpuTime, DateTimeOffset SampledAtUtc, DateTimeOffset? StartedAtUtc);

    public Task<IReadOnlyList<OneCProcessInfo>> GetProcessesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => GetProcesses(cancellationToken), cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private IReadOnlyList<OneCProcessInfo> GetProcesses(CancellationToken cancellationToken)
    {
        var processes = new List<OneCProcessInfo>();
        var listeningTcpPortsByProcessId = GetListeningTcpPortsByProcessId();
        var sampledAtUtc = DateTimeOffset.UtcNow;
        var currentSamples = new Dictionary<uint, CpuSample>();

        using var searcher = new ManagementObjectSearcher("root\\CIMV2", ProcessQuery);
        using var results = searcher.Get();

        foreach (ManagementObject process in results)
        {
            using (process)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var name = GetString(process, "Name") ?? string.Empty;
                var kind = OneCProcessInfo.GetKindByExecutableName(name);
                if (kind == OneCProcessKind.Unknown)
                {
                    continue;
                }

                var rawCommandLine = GetString(process, "CommandLine");
                var executablePath = GetString(process, "ExecutablePath");
                var commandLine = OneCServiceCommandLineParser.Parse(rawCommandLine ?? executablePath);
                var arguments = commandLine.Arguments;
                var port = GetInt32Option(arguments, "port");
                var processId = GetUInt32(process, "ProcessId") ?? 0;
                var listeningPorts = listeningTcpPortsByProcessId.TryGetValue(processId, out var pidPorts)
                    ? pidPorts
                    : [];
                var firstListeningPort = listeningPorts.Count > 0 ? (int?)listeningPorts[0] : null;

                var workingSetBytes = GetInt64(process, "WorkingSetSize");
                var kernelTicks = GetUInt64(process, "KernelModeTime");
                var userTicks = GetUInt64(process, "UserModeTime");
                TimeSpan? cpuTime = kernelTicks is not null && userTicks is not null
                    ? TimeSpan.FromTicks((long)Math.Min((ulong)long.MaxValue, kernelTicks.Value + userTicks.Value))
                    : null;
                var startedAtUtc = GetCreationDateUtc(process);
                double? cpuUsagePercent = null;
                if (cpuTime is { } currentCpu && processId != 0)
                {
                    currentSamples[processId] = new CpuSample(currentCpu, sampledAtUtc, startedAtUtc);
                    cpuUsagePercent = ComputeCpuUsage(processId, currentCpu, sampledAtUtc, startedAtUtc);
                }

                processes.Add(new OneCProcessInfo
                {
                    Name = name,
                    Kind = kind,
                    ProcessId = processId,
                    ParentProcessId = GetUInt32(process, "ParentProcessId"),
                    ExecutablePath = commandLine.ExecutablePath ?? executablePath,
                    Arguments = arguments,
                    Version = OneCPlatformVersionResolver.ResolveExecutableVersion(commandLine.ExecutablePath ?? executablePath),
                    Owner = GetOwner(process),
                    AgentPort = kind == OneCProcessKind.ServerAgent
                        ? port ?? firstListeningPort ?? OneCServerAgentDefaults.AgentPort
                        : null,
                    ClusterPort = kind switch
                    {
                        OneCProcessKind.ServerAgent => GetInt32Option(arguments, "regport"),
                        OneCProcessKind.ClusterManager => port ?? firstListeningPort,
                        _ => null
                    },
                    WorkerPort = kind == OneCProcessKind.WorkerProcess
                        ? firstListeningPort ?? port
                        : null,
                    AdministrationServerPort = kind == OneCProcessKind.AdministrationServer
                        ? port ?? firstListeningPort
                        : null,
                    DebugServerPort = GetDebugServerPort(kind, arguments, port, firstListeningPort),
                    RepositoryPort = kind == OneCProcessKind.RepositoryServer
                        ? port ?? firstListeningPort
                        : null,
                    StandalonePort = kind == OneCProcessKind.StandaloneServer
                        ? GetInt32Option(arguments, "http-port") ?? port ?? firstListeningPort
                        : null,
                    ListeningPorts = listeningPorts,
                    PortRange = kind == OneCProcessKind.ServerAgent
                        ? OneCServiceCommandLineParser.GetOptionValue(arguments, "range")
                        : null,
                    WorkingSetBytes = workingSetBytes,
                    CpuTime = cpuTime,
                    CpuUsagePercent = cpuUsagePercent,
                    StartedAtUtc = startedAtUtc,
                    SampledAtUtc = sampledAtUtc,
                    DataDirectory = OneCServiceCommandLineParser.GetOptionValue(arguments, "d"),
                    RawCommandLine = rawCommandLine
                });
            }
        }

        lock (cpuSampleSync)
        {
            previousCpuSamples.Clear();
            foreach (var pair in currentSamples)
            {
                previousCpuSamples[pair.Key] = pair.Value;
            }
        }

        return processes
            .OrderBy(static process => process.Kind)
            .ThenBy(static process => process.Version, OneCPlatformVersionComparer.Instance)
            .ThenBy(static process => process.ProcessId)
            .ToList();
    }

    private double? ComputeCpuUsage(uint processId, TimeSpan currentCpu, DateTimeOffset sampledAtUtc, DateTimeOffset? startedAtUtc)
    {
        CpuSample previous;
        lock (cpuSampleSync)
        {
            if (!previousCpuSamples.TryGetValue(processId, out previous))
                return null;
        }

        if (previous.StartedAtUtc is { } prevStart && startedAtUtc is { } curStart
            && Math.Abs((curStart - prevStart).TotalSeconds) > 1.0)
        {
            return null;
        }

        var wallDeltaMs = (sampledAtUtc - previous.SampledAtUtc).TotalMilliseconds;
        var cpuDeltaMs = (currentCpu - previous.CpuTime).TotalMilliseconds;
        if (wallDeltaMs < 50 || cpuDeltaMs < 0)
            return null;

        var processorCount = Math.Max(1, Environment.ProcessorCount);
        return Math.Clamp(cpuDeltaMs / (wallDeltaMs * processorCount) * 100.0, 0.0, 100.0);
    }

    [SupportedOSPlatform("windows")]
    private static string? GetString(ManagementBaseObject process, string propertyName)
    {
        try { return process[propertyName]?.ToString(); }
        catch (Exception exception) when (IsExpectedWmiAccessException(exception)) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static uint? GetUInt32(ManagementBaseObject process, string propertyName)
    {
        try
        {
            return process[propertyName] switch
            {
                uint value => value,
                int value when value >= 0 => (uint)value,
                IConvertible value => Convert.ToUInt32(value),
                _ => null
            };
        }
        catch (Exception exception) when (IsExpectedWmiAccessException(exception) || exception is FormatException or OverflowException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static ulong? GetUInt64(ManagementBaseObject process, string propertyName)
    {
        try
        {
            return process[propertyName] switch
            {
                ulong value => value,
                long value when value >= 0 => (ulong)value,
                IConvertible value => Convert.ToUInt64(value),
                _ => null
            };
        }
        catch (Exception exception) when (IsExpectedWmiAccessException(exception) || exception is FormatException or OverflowException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static long? GetInt64(ManagementBaseObject process, string propertyName)
    {
        var value = GetUInt64(process, propertyName);
        return value is null ? null : (long)Math.Min((ulong)long.MaxValue, value.Value);
    }

    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? GetCreationDateUtc(ManagementBaseObject process)
    {
        var raw = GetString(process, "CreationDate");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            return new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(raw)).ToUniversalTime();
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? GetOwner(ManagementObject process)
    {
        try
        {
            object[] ownerInfo = [string.Empty, string.Empty];
            var result = Convert.ToUInt32(process.InvokeMethod("GetOwner", ownerInfo));
            if (result != 0)
            {
                return null;
            }

            var user = ownerInfo[0]?.ToString();
            var domain = ownerInfo[1]?.ToString();
            return string.IsNullOrWhiteSpace(domain) ? user : $@"{domain}\{user}";
        }
        catch (Exception exception) when (exception is ManagementException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsExpectedWmiAccessException(Exception exception)
    {
        return exception is ManagementException
            or InvalidOperationException
            or UnauthorizedAccessException
            or NotSupportedException;
    }

    private static int? GetInt32Option(string arguments, string optionName)
    {
        return int.TryParse(OneCServiceCommandLineParser.GetOptionValue(arguments, optionName), out var value)
            ? value
            : null;
    }

    private static int? GetDebugServerPort(OneCProcessKind kind, string arguments, int? port, int? firstListeningPort)
    {
        var ragentDebugPort = GetInt32Option(arguments, "debugserverport");
        if (ragentDebugPort is not null)
        {
            return ragentDebugPort;
        }

        return kind == OneCProcessKind.DebugServer ? port ?? firstListeningPort : null;
    }

    private static IReadOnlyDictionary<uint, IReadOnlyList<int>> GetListeningTcpPortsByProcessId()
    {
        var portsByProcessId = new Dictionary<uint, List<int>>();
        CollectListeningPorts(portsByProcessId, AddressFamilyInterNetwork, isIpv6: false);
        CollectListeningPorts(portsByProcessId, AddressFamilyInterNetworkV6, isIpv6: true);
        return portsByProcessId.ToDictionary(
            static pair => pair.Key,
            static pair => (IReadOnlyList<int>)pair.Value.Order().ToList());
    }

    private static void CollectListeningPorts(Dictionary<uint, List<int>> portsByProcessId, int addressFamily, bool isIpv6)
    {
        var bufferLength = 0;
        var result = GetExtendedTcpTable(
            IntPtr.Zero,
            ref bufferLength,
            sort: true,
            ipVersion: addressFamily,
            tblClass: TcpTableClass.OwnerPidListener);

        if (result != ErrorInsufficientBuffer || bufferLength <= 0)
            return;

        var buffer = Marshal.AllocHGlobal(bufferLength);
        try
        {
            result = GetExtendedTcpTable(
                buffer,
                ref bufferLength,
                sort: true,
                ipVersion: addressFamily,
                tblClass: TcpTableClass.OwnerPidListener);

            if (result != 0)
                return;

            var rowCount = Marshal.ReadInt32(buffer);
            var rowPointer = IntPtr.Add(buffer, sizeof(int));
            var rowSize = isIpv6 ? Marshal.SizeOf<Tcp6RowOwnerPid>() : Marshal.SizeOf<TcpRowOwnerPid>();

            for (var index = 0; index < rowCount; index++)
            {
                uint owningPid;
                uint localPort;
                if (isIpv6)
                {
                    var row = Marshal.PtrToStructure<Tcp6RowOwnerPid>(rowPointer);
                    owningPid = row.OwningPid;
                    localPort = row.LocalPort;
                }
                else
                {
                    var row = Marshal.PtrToStructure<TcpRowOwnerPid>(rowPointer);
                    owningPid = row.OwningPid;
                    localPort = row.LocalPort;
                }

                var port = ConvertNetworkPort(localPort);
                if (port > 0)
                {
                    if (!portsByProcessId.TryGetValue(owningPid, out var ports))
                    {
                        ports = [];
                        portsByProcessId[owningPid] = ports;
                    }

                    if (!ports.Contains(port))
                    {
                        ports.Add(port);
                    }
                }

                rowPointer = IntPtr.Add(rowPointer, rowSize);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static int ConvertNetworkPort(uint value)
    {
        var bytes = BitConverter.GetBytes(value);
        return (bytes[0] << 8) | bytes[1];
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr tcpTable,
        ref int tcpTableLength,
        bool sort,
        int ipVersion,
        TcpTableClass tblClass,
        uint reserved = 0);

    private enum TcpTableClass
    {
        OwnerPidListener = 3
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct TcpRowOwnerPid
    {
        public readonly uint State;
        public readonly uint LocalAddress;
        public readonly uint LocalPort;
        public readonly uint RemoteAddress;
        public readonly uint RemotePort;
        public readonly uint OwningPid;
    }

    // Matches Win32 MIB_TCP6ROW_OWNER_PID (56 bytes: LocalAddr[16], LocalScopeId, LocalPort, RemoteAddr[16], RemoteScopeId, RemotePort, State, OwningPid).
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Tcp6RowOwnerPid
    {
        private readonly ulong LocalAddressLow;
        private readonly ulong LocalAddressHigh;
        public readonly uint LocalScopeId;
        public readonly uint LocalPort;
        private readonly ulong RemoteAddressLow;
        private readonly ulong RemoteAddressHigh;
        public readonly uint RemoteScopeId;
        public readonly uint RemotePort;
        public readonly uint State;
        public readonly uint OwningPid;
    }
}
