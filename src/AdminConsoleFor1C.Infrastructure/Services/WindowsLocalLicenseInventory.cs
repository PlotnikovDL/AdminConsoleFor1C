using System.Management;
using System.Runtime.Versioning;
using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class WindowsLocalLicenseInventory : IOneCLocalLicenseInventory
{
    public const string DefaultAccBaseUrl = "http://127.0.0.1:1947";
    public const string HaspServiceName = "hasplms";
    private const long MaxLicenseFileBytes = 256 * 1024;
    private const int MaxAccResponseBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan DefaultAccTimeout = TimeSpan.FromSeconds(3);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly Func<IReadOnlyList<string>>? additionalDirectoriesProvider;
    private readonly Func<IReadOnlyList<string>>? licenseDirectoriesOverride;
    private readonly Func<OneCHaspServiceState> serviceStateProvider;
    private readonly Func<IReadOnlyList<OneCHaspPnpDeviceInfo>> pnpDevicesProvider;
    private readonly HttpClient httpClient;
    private readonly string accBaseUrl;
    private readonly TimeSpan accTimeout;
    private readonly Action<string>? warningLogger;
    private readonly Func<DateTimeOffset> clock;

    [SupportedOSPlatform("windows")]
    public WindowsLocalLicenseInventory(
        Func<IReadOnlyList<string>>? additionalDirectoriesProvider = null,
        Action<string>? warningLogger = null)
        : this(
            additionalDirectoriesProvider,
            licenseDirectoriesOverride: null,
            serviceStateProvider: QueryHaspServiceStateWindows,
            pnpDevicesProvider: QueryHaspPnpDevicesWindows,
            httpClient: null,
            accBaseUrl: DefaultAccBaseUrl,
            accTimeout: DefaultAccTimeout,
            warningLogger: warningLogger,
            clock: null)
    {
    }

    internal WindowsLocalLicenseInventory(
        Func<IReadOnlyList<string>>? additionalDirectoriesProvider,
        Func<IReadOnlyList<string>>? licenseDirectoriesOverride,
        Func<OneCHaspServiceState> serviceStateProvider,
        Func<IReadOnlyList<OneCHaspPnpDeviceInfo>> pnpDevicesProvider,
        HttpClient? httpClient = null,
        string? accBaseUrl = null,
        TimeSpan? accTimeout = null,
        Action<string>? warningLogger = null,
        Func<DateTimeOffset>? clock = null)
    {
        this.additionalDirectoriesProvider = additionalDirectoriesProvider;
        this.licenseDirectoriesOverride = licenseDirectoriesOverride;
        this.serviceStateProvider = serviceStateProvider ?? throw new ArgumentNullException(nameof(serviceStateProvider));
        this.pnpDevicesProvider = pnpDevicesProvider ?? throw new ArgumentNullException(nameof(pnpDevicesProvider));
        this.httpClient = httpClient ?? SharedHttpClient;
        this.accBaseUrl = string.IsNullOrWhiteSpace(accBaseUrl)
            ? DefaultAccBaseUrl
            : accBaseUrl.Trim().TrimEnd('/');
        this.accTimeout = accTimeout is { Ticks: > 0 } timeout ? timeout : DefaultAccTimeout;
        this.warningLogger = warningLogger;
        this.clock = clock ?? (() => DateTimeOffset.Now);
    }

    public async Task<OneCLocalLicenseInventorySnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var softwareTask = Task.Run(() => ReadSoftwareLicenses(cancellationToken), cancellationToken);
        var pnpTask = Task.Run(() => ReadPnpDevices(cancellationToken), cancellationToken);
        var serviceTask = Task.Run(ReadServiceState, cancellationToken);

        await Task.WhenAll(softwareTask, pnpTask, serviceTask).ConfigureAwait(false);

        var (softwareLicenses, skippedFiles) = softwareTask.Result;
        var pnpDevices = pnpTask.Result;
        var serviceState = serviceTask.Result;

        var accReachable = false;
        var accFeaturesOk = true;
        string? accError = null;
        IReadOnlyList<OneCHaspDeviceInfo> devices = [];
        IReadOnlyList<OneCHaspFeatureInfo> features = [];

        if (serviceState == OneCHaspServiceState.Running)
        {
            (accReachable, accFeaturesOk, accError, devices, features) = await ReadSentinelAccAsync(cancellationToken).ConfigureAwait(false);
        }

        var warnings = BuildWarnings(serviceState, accReachable, accFeaturesOk, devices, pnpDevices, skippedFiles);
        return new OneCLocalLicenseInventorySnapshot(
            softwareLicenses,
            serviceState,
            accReachable,
            accError,
            devices,
            features,
            pnpDevices,
            warnings,
            clock());
    }

    public static IReadOnlyList<string> GetCandidateLicenseDirectories(IReadOnlyList<string>? additionalPlatformDirectories)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void TryAdd(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            var full = GetFullPath(path.Trim().Trim('"').Trim());
            if (string.IsNullOrWhiteSpace(full))
                return;
            full = TrimTrailingSeparator(full);
            if (seen.Add(full))
                result.Add(full);
        }

        var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(commonAppData))
            TryAdd(Path.Combine(commonAppData, "1C", "licenses"));
        TryAdd(@"C:\ProgramData\1C\licenses");

        var programRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetEnvironmentVariable("ProgramW6432"),
            @"C:\Program Files",
            @"C:\Program Files (x86)"
        })
        {
            if (!string.IsNullOrWhiteSpace(root))
                programRoots.Add(TrimTrailingSeparator(GetFullPath(root)));
        }

        foreach (var root in programRoots)
            TryAdd(Path.Combine(root, "1cv8", "conf"));

        if (additionalPlatformDirectories is not null)
        {
            foreach (var raw in additionalPlatformDirectories)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                var full = TrimTrailingSeparator(GetFullPath(raw.Trim().Trim('"').Trim()));
                if (string.IsNullOrWhiteSpace(full))
                    continue;

                if (string.Equals(Path.GetFileName(full), "conf", StringComparison.OrdinalIgnoreCase))
                    TryAdd(full);
                TryAdd(Path.Combine(full, "conf"));

                foreach (var child in SafeEnumerateDirectories(full))
                    TryAdd(Path.Combine(child, "conf"));
            }
        }

        return result;
    }

    private (IReadOnlyList<OneCLocalSoftwareLicenseInfo> Licenses, int SkippedFiles) ReadSoftwareLicenses(CancellationToken cancellationToken)
    {
        var directories = GetLicenseDirectories();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var licenses = new List<OneCLocalSoftwareLicenseInfo>();
        var skipped = 0;

        foreach (var rawDirectory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = TrimTrailingSeparator(GetFullPath(rawDirectory));
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                continue;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.lic", SearchOption.TopDirectoryOnly).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                LogWarning($"Cannot enumerate license directory '{directory}': {ex.Message}");
                continue;
            }

            foreach (var file in files.OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!file.EndsWith(".lic", StringComparison.OrdinalIgnoreCase))
                    continue;
                var canonical = GetFullPath(file);
                if (!seenFiles.Add(canonical))
                    continue;

                if (!TryReadLicenseFileText(canonical, out var content, out var error))
                {
                    skipped++;
                    LogWarning($"Skipping unreadable .lic file in '{directory}': {error}");
                    continue;
                }

                if (!OneCSoftwareLicenseParser.TryParse(canonical, content, out var parsed))
                {
                    skipped++;
                    LogWarning($"Skipping unrecognized or empty .lic file in '{directory}'.");
                    continue;
                }

                licenses.Add(parsed);
            }
        }

        return (licenses, skipped);
    }

    private IReadOnlyList<string> GetLicenseDirectories()
    {
        if (licenseDirectoriesOverride is not null)
            return licenseDirectoriesOverride() ?? [];

        IReadOnlyList<string>? extra = null;
        try
        {
            extra = additionalDirectoriesProvider?.Invoke();
        }
        catch (Exception ex)
        {
            LogWarning($"Failed to resolve additional platform directories: {ex.Message}");
        }

        return GetCandidateLicenseDirectories(extra);
    }

    private static bool TryReadLicenseFileText(string path, out string? content, out string? error)
    {
        content = null;
        error = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                error = "file no longer exists";
                return false;
            }

            if (info.Length == 0)
            {
                error = "file is empty";
                return false;
            }

            if (info.Length > MaxLicenseFileBytes)
            {
                error = $"file size ({info.Length} bytes) exceeds limit";
                return false;
            }

            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length == 0)
                {
                    error = "file is empty";
                    return false;
                }

                if (stream.Length > MaxLicenseFileBytes)
                {
                    error = $"file size ({stream.Length} bytes) exceeds limit";
                    return false;
                }

                bytes = new byte[(int)stream.Length];
                var readTotal = 0;
                while (readTotal < bytes.Length)
                {
                    var read = stream.Read(bytes, readTotal, bytes.Length - readTotal);
                    if (read == 0)
                        break;
                    readTotal += read;
                }
                if (readTotal != bytes.Length)
                    Array.Resize(ref bytes, readTotal);
            }
            content = DecodeText(bytes);
            if (content is null)
            {
                error = "unsupported or corrupted text encoding";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Do not interpolate ex.Message because .NET includes the full .lic file path in it.
            error = "access denied";
            return false;
        }
        catch (IOException ex)
        {
            error = $"I/O error (0x{ex.HResult:X8})";
            return false;
        }
    }

    private static string? DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return TryDecode(StrictUtf8, bytes.AsSpan(3));
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return TryDecode(new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true), bytes.AsSpan(2));
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return TryDecode(new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true), bytes.AsSpan(2));

        if (bytes.Contains((byte)0))
            return null;

        return TryDecode(StrictUtf8, bytes);
    }

    private static string? TryDecode(Encoding encoding, ReadOnlySpan<byte> span)
    {
        try
        {
            return encoding.GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private async Task<(bool Reachable, bool FeaturesOk, string? Error, IReadOnlyList<OneCHaspDeviceInfo> Devices, IReadOnlyList<OneCHaspFeatureInfo> Features)>
        ReadSentinelAccAsync(CancellationToken cancellationToken)
    {
        var devResult = await FetchAccEndpointAsync("/_int_/tab_dev.html", cancellationToken).ConfigureAwait(false);
        if (!devResult.Success)
        {
            LogWarning($"Sentinel ACC devices endpoint unavailable: {devResult.Error}");
            return (false, false, devResult.Error, [], []);
        }

        if (!SentinelLdkJsonParser.TryParseDevices(devResult.Body, out var devices))
        {
            LogWarning("Sentinel ACC returned invalid payload for tab_dev.html.");
            return (false, false, "Некорректный ответ Sentinel ACC.", [], []);
        }

        if (devices.Count == 0)
            return (true, true, null, devices, []);

        IReadOnlyList<OneCHaspFeatureInfo> features = [];
        var featuresOk = false;
        var featResult = await FetchAccEndpointAsync("/_int_/tab_feat.html", cancellationToken).ConfigureAwait(false);
        if (featResult.Success)
        {
            if (SentinelLdkJsonParser.TryParseFeatures(featResult.Body, out features))
                featuresOk = true;
            else
                LogWarning("Sentinel ACC returned invalid payload for tab_feat.html.");
        }
        else
        {
            LogWarning($"Sentinel ACC features endpoint unavailable: {featResult.Error}");
        }

        return (true, featuresOk, null, devices, features);
    }

    private async Task<(bool Success, string? Body, string? Error)> FetchAccEndpointAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(accTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{accBaseUrl}{relativePath}");
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return (false, null, $"HTTP {(int)response.StatusCode}");

            if (response.Content.Headers.ContentLength is { } contentLength && contentLength > MaxAccResponseBytes)
                return (false, null, "ответ Sentinel ACC превышает допустимый размер");

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            while (true)
            {
                var read = await stream.ReadAsync(chunk, timeoutCts.Token).ConfigureAwait(false);
                if (read == 0)
                    break;
                if (buffer.Length + read > MaxAccResponseBytes)
                    return (false, null, "ответ Sentinel ACC превышает допустимый размер");
                buffer.Write(chunk, 0, read);
            }

            var body = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            return (true, body, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (false, null, "превышено время ожидания");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // HttpIOException on mid-stream resets inherits from IOException rather than HttpRequestException in .NET 8+.
            return (false, null, ex.Message);
        }
    }

    private OneCHaspServiceState ReadServiceState()
    {
        try
        {
            return serviceStateProvider();
        }
        catch (Exception ex)
        {
            LogWarning($"Failed to query '{HaspServiceName}' service state: {ex.Message}");
            return OneCHaspServiceState.Unknown;
        }
    }

    private IReadOnlyList<OneCHaspPnpDeviceInfo> ReadPnpDevices(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var raw = pnpDevicesProvider() ?? [];
            return SentinelLdkJsonParser.CollapsePnpDevices(raw);
        }
        catch (Exception ex)
        {
            LogWarning($"Failed to query Windows PnP devices for HASP: {ex.Message}");
            return [];
        }
    }

    private static IReadOnlyList<string> BuildWarnings(
        OneCHaspServiceState serviceState,
        bool accReachable,
        bool accFeaturesOk,
        IReadOnlyList<OneCHaspDeviceInfo> devices,
        IReadOnlyList<OneCHaspPnpDeviceInfo> pnpDevices,
        int skippedFiles)
    {
        var warnings = new List<string>();
        var hasPnp = pnpDevices.Count > 0;
        var hasLocalAcc = devices.Any(static d => d.IsLocal);

        if (hasPnp)
        {
            switch (serviceState)
            {
                case OneCHaspServiceState.Disabled:
                    warnings.Add("Обнаружен USB-ключ HASP, но служба hasplms (Sentinel LDK License Manager) отключена. Подробные сведения, ёмкость и занятость ключа недоступны.");
                    break;
                case OneCHaspServiceState.Stopped:
                    warnings.Add("Обнаружен USB-ключ HASP, но служба hasplms (Sentinel LDK License Manager) остановлена. Подробные сведения, ёмкость и занятость ключа недоступны.");
                    break;
                case OneCHaspServiceState.NotInstalled:
                    warnings.Add("Обнаружен USB-ключ HASP, но служба hasplms (Sentinel LDK License Manager) не установлена. Ёмкость и занятость ключа недоступны.");
                    break;
                case OneCHaspServiceState.Running when !accReachable:
                    warnings.Add("Обнаружен USB-ключ HASP, но Sentinel Admin Control Center не отвечает на 127.0.0.1:1947. Ключ показан по данным Windows PnP без ёмкости и занятости.");
                    break;
                case OneCHaspServiceState.Running when !hasLocalAcc:
                    warnings.Add("Обнаружен USB-ключ HASP в Windows (PnP), но служба hasplms не возвращает локальные ключи. Показана базовая запись без ёмкости.");
                    break;
                case OneCHaspServiceState.Unknown:
                    warnings.Add("Обнаружен USB-ключ HASP, но не удалось определить состояние службы hasplms. Показана базовая запись без ёмкости.");
                    break;
            }
        }
        else if (serviceState == OneCHaspServiceState.Running && !accReachable)
        {
            warnings.Add("Служба hasplms запущена, но Sentinel Admin Control Center не отвечает на 127.0.0.1:1947. Сведения о ключах HASP недоступны.");
        }

        if (serviceState == OneCHaspServiceState.Running && accReachable && devices.Count > 0 && !accFeaturesOk)
        {
            warnings.Add("Sentinel Admin Control Center не вернул список функций (tab_feat.html). Ёмкость и занятость ключей HASP недоступны.");
        }

        if (skippedFiles > 0)
        {
            warnings.Add($"Пропущено нечитаемых или нераспознанных файлов программных лицензий (.lic): {skippedFiles}. Подробности записаны в журнал.");
        }

        return warnings;
    }

    [SupportedOSPlatform("windows")]
    private static OneCHaspServiceState QueryHaspServiceStateWindows()
    {
        using var searcher = new ManagementObjectSearcher(
            "root\\CIMV2",
            $"SELECT State, StartMode FROM Win32_Service WHERE Name = '{HaspServiceName}'");
        using var results = searcher.Get();
        foreach (ManagementObject service in results)
        {
            using (service)
            {
                var state = service["State"]?.ToString();
                var startMode = service["StartMode"]?.ToString();
                if (string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase))
                    return OneCHaspServiceState.Running;
                if (string.Equals(startMode, "Disabled", StringComparison.OrdinalIgnoreCase))
                    return OneCHaspServiceState.Disabled;
                return OneCHaspServiceState.Stopped;
            }
        }

        return OneCHaspServiceState.NotInstalled;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<OneCHaspPnpDeviceInfo> QueryHaspPnpDevicesWindows()
    {
        var devices = new List<OneCHaspPnpDeviceInfo>();
        using var searcher = new ManagementObjectSearcher(
            "root\\CIMV2",
            "SELECT Name, Status, Service, PNPDeviceID, Manufacturer, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Status = 'OK' AND (Name LIKE '%Sentinel%' OR Name LIKE '%HASP%' OR Name LIKE '%Aladdin%' OR Service = 'aksusb' OR Service = 'akshasp' OR Service = 'akshhl')");
        using var results = searcher.Get();
        foreach (ManagementObject entity in results)
        {
            using (entity)
            {
                if (entity["ConfigManagerErrorCode"] is uint err && err != 0)
                    continue;

                var name = entity["Name"]?.ToString();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                devices.Add(new OneCHaspPnpDeviceInfo
                {
                    Name = name,
                    Status = entity["Status"]?.ToString(),
                    Service = entity["Service"]?.ToString(),
                    Manufacturer = entity["Manufacturer"]?.ToString(),
                    InstanceKey = entity["PNPDeviceID"]?.ToString()
                });
            }
        }

        return devices;
    }

    private void LogWarning(string message)
    {
        try
        {
            warningLogger?.Invoke(message);
        }
        catch (Exception)
        {
        }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        // Bypass system HTTP proxy when querying loopback Sentinel Admin Control Center.
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.EnumerateDirectories(root) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private static string GetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static string TrimTrailingSeparator(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        if (trimmed.Length == 2 && trimmed[1] == ':')
            return trimmed + Path.DirectorySeparatorChar;
        return trimmed.Length == 0 ? path : trimmed;
    }
}
