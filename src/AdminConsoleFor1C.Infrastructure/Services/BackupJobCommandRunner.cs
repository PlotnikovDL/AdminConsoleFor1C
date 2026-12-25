using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Diagnostics;
using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Infrastructure.Services;

public static class BackupJobCommandRunner
{
    public const string ModeArgument = BackupTaskSchedulerXmlBuilder.BackupRunModeArgument;

    public const int ExitCodeSuccess = 0;
    public const int ExitCodeFailed = 1;
    public const int ExitCodeInvalidOrSkipped = 2;
    public const int ExitCodeAlreadyRunning = 3;

    public static Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
        => RunAsync(args, dependencies: null, cancellationToken);

    internal static async Task<int> RunAsync(
        string[] args,
        BackupJobRunnerDependencies? dependencies,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        BackupRunCommandOptions options;
        try
        {
            options = ParseArgs(args);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return ExitCodeInvalidOrSkipped;
        }

        if (!OperatingSystem.IsWindows() && dependencies is null)
        {
            Console.Error.WriteLine("Консольный запуск заданий резервного копирования поддерживается только в Windows.");
            return ExitCodeInvalidOrSkipped;
        }

        var mutexName = $"Local\\AdminConsoleFor1C.BackupJob.{options.JobId:N}";
        using var jobMutex = new Mutex(initiallyOwned: false, mutexName);
        var acquired = false;
        try
        {
            try
            {
                acquired = jobMutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
            {
                Console.Error.WriteLine($"Задание {options.JobId:D} уже выполняется другим процессом.");
                return ExitCodeAlreadyRunning;
            }

            using var ownedScope = dependencies is null && OperatingSystem.IsWindows()
                ? CreateDefaultDependencies()
                : null;
            var deps = dependencies ?? ownedScope!.Dependencies;

            return await ExecuteJobCoreAsync(options, deps, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (acquired)
                jobMutex.ReleaseMutex();
        }
    }

    internal static BackupRunCommandOptions ParseArgs(string[] args)
    {
        Guid jobId = Guid.Empty;
        var trigger = "Расписание";
        var force = false;

        for (var i = 0; i < args.Length; i++)
        {
            var flag = args[i];
            if (string.Equals(flag, "--force", StringComparison.OrdinalIgnoreCase))
            {
                force = true;
                continue;
            }

            if (i + 1 >= args.Length)
                throw new ArgumentException($"Не указано значение параметра {flag}.");

            var value = args[++i];
            switch (flag)
            {
                case "--job-id":
                    if (!Guid.TryParse(value, out jobId) || jobId == Guid.Empty)
                        throw new ArgumentException($"Некорректный идентификатор задания --job-id: «{value}».");
                    break;
                case "--trigger":
                    trigger = string.Equals(value, "manual", StringComparison.OrdinalIgnoreCase)
                        ? "Вручную (CLI)"
                        : "Расписание";
                    break;
                default:
                    throw new ArgumentException($"Неизвестный параметр запуска задания: {flag}.");
            }
        }

        if (jobId == Guid.Empty)
            throw new ArgumentException("Не указан обязательный параметр --job-id <guid>.");

        return new BackupRunCommandOptions(jobId, trigger, force);
    }

    private static async Task<int> ExecuteJobCoreAsync(
        BackupRunCommandOptions options,
        BackupJobRunnerDependencies deps,
        CancellationToken cancellationToken)
    {
        var job = deps.JobStore.GetById(options.JobId);
        if (job is null)
        {
            var msg = $"Задание резервного копирования {options.JobId:D} не найдено в «{deps.JobStore.JobsFilePath}».";
            deps.LogWarning(msg);
            Console.Error.WriteLine(msg);
            return ExitCodeInvalidOrSkipped;
        }

        if (!job.Enabled && !options.Force)
        {
            var msg = $"Задание «{job.Name}» ({job.Id:D}) отключено (на паузе). Запуск пропущен.";
            deps.LogInfo(msg);
            return ExitCodeInvalidOrSkipped;
        }

        deps.LogInfo($"Запуск фонового задания «{job.Name}» ({job.Id:D}), триггер: {options.Trigger}.");

        var (profile, cluster, infobase) = await ResolveLiveTargetAsync(job, deps, cancellationToken).ConfigureAwait(false);
        var clusterPwd = deps.OneCCredentialStore.GetSecret(profile.Id, OneCCredentialKind.ClusterAdmin);
        if (string.IsNullOrEmpty(clusterPwd) && profile.Id != job.Target.ServerConnectionId && job.Target.ServerConnectionId != Guid.Empty)
            clusterPwd = deps.OneCCredentialStore.GetSecret(job.Target.ServerConnectionId, OneCCredentialKind.ClusterAdmin);

        var dbms = BackupCommandBuilder.ParseDbmsKind(infobase.Dbms);
        var dbUser = job.EffectiveDbUser;
        string? dbPwd = null;
        if (!job.UseWindowsAuthentication && !string.IsNullOrWhiteSpace(dbUser))
        {
            var dbKey = BackupCommandBuilder.BuildDatabaseCredentialKey(dbms, infobase.DbServer, infobase.DbName, dbUser);
            dbPwd = deps.BackupCredentialStore.GetPassword(dbKey);
        }

        OneCInfobaseCredentials? ibCreds = null;
        if (!string.IsNullOrWhiteSpace(job.InfobaseAdminUserName))
        {
            var ibKey = BackupCommandBuilder.BuildInfobaseAdminCredentialKey(
                profile.Id,
                cluster.Uuid,
                infobase.Uuid,
                job.InfobaseAdminUserName);
            var ibPwd = deps.BackupCredentialStore.GetPassword(ibKey);
            if (string.IsNullOrEmpty(ibPwd) && profile.Id != job.Target.ServerConnectionId && job.Target.ServerConnectionId != Guid.Empty)
            {
                var origKey = BackupCommandBuilder.BuildInfobaseAdminCredentialKey(
                    job.Target.ServerConnectionId,
                    cluster.Uuid,
                    infobase.Uuid,
                    job.InfobaseAdminUserName);
                ibPwd = deps.BackupCredentialStore.GetPassword(origKey);
            }
            if (string.IsNullOrEmpty(ibPwd))
                ibPwd = deps.OneCCredentialStore.GetSecret(profile.Id, OneCCredentialKind.InfobaseAdmin);
            ibCreds = new OneCInfobaseCredentials(job.InfobaseAdminUserName.Trim(), ibPwd);
        }

        var settings = deps.SettingsStore.Current;
        var request = OneCBackupOrchestrator.BuildJobExecutionRequest(
            job,
            profile,
            cluster,
            infobase,
            options.Trigger,
            dbPwd,
            clusterPwd,
            ibCreds,
            settings.PgDumpExecutablePath,
            settings.BackupCommandTimeoutMinutes);

        var entry = await deps.Orchestrator.ExecuteBackupAsync(request, progress: null, cancellationToken).ConfigureAwait(false);
        if (entry.Status == BackupRunStatus.Succeeded)
        {
            deps.LogInfo($"Задание «{job.Name}» завершено успешно ({entry.StatusSummary}).");
            return ExitCodeSuccess;
        }

        var err = SecretRedactor.RedactCommandLineSecrets(entry.StatusSummary);
        deps.LogWarning($"Задание «{job.Name}» завершилось со статусом {entry.Status}: {err}");
        Console.Error.WriteLine(err);
        return ExitCodeFailed;
    }

    private static async Task<(OneCServerConnectionProfile Profile, OneCClusterInfo Cluster, OneCInfobaseSummaryInfo Infobase)> ResolveLiveTargetAsync(
        BackupJobProfile job,
        BackupJobRunnerDependencies deps,
        CancellationToken cancellationToken)
    {
        var fallbackProfile = job.Target.ToFallbackProfile();
        var fallbackCluster = job.Target.ToFallbackCluster();
        var fallbackInfobase = job.Target.ToFallbackInfobase();

        OneCServerConnectionProfile profile = fallbackProfile;
        try
        {
            var connections = await deps.LoadConnectionsAsync(cancellationToken).ConfigureAwait(false);
            var byId = connections.FirstOrDefault(c => c.Id == job.Target.ServerConnectionId);
            if (byId is not null)
            {
                profile = byId;
            }
            else
            {
                var byEndpoint = connections.FirstOrDefault(c =>
                    c.RasMode == job.Target.RasMode
                    && string.Equals(c.Host, job.Target.Host, StringComparison.OrdinalIgnoreCase)
                    && (c.RasMode == OneCRasConnectionMode.RemoteServer
                        ? c.RasPort == job.Target.RasPort
                        : c.AgentPort == job.Target.AgentPort));
                if (byEndpoint is not null)
                    profile = byEndpoint;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            deps.LogWarning($"Не удалось прочитать список подключений серверов 1С ({ex.Message}), используется сохранённый снимок задания.");
        }

        var cluster = fallbackCluster;
        var infobase = fallbackInfobase;

        // Refresh live infobase info via rac when possible (or required for .dt / missing DB details).
        var needsRac = job.Mode != BackupMode.SqlOnly || !fallbackInfobase.HasDetailedInfo;
        if (deps.InfobaseClient is not null && (needsRac || !string.IsNullOrWhiteSpace(profile.PlatformDirectory)))
        {
            try
            {
                var clusterPwd = deps.OneCCredentialStore.GetSecret(profile.Id, OneCCredentialKind.ClusterAdmin);
                OneCInfobaseCredentials? ibCreds = null;
                if (!string.IsNullOrWhiteSpace(job.InfobaseAdminUserName))
                {
                    var ibKey = BackupCommandBuilder.BuildInfobaseAdminCredentialKey(
                        profile.Id, cluster.Uuid, infobase.Uuid, job.InfobaseAdminUserName);
                    ibCreds = new OneCInfobaseCredentials(
                        job.InfobaseAdminUserName.Trim(),
                        deps.BackupCredentialStore.GetPassword(ibKey));
                }

                var target = new OneCInfobaseTarget(profile.Id, cluster.Uuid, infobase.Uuid, infobase.Name);
                var liveDetails = await deps.InfobaseClient.ReadInfoAsync(
                    profile,
                    target,
                    clusterPwd,
                    ibCreds,
                    cancellationToken).ConfigureAwait(false);
                if (liveDetails is not null && liveDetails.HasDetailedInfo)
                    infobase = liveDetails;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                deps.LogWarning($"Не удалось обновить сведения ИБ через rac ({ex.Message}), используются сохранённые параметры задания.");
            }
        }

        return (profile, cluster, infobase);
    }

    [SupportedOSPlatform("windows")]
    private static HeadlessRunnerScope CreateDefaultDependencies()
    {
        var roamingDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AdminConsoleFor1C");
        var localDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AdminConsoleFor1C");

        var logger = new RollingFileLogger(Path.Combine(localDir, "Logs"));
        var settingsStore = new JsonAppSettingsStore(
            Path.Combine(roamingDir, "settings.json"),
            warning => logger.Warning("BackupRunner.Settings", warning));
        settingsStore.Load();

        var jobStore = new JsonBackupJobStore(
            Path.Combine(roamingDir, "backup-jobs.json"),
            warning => logger.Warning("BackupRunner.Jobs", warning));
        var historyStore = new JsonBackupHistoryStore(
            Path.Combine(localDir, "backup-history.json"),
            warning => logger.Warning("BackupRunner.History", warning));
        var backupCredStore = new DpapiBackupCredentialStore(
            Path.Combine(localDir, "backup-credentials.dat"),
            warning => logger.Warning("BackupRunner.BackupCreds", warning));
        var oneCCredStore = new DpapiOneCCredentialStore(
            Path.Combine(localDir, "credentials.dat"),
            warning => logger.Warning("BackupRunner.OneCCreds", warning));
        var connectionStore = new JsonOneCServerConnectionStore(
            Path.Combine(roamingDir, "server-connections.json"),
            warning => logger.Warning("BackupRunner.Connections", warning));

        var serviceInventory = new WindowsOneCServiceInventory();
        var localCatalog = new LocalServerConnectionCatalog(serviceInventory, Environment.MachineName);
        var toolInventory = new WindowsOneCAdministrationToolInventory(() => settingsStore.Current.AdditionalPlatformDirectories);
        var toolLocator = new BackupToolLocator(toolInventory);

        var innerRasFactory = new TemporaryRasSessionFactory(() =>
        {
            var s = settingsStore.Current;
            return new OneCRasTimeoutOptions(
                TimeSpan.FromSeconds(s.RasStartupTimeoutSeconds),
                TimeSpan.FromSeconds(s.RacCommandTimeoutSeconds),
                TimeSpan.FromSeconds(s.RacCreateInfobaseTimeoutSeconds));
        });
        var rasPool = new PooledRasSessionFactory(innerRasFactory, TimeSpan.FromMinutes(settingsStore.Current.RasPoolIdleTtlMinutes));
        var infobaseClient = new RacInfobaseClient(rasPool);
        var sessionClient = new RacServerSessionClient(rasPool);
        var retentionService = new BackupRetentionService(historyStore);
        var eventLogService = new WindowsEventLogBackupNotifier();

        var orchestrator = new OneCBackupOrchestrator(
            toolLocator,
            new SqlBackupEngine(),
            new IbcmdBackupEngine(),
            infobaseClient,
            sessionClient,
            historyStore,
            backupCredStore,
            retentionService,
            eventLogService,
            () => settingsStore.Current.BackupEventLogEnabled);

        var deps = new BackupJobRunnerDependencies(
            settingsStore,
            jobStore,
            backupCredStore,
            oneCCredStore,
            orchestrator,
            infobaseClient,
            async ct =>
            {
                var saved = await connectionStore.LoadAsync(ct).ConfigureAwait(false);
                var merged = await localCatalog.ReadAsync(saved, ct).ConfigureAwait(false);
                return merged.Select(static e => e.Profile).ToArray();
            },
            msg => logger.Info("BackupRunner", msg),
            msg => logger.Warning("BackupRunner", msg));

        return new HeadlessRunnerScope(deps, rasPool);
    }

    internal sealed record BackupRunCommandOptions(Guid JobId, string Trigger, bool Force);

    internal sealed record BackupJobRunnerDependencies(
        IAppSettingsStore SettingsStore,
        IBackupJobStore JobStore,
        IBackupCredentialStore BackupCredentialStore,
        IOneCCredentialStore OneCCredentialStore,
        OneCBackupOrchestrator Orchestrator,
        IOneCInfobaseClient? InfobaseClient,
        Func<CancellationToken, Task<IReadOnlyList<OneCServerConnectionProfile>>> LoadConnectionsAsync,
        Action<string> LogInfo,
        Action<string> LogWarning);

    private sealed class HeadlessRunnerScope(BackupJobRunnerDependencies dependencies, IDisposable rasPool) : IDisposable
    {
        public BackupJobRunnerDependencies Dependencies { get; } = dependencies;
        public void Dispose() => rasPool.Dispose();
    }
}
