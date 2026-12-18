using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class GitHubAppUpdater : IAppUpdater
{
    public const string DefaultAllowedDownloadUrlPrefix = "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/";
    private const string UninstallRegistrySubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PlotnikovDL.AdminConsoleFor1C_is1";
    private const string PendingErrorFileName = "last-update-error.txt";
    private const string ManifestsFolderName = "manifests";
    private const string StagingPrefix = "staging-";
    private const int ErrorCancelledWin32 = 1223;
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const int MaxRedirects = 5;
    private const long MaxPackageSizeBytes = 512L * 1024 * 1024;
    private const int MaxChecksumFileBytes = 16 * 1024;
    private const long MaxExtractedTotalBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxExtractedEntries = 10_000;
    private static readonly TimeSpan StaleTempAge = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DefaultChecksumTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DefaultDownloadTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ProgressReportInterval = TimeSpan.FromMilliseconds(100);
    private static readonly HashSet<string> DefaultAllowedRedirectHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "release-assets.githubusercontent.com",
        "objects.githubusercontent.com",
        "github-releases.githubusercontent.com"
    };

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly HttpClient httpClient;
    private readonly string allowedDownloadUrlPrefix;
    private readonly string? allowedInitialHost;
    private readonly HashSet<string> allowedRedirectHosts;
    private readonly string userAgentVersion;
    private readonly Action<string>? onWarning;
    private readonly Func<ProcessStartInfo, Process?> processStarter;
    private readonly Func<int> currentProcessIdProvider;
    private readonly long maxExtractedTotalBytes;
    private readonly long maxPackageSizeBytes;
    private readonly TimeSpan checksumTimeout;
    private readonly TimeSpan downloadTimeout;
    private readonly ConcurrentDictionary<string, byte> activePaths = new(StringComparer.OrdinalIgnoreCase);
    private string? lastPreparedStagingDir;

    public GitHubAppUpdater(
        string? applicationDirectory = null,
        string? updatesDirectory = null,
        HttpClient? httpClient = null,
        string allowedDownloadUrlPrefix = DefaultAllowedDownloadUrlPrefix,
        IEnumerable<string>? allowedRedirectHosts = null,
        string userAgentVersion = "1.0",
        AppInstallKind? installKindOverride = null,
        Action<string>? onWarning = null)
        : this(
            applicationDirectory,
            updatesDirectory,
            httpClient,
            allowedDownloadUrlPrefix,
            allowedRedirectHosts,
            userAgentVersion,
            installKindOverride,
            onWarning,
            processStarter: null,
            currentProcessIdProvider: null,
            maxPackageSizeBytes: MaxPackageSizeBytes,
            maxExtractedTotalBytes: MaxExtractedTotalBytes)
    {
    }

    internal GitHubAppUpdater(
        string? applicationDirectory,
        string? updatesDirectory,
        HttpClient? httpClient,
        string allowedDownloadUrlPrefix,
        IEnumerable<string>? allowedRedirectHosts,
        string userAgentVersion,
        AppInstallKind? installKindOverride,
        Action<string>? onWarning,
        Func<ProcessStartInfo, Process?>? processStarter,
        Func<int>? currentProcessIdProvider,
        long maxPackageSizeBytes,
        long maxExtractedTotalBytes,
        TimeSpan? checksumTimeout = null,
        TimeSpan? downloadTimeout = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(applicationDirectory)
            ? AppContext.BaseDirectory
            : applicationDirectory;
        ApplicationDirectory = PortableUpdateApplier.NormalizeDirectoryPath(baseDir, nameof(applicationDirectory));
        UpdatesDirectory = string.IsNullOrWhiteSpace(updatesDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AdminConsoleFor1C",
                "Updates")
            : Path.GetFullPath(updatesDirectory);

        this.httpClient = httpClient ?? SharedHttpClient;
        var rawPrefix = string.IsNullOrWhiteSpace(allowedDownloadUrlPrefix)
            ? DefaultAllowedDownloadUrlPrefix
            : allowedDownloadUrlPrefix.Trim();
        this.allowedDownloadUrlPrefix = rawPrefix.TrimEnd('/') + "/";
        this.allowedInitialHost = Uri.TryCreate(this.allowedDownloadUrlPrefix, UriKind.Absolute, out var prefixUri)
            ? prefixUri.Host
            : null;
        this.allowedRedirectHosts = allowedRedirectHosts is null
            ? DefaultAllowedRedirectHosts
            : new HashSet<string>(allowedRedirectHosts, StringComparer.OrdinalIgnoreCase);
        this.userAgentVersion = SanitizeUserAgentVersion(userAgentVersion);
        this.onWarning = onWarning;
        this.processStarter = processStarter ?? Process.Start;
        this.currentProcessIdProvider = currentProcessIdProvider ?? (() => Environment.ProcessId);
        this.maxPackageSizeBytes = maxPackageSizeBytes;
        this.maxExtractedTotalBytes = maxExtractedTotalBytes;
        this.checksumTimeout = checksumTimeout ?? DefaultChecksumTimeout;
        this.downloadTimeout = downloadTimeout ?? DefaultDownloadTimeout;
        InstallKind = installKindOverride ?? DetectInstallKind(ApplicationDirectory);
    }

    public AppInstallKind InstallKind { get; }
    public string ApplicationDirectory { get; }
    public string UpdatesDirectory { get; }

    internal static AppInstallKind DetectInstallKind(
        string? baseDirectory,
        Func<bool>? isPackagedProvider = null,
        Func<string?>? registryInstallLocationProvider = null)
    {
        var checkPackaged = isPackagedProvider ?? IsCurrentProcessPackaged;
        if (checkPackaged())
            return AppInstallKind.Packaged;

        if (string.IsNullOrWhiteSpace(baseDirectory))
            return AppInstallKind.Unknown;

        string normalized;
        try
        {
            normalized = PortableUpdateApplier.NormalizeDirectoryPath(baseDirectory, nameof(baseDirectory));
        }
        catch (Exception)
        {
            return AppInstallKind.Unknown;
        }

        if (!Directory.Exists(normalized))
            return AppInstallKind.Unknown;

        if (File.Exists(Path.Combine(normalized, "unins000.exe"))
            && File.Exists(Path.Combine(normalized, "unins000.dat")))
        {
            return AppInstallKind.Installer;
        }

        var readRegistry = registryInstallLocationProvider ?? TryReadInnoInstallLocation;
        var installLocation = readRegistry();
        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            try
            {
                var normalizedInstall = PortableUpdateApplier.NormalizeDirectoryPath(installLocation, nameof(installLocation));
                if (string.Equals(normalized, normalizedInstall, StringComparison.OrdinalIgnoreCase))
                    return AppInstallKind.Installer;
            }
            catch (Exception)
            {
            }
        }

        return AppInstallKind.Portable;
    }

    public void CleanupStaleUpdates(Version? currentVersion)
    {
        var cutoff = DateTime.UtcNow - StaleTempAge;

        if (Directory.Exists(UpdatesDirectory))
        {
            try
            {
                foreach (var file in Directory.GetFiles(UpdatesDirectory))
                {
                    var name = Path.GetFileName(file);
                    if (string.Equals(name, PendingErrorFileName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (activePaths.ContainsKey(Path.GetFullPath(file)))
                        continue;

                    if ((name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(file) <= cutoff)
                        || IsObsoleteCachedPackage(name, currentVersion))
                    {
                        TryDeleteFile(file);
                    }
                }

                var currentBase = PortableUpdateApplier.NormalizeDirectoryPath(AppContext.BaseDirectory, nameof(AppContext.BaseDirectory));
                foreach (var dir in Directory.GetDirectories(UpdatesDirectory))
                {
                    var name = Path.GetFileName(dir);
                    if (!name.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var normalizedDir = PortableUpdateApplier.NormalizeDirectoryPath(dir, nameof(dir));
                    if (activePaths.ContainsKey(normalizedDir)
                        || string.Equals(currentBase, normalizedDir, StringComparison.OrdinalIgnoreCase)
                        || PortableUpdateApplier.IsSubPathOf(currentBase, normalizedDir))
                    {
                        continue;
                    }

                    if (IsObsoleteStagingDirectory(name, currentVersion) || Directory.GetLastWriteTimeUtc(dir) <= cutoff)
                        TryDeleteDirectory(dir);
                }
            }
            catch (Exception ex)
            {
                NotifyWarning($"Не удалось очистить каталог обновлений: {ex.Message}");
            }
        }

        if (Directory.Exists(ApplicationDirectory))
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(ApplicationDirectory, PortableUpdateApplier.BackupDirectoryPrefix + "*"))
                {
                    if (Path.Exists(Path.Combine(dir, PortableUpdateApplier.IncompleteRollbackMarkerFileName)))
                        continue;

                    if (Directory.GetLastWriteTimeUtc(dir) <= cutoff)
                        TryDeleteDirectory(dir);
                }
            }
            catch (Exception ex)
            {
                NotifyWarning($"Не удалось очистить резервные копии обновления: {ex.Message}");
            }
        }
    }

    public string? ConsumePendingUpdateError()
    {
        var path = Path.Combine(UpdatesDirectory, PendingErrorFileName);
        if (!File.Exists(path))
            return null;

        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8).Trim();
            TryDeleteFile(path);
            if (text.Length == 0)
                return null;
            return text.Length > 2000 ? text[..2000] + "..." : text;
        }
        catch (Exception ex)
        {
            NotifyWarning($"Не удалось прочитать сообщение об ошибке обновления: {ex.Message}");
            return null;
        }
    }

    public async Task<PreparedAppUpdate> DownloadAndPrepareAsync(
        GitHubReleaseInfo release,
        AppUpdateAssetSelection selection,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(selection);

        if (selection.InstallKind is not (AppInstallKind.Installer or AppInstallKind.Portable))
            throw new InvalidOperationException("Автоматическая установка не поддерживается для этого типа поставки.");

        ValidateInitialDownloadUrl(selection.PackageAsset.DownloadUrl);
        if (selection.ChecksumAsset is not null)
            ValidateInitialDownloadUrl(selection.ChecksumAsset.DownloadUrl);

        if (!selection.CanVerifyChecksum)
            throw new InvalidOperationException("В релизе отсутствует контрольная сумма SHA-256. Автоматическая установка отключена.");

        if (selection.PackageAsset.SizeBytes > maxPackageSizeBytes)
            throw new InvalidOperationException("Размер файла обновления превышает допустимый предел.");

        var safeFileName = Path.GetFileName(selection.PackageAsset.Name.Trim());
        if (string.IsNullOrWhiteSpace(safeFileName)
            || !string.Equals(safeFileName, selection.PackageAsset.Name.Trim(), StringComparison.Ordinal)
            || safeFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidOperationException("Некорректное имя файла обновления в релизе.");
        }

        Directory.CreateDirectory(UpdatesDirectory);

        progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Verifying, 0, null));
        var expectedSha256 = await ResolveExpectedSha256Async(selection, safeFileName, cancellationToken);

        var packagePath = Path.Combine(UpdatesDirectory, safeFileName);
        var reusedCached = false;
        if (File.Exists(packagePath))
        {
            var cachedHash = await ComputeFileSha256Async(packagePath, cancellationToken);
            if (string.Equals(cachedHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                reusedCached = true;
        }

        if (!reusedCached)
        {
            var partPath = Path.GetFullPath(packagePath + "." + Guid.NewGuid().ToString("N") + ".part");
            activePaths.TryAdd(partPath, 0);
            try
            {
                var actualHash = await DownloadFileAndHashAsync(
                    selection.PackageAsset.DownloadUrl,
                    partPath,
                    selection.PackageAsset.SizeBytes > 0 ? selection.PackageAsset.SizeBytes : null,
                    progress,
                    cancellationToken);

                progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Verifying, 0, null));
                if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Контрольная сумма SHA-256 загруженного файла не совпадает. Повторите загрузку позже.");
                }

                File.Move(partPath, packagePath, overwrite: true);
            }
            finally
            {
                activePaths.TryRemove(partPath, out _);
                TryDeleteFile(partPath);
            }
        }

        if (selection.InstallKind == AppInstallKind.Installer)
        {
            return new PreparedAppUpdate(release, AppInstallKind.Installer, packagePath, expectedSha256);
        }

        progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Preparing, 0, null));
        var versionLabel = ReleaseVersionParser.FormatShort(release.Version);
        var stagingDir = PortableUpdateApplier.NormalizeDirectoryPath(
            Path.Combine(UpdatesDirectory, $"{StagingPrefix}{versionLabel}-{Guid.NewGuid():N}"),
            "stagingDir");
        activePaths.TryAdd(stagingDir, 0);
        try
        {
            var stagingFileHashes = await Task.Run(() => ExtractPortableArchiveSafely(packagePath, stagingDir, cancellationToken), cancellationToken);
            var previousStaging = Interlocked.Exchange(ref lastPreparedStagingDir, stagingDir);
            if (!string.IsNullOrWhiteSpace(previousStaging)
                && !string.Equals(previousStaging, stagingDir, StringComparison.OrdinalIgnoreCase))
            {
                activePaths.TryRemove(previousStaging, out _);
                TryDeleteDirectory(previousStaging);
            }

            return new PreparedAppUpdate(
                release,
                AppInstallKind.Portable,
                packagePath,
                expectedSha256,
                stagingDir,
                ApplicationDirectory,
                stagingFileHashes);
        }
        catch
        {
            activePaths.TryRemove(stagingDir, out _);
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    public AppUpdateLaunchResult LaunchPreparedUpdate(PreparedAppUpdate update, bool relaunch = true)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.InstallKind == AppInstallKind.Installer)
            return LaunchInstaller(update, relaunch);
        if (update.InstallKind == AppInstallKind.Portable)
            return LaunchPortableApplier(update, relaunch);

        return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, "Неподдерживаемый режим установки обновления.");
    }

    private AppUpdateLaunchResult LaunchInstaller(PreparedAppUpdate update, bool relaunch)
    {
        if (!File.Exists(update.PackagePath))
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, "Файл установщика не найден. Загрузите обновление повторно.");

        try
        {
            var actualHash = ComputeFileSha256Sync(update.PackagePath);
            if (!string.Equals(actualHash, update.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(update.PackagePath);
                return new AppUpdateLaunchResult(
                    AppUpdateLaunchStatus.Failed,
                    "Файл установщика был изменён после загрузки (SHA-256 не совпадает). Загрузите обновление повторно.");
            }
        }
        catch (Exception ex)
        {
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, $"Не удалось проверить файл установщика: {ex.Message}");
        }

        var args = relaunch
            ? "/SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS /LAUNCHAFTERUPDATE=1"
            : "/SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS";

        var psi = new ProcessStartInfo
        {
            FileName = update.PackagePath,
            Arguments = args,
            WorkingDirectory = Path.GetDirectoryName(update.PackagePath) ?? UpdatesDirectory,
            UseShellExecute = true
        };

        return StartUpdateProcess(psi);
    }

    private AppUpdateLaunchResult LaunchPortableApplier(PreparedAppUpdate update, bool relaunch)
    {
        if (string.IsNullOrWhiteSpace(update.StagingDirectory) || !Directory.Exists(update.StagingDirectory))
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, "Распакованные файлы обновления не найдены. Повторите загрузку.");

        var targetDir = string.IsNullOrWhiteSpace(update.TargetDirectory) ? ApplicationDirectory : update.TargetDirectory;
        var stagedExe = Path.Combine(update.StagingDirectory, PortableUpdateApplier.ExecutableFileName);
        if (!File.Exists(stagedExe) || !PortableUpdateApplier.IsSubPathOf(stagedExe, update.StagingDirectory))
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, $"В каталоге обновления отсутствует {PortableUpdateApplier.ExecutableFileName}.");

        if (update.StagingFileHashes is { Count: > 0 } expectedHashes)
        {
            try
            {
                if (!VerifyStagingDirectoryIntegrity(update.StagingDirectory, expectedHashes))
                {
                    var normalizedStaging = PortableUpdateApplier.NormalizeDirectoryPath(update.StagingDirectory, nameof(update.StagingDirectory));
                    activePaths.TryRemove(normalizedStaging, out _);
                    TryDeleteDirectory(normalizedStaging);
                    return new AppUpdateLaunchResult(
                        AppUpdateLaunchStatus.Failed,
                        "Файлы обновления были изменены или повреждены после распаковки (SHA-256 не совпадает). Загрузите обновление повторно.");
                }
            }
            catch (Exception ex)
            {
                return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, $"Не удалось проверить файлы обновления: {ex.Message}");
            }
        }

        var errorFile = Path.Combine(UpdatesDirectory, PendingErrorFileName);
        var manifestDir = Path.Combine(UpdatesDirectory, ManifestsFolderName);
        var needsElevation = !IsDirectoryWritable(targetDir);

        var argValues = new List<string>
        {
            PortableUpdateApplier.ModeArgument,
            "--parent-pid",
            currentProcessIdProvider().ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--source",
            update.StagingDirectory,
            "--target",
            targetDir,
            "--error-file",
            errorFile,
            "--manifest-dir",
            manifestDir
        };
        if (relaunch)
            argValues.Add("--relaunch");

        ProcessStartInfo psi;
        if (needsElevation)
        {
            psi = new ProcessStartInfo
            {
                FileName = stagedExe,
                Arguments = string.Join(' ', argValues.Select(QuoteWindowsArgument)),
                WorkingDirectory = update.StagingDirectory,
                UseShellExecute = true,
                Verb = "runas"
            };
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = stagedExe,
                WorkingDirectory = update.StagingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in argValues)
                psi.ArgumentList.Add(arg);
        }

        return StartUpdateProcess(psi);
    }

    private AppUpdateLaunchResult StartUpdateProcess(ProcessStartInfo psi)
    {
        try
        {
            using var started = processStarter(psi);
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Launched);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelledWin32)
        {
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.CancelledByUser, "Установка обновления отменена пользователем.");
        }
        catch (Exception ex)
        {
            return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, $"Не удалось запустить установку обновления: {ex.Message}");
        }
    }

    private async Task<string> ResolveExpectedSha256Async(
        AppUpdateAssetSelection selection,
        string expectedFileName,
        CancellationToken cancellationToken)
    {
        string? fromFile = null;
        if (selection.ChecksumAsset is not null)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(checksumTimeout);

            string content;
            try
            {
                using var response = await SendWithValidatedRedirectsAsync(selection.ChecksumAsset.DownloadUrl, timeoutCts.Token);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"Не удалось скачать файл контрольной суммы .sha256 (код {(int)response.StatusCode}).");

                content = await ReadBoundedTextAsync(response.Content, MaxChecksumFileBytes, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Превышено время ожидания загрузки контрольной суммы SHA-256. Проверьте подключение к интернету.");
            }

            if (!Sha256ChecksumParser.TryParseChecksumFile(content, expectedFileName, out var parsedFromFile))
                throw new InvalidOperationException("Не удалось разобрать контрольную сумму SHA-256 из файла .sha256.");

            fromFile = parsedFromFile;
        }

        var fromDigest = selection.ExpectedDigestSha256;
        if (fromFile is not null
            && !string.IsNullOrWhiteSpace(fromDigest)
            && !string.Equals(fromFile, fromDigest, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Контрольная сумма в файле .sha256 не совпадает с метаданными релиза GitHub.");
        }

        return fromFile
            ?? fromDigest
            ?? throw new InvalidOperationException("В релизе отсутствует контрольная сумма SHA-256.");
    }

    private async Task<string> DownloadFileAndHashAsync(
        string url,
        string destinationPath,
        long? fallbackTotalBytes,
        IProgress<AppUpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(downloadTimeout);

        try
        {
            using var response = await SendWithValidatedRedirectsAsync(url, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Не удалось скачать файл обновления (код {(int)response.StatusCode}).");

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > maxPackageSizeBytes)
                throw new InvalidOperationException("Размер файла обновления превышает допустимый предел.");

            var totalBytes = contentLength is > 0 ? contentLength : fallbackTotalBytes;
            await using var sourceStream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
            await using var fileStream = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            var buffer = new byte[81920];
            long totalRead = 0;
            var stopwatch = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;
            progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Downloading, 0, totalBytes));

            while (true)
            {
                var read = await sourceStream.ReadAsync(buffer, timeoutCts.Token);
                if (read == 0)
                    break;

                totalRead += read;
                if (totalRead > maxPackageSizeBytes)
                    throw new InvalidOperationException("Размер загружаемого файла обновления превысил допустимый предел.");

                hasher.AppendData(buffer, 0, read);
                await fileStream.WriteAsync(buffer.AsMemory(0, read), timeoutCts.Token);

                var elapsed = stopwatch.Elapsed;
                if (elapsed - lastReport >= ProgressReportInterval)
                {
                    lastReport = elapsed;
                    progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Downloading, totalRead, totalBytes));
                }
            }

            await fileStream.FlushAsync(timeoutCts.Token);
            progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Downloading, totalRead, totalBytes ?? totalRead));
            return Convert.ToHexStringLower(hasher.GetHashAndReset());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Превышено время ожидания загрузки файла обновления. Проверьте подключение к интернету.");
        }
    }

    private async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(string initialUrl, CancellationToken cancellationToken)
    {
        var currentUri = new Uri(initialUrl, UriKind.Absolute);
        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AdminConsoleFor1C", userAgentVersion));

            var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!IsRedirectStatus(response.StatusCode))
                return response;

            var location = response.Headers.Location;
            response.Dispose();

            if (location is null)
                throw new InvalidOperationException("Сервер вернул перенаправление без адреса назначения.");

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            var isSameHost = allowedInitialHost is not null
                && string.Equals(nextUri.Host, allowedInitialHost, StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(nextUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !nextUri.IsDefaultPort
                || !string.IsNullOrEmpty(nextUri.UserInfo)
                || !allowedRedirectHosts.Contains(nextUri.Host)
                || (isSameHost && !nextUri.AbsoluteUri.StartsWith(allowedDownloadUrlPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Перенаправление загрузки на недоверенный адрес «{nextUri.Host}» заблокировано.");
            }

            currentUri = nextUri;
        }

        throw new InvalidOperationException("Превышено допустимое число перенаправлений при загрузке обновления.");
    }

    private void ValidateInitialDownloadUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !uri.AbsoluteUri.StartsWith(allowedDownloadUrlPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Ссылка на загрузку обновления не принадлежит доверенному репозиторию GitHub.");
        }
    }

    private IReadOnlyDictionary<string, string> ExtractPortableArchiveSafely(string zipPath, string stagingDir, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(stagingDir);
        var normalizedRoot = PortableUpdateApplier.NormalizeDirectoryPath(stagingDir, nameof(stagingDir));

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxExtractedEntries)
            throw new InvalidOperationException("Архив обновления содержит слишком много файлов.");

        var fileHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long totalExtracted = 0;
        var buffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Reject Unix symbolic links if present in archive metadata.
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidOperationException("Архив обновления содержит недопустимую символическую ссылку.");

            var relativeName = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(relativeName) || relativeName.StartsWith('/') || relativeName.Contains(':'))
                throw new InvalidOperationException("Архив обновления содержит некорректный путь файла.");

            var destinationPath = Path.GetFullPath(Path.Combine(normalizedRoot, relativeName));
            if (!PortableUpdateApplier.IsSubPathOf(destinationPath, normalizedRoot)
                && !string.Equals(destinationPath.TrimEnd('\\', '/'), normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Обнаружена попытка распаковки файла за пределы каталога обновления.");
            }

            if (relativeName.EndsWith('/'))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
                Directory.CreateDirectory(parentDir);

            using var entryStream = entry.Open();
            using var outStream = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920);
            using var fileHasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                totalExtracted += read;
                if (totalExtracted > maxExtractedTotalBytes)
                    throw new InvalidOperationException("Распакованный архив обновления превышает допустимый размер.");
                fileHasher.AppendData(buffer, 0, read);
                outStream.Write(buffer, 0, read);
            }

            var normalizedRelative = Path.GetRelativePath(normalizedRoot, destinationPath);
            fileHashes[normalizedRelative] = Convert.ToHexStringLower(fileHasher.GetHashAndReset());
        }

        var exePath = Path.Combine(normalizedRoot, PortableUpdateApplier.ExecutableFileName);
        if (!File.Exists(exePath))
            throw new InvalidOperationException($"Архив обновления не содержит {PortableUpdateApplier.ExecutableFileName} в корне.");

        return fileHashes;
    }

    private static bool VerifyStagingDirectoryIntegrity(string stagingDir, IReadOnlyDictionary<string, string> expectedHashes)
    {
        var normalizedRoot = PortableUpdateApplier.NormalizeDirectoryPath(stagingDir, nameof(stagingDir));
        var actualFiles = Directory.GetFiles(normalizedRoot, "*", SearchOption.AllDirectories);
        if (actualFiles.Length != expectedHashes.Count)
            return false;

        foreach (var file in actualFiles)
        {
            var relative = Path.GetRelativePath(normalizedRoot, file);
            if (!expectedHashes.TryGetValue(relative, out var expectedHash))
                return false;

            var actualHash = ComputeFileSha256Sync(file);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static async Task<string> ReadBoundedTextAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is { } len && len > maxBytes)
            throw new InvalidOperationException("Файл контрольной суммы .sha256 имеет недопустимый размер.");

        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidOperationException("Файл контрольной суммы .sha256 имеет недопустимый размер.");
            ms.Write(buffer, 0, read);
        }

        ms.Position = 0;
        using var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }

    private static string ComputeFileSha256Sync(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool IsObsoleteCachedPackage(string fileName, Version? currentVersion)
    {
        if (currentVersion is null)
            return false;
        if (!fileName.StartsWith("AdminConsoleFor1C-", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!fileName.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)
            && !fileName.EndsWith("-portable.zip", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = fileName["AdminConsoleFor1C-".Length..];
        var dashIndex = remainder.IndexOf('-');
        if (dashIndex <= 0)
            return false;

        return ReleaseVersionParser.TryParse(remainder[..dashIndex], out var packageVersion)
            && ReleaseVersionParser.Compare(packageVersion, currentVersion) <= 0;
    }

    private static bool IsObsoleteStagingDirectory(string directoryName, Version? currentVersion)
    {
        if (currentVersion is null || !directoryName.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var remainder = directoryName[StagingPrefix.Length..];
        var dashIndex = remainder.IndexOf('-');
        if (dashIndex <= 0)
            return false;

        return ReleaseVersionParser.TryParse(remainder[..dashIndex], out var stagedVersion)
            && ReleaseVersionParser.Compare(stagedVersion, currentVersion) <= 0;
    }

    private static bool IsDirectoryWritable(string directory)
    {
        var probe = Path.Combine(directory, ".update-write-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    internal static string QuoteWindowsArgument(string value)
    {
        if (value.Contains('\0') || value.Contains('\r') || value.Contains('\n'))
            throw new ArgumentException("Аргумент командной строки содержит недопустимые управляющие символы.", nameof(value));

        if (value.Length > 0 && value.IndexOfAny([' ', '\t', '"']) < 0)
            return value;

        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        var backslashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                backslashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(ch);
            }
        }
        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    private static bool IsRedirectStatus(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static string SanitizeUserAgentVersion(string value)
    {
        var cleaned = new string((value ?? string.Empty).Where(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_').ToArray());
        return cleaned.Length == 0 ? "1.0" : cleaned;
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                PortableUpdateApplier.ClearReadOnlyAttribute(path);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось удалить временный файл «{Path.GetFileName(path)}»: {ex.Message}");
        }
    }

    private void TryDeleteDirectory(string path)
    {
        if (!PortableUpdateApplier.TryDeleteDirectory(path, out var error) && error is not null)
            NotifyWarning($"Не удалось удалить временный каталог «{Path.GetFileName(path)}»: {error.Message}");
    }

    private void NotifyWarning(string message)
    {
        try { onWarning?.Invoke(message); }
        catch (Exception) { }
    }

    private static bool IsCurrentProcessPackaged()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        return IsCurrentProcessPackagedWindows();
    }

    [SupportedOSPlatform("windows")]
    private static bool IsCurrentProcessPackagedWindows()
    {
        try
        {
            uint length = 0;
            var result = GetCurrentPackageFullName(ref length, null);
            return result is ErrorSuccess or ErrorInsufficientBuffer;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static string? TryReadInnoInstallLocation()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        return TryReadInnoInstallLocationWindows();
    }

    [SupportedOSPlatform("windows")]
    private static string? TryReadInnoInstallLocationWindows()
    {
        const uint rrfRtRegSz = 0x00000002;
        const uint rrfSubkeyWow6464Key = 0x00010000;
        var hkeyLocalMachine = new IntPtr(unchecked((int)0x80000002));
        var flags = rrfRtRegSz | rrfSubkeyWow6464Key;

        uint sizeBytes = 0;
        var status = RegGetValueW(hkeyLocalMachine, UninstallRegistrySubKey, "InstallLocation", flags, out _, null, ref sizeBytes);
        if (status != 0 || sizeBytes <= 2)
            return null;

        var buffer = new char[sizeBytes / 2];
        status = RegGetValueW(hkeyLocalMachine, UninstallRegistrySubKey, "InstallLocation", flags, out _, buffer, ref sizeBytes);
        if (status != 0)
            return null;

        var length = Array.IndexOf(buffer, '\0');
        var value = length >= 0 ? new string(buffer, 0, length) : new string(buffer);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegGetValueW(
        IntPtr hkey,
        string lpSubKey,
        string lpValue,
        uint dwFlags,
        out uint pdwType,
        char[]? pvData,
        ref uint pcbData);
}
