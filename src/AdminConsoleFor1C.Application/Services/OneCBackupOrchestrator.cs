using System.Diagnostics;
using System.Text;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Application.Services;

public sealed class OneCBackupOrchestrator(
    IBackupToolLocator toolLocator,
    ISqlBackupEngine sqlEngine,
    IIbcmdBackupEngine ibcmdEngine,
    IOneCInfobaseClient infobaseClient,
    IOneCServerSessionClient sessionClient,
    IBackupHistoryStore historyStore,
    IBackupCredentialStore? credentialStore = null,
    IBackupRetentionService? retentionService = null,
    IBackupEventLogService? eventLogService = null,
    Func<bool>? defaultEventLogEnabledProvider = null)
{
    private readonly IBackupToolLocator toolLocator = toolLocator ?? throw new ArgumentNullException(nameof(toolLocator));
    private readonly ISqlBackupEngine sqlEngine = sqlEngine ?? throw new ArgumentNullException(nameof(sqlEngine));
    private readonly IIbcmdBackupEngine ibcmdEngine = ibcmdEngine ?? throw new ArgumentNullException(nameof(ibcmdEngine));
    private readonly IOneCInfobaseClient infobaseClient = infobaseClient ?? throw new ArgumentNullException(nameof(infobaseClient));
    private readonly IOneCServerSessionClient sessionClient = sessionClient ?? throw new ArgumentNullException(nameof(sessionClient));
    private readonly IBackupHistoryStore historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));
    private readonly IBackupCredentialStore credentialStore = credentialStore ?? NullBackupCredentialStore.Instance;
    private readonly IBackupRetentionService? retentionService = retentionService;
    private readonly IBackupEventLogService? eventLogService = eventLogService;
    private readonly Func<bool> defaultEventLogEnabledProvider = defaultEventLogEnabledProvider ?? (static () => false);

    public static BackupExecutionRequest BuildJobExecutionRequest(
        BackupJobProfile job,
        OneCServerConnectionProfile profile,
        OneCClusterInfo cluster,
        OneCInfobaseSummaryInfo infobase,
        string trigger,
        string? dbPassword,
        string? clusterAdminPassword,
        OneCInfobaseCredentials? ibAdminCredentials,
        string? preferredPgDumpPath,
        int commandTimeoutMinutes)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(infobase);

        var normalized = job.Normalize();
        return new BackupExecutionRequest
        {
            Profile = profile,
            Cluster = cluster,
            Infobase = infobase,
            Mode = normalized.Mode,
            JobId = normalized.Id,
            JobName = normalized.Name,
            Trigger = string.IsNullOrWhiteSpace(trigger) ? "Вручную" : trigger.Trim(),
            SqlDestinationDirectory = normalized.SqlDestinationDirectory,
            DtDestinationDirectory = normalized.DtDestinationDirectory,
            CopyOnly = normalized.CopyOnly,
            Compression = normalized.Compression,
            Checksum = normalized.Checksum,
            VerifyAfter = normalized.VerifyAfter,
            LockInfobaseBeforeDt = normalized.LockInfobaseBeforeDt,
            TerminateSessionsBeforeDt = normalized.LockInfobaseBeforeDt && normalized.TerminateSessionsBeforeDt,
            KeepLockAfterBackup = false,
            PermissionCode = normalized.PermissionCode,
            LockMessage = normalized.LockMessage,
            DbAuth = new BackupDatabaseAuth
            {
                UseWindowsAuthentication = normalized.UseWindowsAuthentication,
                UserName = normalized.EffectiveDbUser,
                Password = normalized.UseWindowsAuthentication ? null : dbPassword,
                TrustServerCertificate = normalized.TrustServerCertificate,
                RememberPassword = false
            },
            ClusterAdminPassword = clusterAdminPassword,
            InfobaseAdminCredentials = ibAdminCredentials,
            PreferredPgDumpPath = preferredPgDumpPath,
            CommandTimeoutSeconds = Math.Clamp(commandTimeoutMinutes, 1, 1440) * 60,
            RetentionPolicy = normalized.Retention,
            WriteEventLog = normalized.WriteEventLog
        };
    }

    public async Task<BackupPreflightResult> RunPreflightAsync(
        BackupExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<BackupPreflightCheckItem>();
        var dbms = BackupCommandBuilder.ParseDbmsKind(request.Infobase.Dbms);
        var tools = await toolLocator.DiscoverAsync(
            request.Profile.PlatformDirectory,
            request.Profile.PlatformVersion,
            request.PreferredPgDumpPath,
            cancellationToken).ConfigureAwait(false);

        var ibcmdPath = !string.IsNullOrWhiteSpace(request.PreferredIbcmdPath)
            ? request.PreferredIbcmdPath.Trim()
            : tools.MatchedIbcmd?.FilePath;
        var pgDumpPath = !string.IsNullOrWhiteSpace(request.PreferredPgDumpPath)
            ? request.PreferredPgDumpPath.Trim()
            : tools.PgDumpPath;
        var isExpress = false;

        if (string.IsNullOrWhiteSpace(request.Infobase.DbServer) || string.IsNullOrWhiteSpace(request.Infobase.DbName))
        {
            items.Add(new(
                "Параметры СУБД информационной базы",
                Passed: false,
                IsWarning: false,
                "Не заполнены сервер БД или имя БД (возможно, не загружены подробные сведения rac infobase info)."));
        }
        else
        {
            items.Add(new(
                "Параметры СУБД из rac",
                Passed: true,
                IsWarning: false,
                $"{BackupCommandBuilder.FormatDbmsDisplayName(dbms, request.Infobase.Dbms)} · {request.Infobase.DbServer} / {request.Infobase.DbName}"));
        }

        if (request.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
        {
            if (dbms == BackupDbmsKind.MsSqlServer)
            {
                if (string.IsNullOrWhiteSpace(request.SqlDestinationDirectory))
                {
                    items.Add(new("Папка SQL-копии", false, false, "Укажите каталог назначения на сервере MS SQL или UNC-шару."));
                }
                else
                {
                    items.Add(new(
                        "Папка SQL-копии (MS SQL)",
                        true,
                        false,
                        $"Путь «{request.SqlDestinationDirectory}» проверяется и используется от учётной записи службы MS SQL Server."));
                }

                if (!string.IsNullOrWhiteSpace(request.Infobase.DbServer) && !string.IsNullOrWhiteSpace(request.Infobase.DbName))
                {
                    try
                    {
                        var sqlInfo = await sqlEngine.CheckMsSqlAsync(
                            request.Infobase.DbServer,
                            request.Infobase.DbName,
                            request.DbAuth,
                            cancellationToken).ConfigureAwait(false);
                        isExpress = sqlInfo.IsExpress;
                        if (!sqlInfo.DatabaseExists)
                        {
                            items.Add(new("Подключение к MS SQL Server", false, false,
                                $"Подключение к {request.Infobase.DbServer} успешно ({sqlInfo.Edition}), но база «{request.Infobase.DbName}» не найдена."));
                        }
                        else
                        {
                            var expressNote = sqlInfo.IsExpress && request.Compression
                                ? " (MS SQL Express: флаг COMPRESSION будет пропущен автоматически)"
                                : string.Empty;
                            var backupPathNote = !string.IsNullOrWhiteSpace(sqlInfo.DefaultBackupPath)
                                ? $" · штатная папка бэкапов: {sqlInfo.DefaultBackupPath}"
                                : string.Empty;
                            items.Add(new("Подключение к MS SQL Server", true, false,
                                $"{sqlInfo.Edition} ({sqlInfo.ServerVersion}), модель: {sqlInfo.RecoveryModel ?? "-"}{expressNote}{backupPathNote}"));
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        items.Add(new("Подключение к MS SQL Server", false, false,
                            RedactSecrets(ex.Message, request)));
                    }
                }
            }
            else if (dbms == BackupDbmsKind.PostgreSql)
            {
                if (string.IsNullOrWhiteSpace(pgDumpPath) || !File.Exists(pgDumpPath))
                {
                    items.Add(new("Утилита pg_dump.exe", false, false,
                        "Не найдена pg_dump.exe. Установите клиентские утилиты PostgreSQL или укажите путь в «Настройках бэкапов»."));
                }
                else
                {
                    items.Add(new("Утилита pg_dump.exe", true, false,
                        string.IsNullOrWhiteSpace(tools.PgVersion) ? pgDumpPath : $"{pgDumpPath} ({tools.PgVersion})"));
                }

                items.Add(CheckLocalDirectoryAndSpace("Папка PostgreSQL-копии", request.SqlDestinationDirectory));
            }
            else
            {
                items.Add(new("Поддержка СУБД", false, false,
                    $"Нативный SQL-бэкап поддерживается только для MS SQL Server и PostgreSQL (текущая СУБД: {request.Infobase.DbmsText})."));
            }
        }

        if (request.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt)
        {
            if (string.IsNullOrWhiteSpace(ibcmdPath) || !File.Exists(ibcmdPath))
            {
                items.Add(new("Утилита ibcmd.exe", false, false,
                    $"Не найдена ibcmd.exe для платформы {request.Profile.PlatformVersion}. Добавьте каталог 1cv8 в разделе «Настройки»."));
            }
            else if (!string.IsNullOrWhiteSpace(tools.IbcmdMatchWarning) && string.IsNullOrWhiteSpace(request.PreferredIbcmdPath))
            {
                items.Add(new("Утилита ibcmd.exe", true, true, $"{ibcmdPath} - {tools.IbcmdMatchWarning}"));
            }
            else
            {
                items.Add(new("Утилита ibcmd.exe", true, false, ibcmdPath));
            }

            items.Add(CheckLocalDirectoryAndSpace("Папка выгрузки .dt", request.DtDestinationDirectory));

            if (!request.LockInfobaseBeforeDt)
            {
                items.Add(new("Блокировка ИБ перед .dt", true, true,
                    "Автоблокировка отключена: при активной работе пользователей выгрузка .dt через ibcmd может быть неконсистентной."));
            }
            else
            {
                try
                {
                    var sessions = await sessionClient.ReadInfobaseSessionsAsync(
                        request.Profile,
                        request.Cluster.Uuid,
                        request.Infobase.Uuid,
                        request.ClusterAdminPassword,
                        cancellationToken).ConfigureAwait(false);
                    if (sessions.Count > 0 && !request.TerminateSessionsBeforeDt)
                    {
                        items.Add(new("Активные сеансы ИБ", true, true,
                            $"Сейчас активно сеансов: {sessions.Count}, а принудительное завершение выключено. Возможен конфликт при ibcmd dump."));
                    }
                    else
                    {
                        items.Add(new("Активные сеансы ИБ", true, false,
                            sessions.Count == 0
                                ? "Активных сеансов нет."
                                : $"Активных сеансов: {sessions.Count} (будут завершены перед выгрузкой)."));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    items.Add(new("Проверка активных сеансов", true, true,
                        $"Не удалось прочитать список сеансов через rac: {RedactSecrets(ex.Message, request)}"));
                }
            }
        }

        var canProceed = items.All(static i => i.Passed);
        return new BackupPreflightResult(canProceed, items, ibcmdPath, pgDumpPath, isExpress);
    }

    public async Task<BackupHistoryEntry> ExecuteBackupAsync(
        BackupExecutionRequest request,
        IProgress<BackupProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var startedAt = DateTimeOffset.UtcNow;
        var dbms = BackupCommandBuilder.ParseDbmsKind(request.Infobase.Dbms);
        var logBuffer = new StringBuilder();
        var artifacts = new List<BackupArtifactInfo>();
        var steps = BuildPlannedSteps(request, dbms);
        var currentPercent = 0;

        void AppendLog(string message)
        {
            var redacted = RedactSecrets(message, request);
            var stamped = $"[{DateTimeOffset.Now:HH:mm:ss}] {redacted}";
            lock (logBuffer)
            {
                if (logBuffer.Length > 0) logBuffer.AppendLine();
                logBuffer.Append(stamped);
            }

            progress?.Report(new BackupProgressUpdate(
                currentPercent,
                steps.FirstOrDefault(static s => s.Status == BackupStepStatus.Running)?.Name ?? "Выполнение…",
                steps.ToArray(),
                stamped));
        }

        void UpdateStep(int index, BackupStepStatus status, string? detail = null, TimeSpan? duration = null, int? percentOverride = null)
        {
            if (index >= 0 && index < steps.Count)
            {
                steps[index] = steps[index] with
                {
                    Status = status,
                    Detail = detail ?? steps[index].Detail,
                    Duration = duration ?? steps[index].Duration
                };
            }

            if (percentOverride is { } p)
            {
                currentPercent = Math.Clamp(p, 0, 100);
            }
            else if (steps.Count > 0)
            {
                var finishedCount = steps.Count(static s => s.Status is BackupStepStatus.Succeeded or BackupStepStatus.Skipped or BackupStepStatus.Warning);
                currentPercent = Math.Clamp((int)Math.Round(finishedCount * 100.0 / steps.Count), 2, 99);
            }

            progress?.Report(new BackupProgressUpdate(
                currentPercent,
                index >= 0 && index < steps.Count ? steps[index].Name : "Выполнение…",
                steps.ToArray()));
        }

        var stepIdx = 0;
        var lockedByThisRun = false;
        var runStatus = BackupRunStatus.Succeeded;
        var statusSummary = "Успешно";
        var allVerified = false;
        var verificationSummary = (string?)null;
        BackupRetentionSummary? retentionSummary = null;

        try
        {
            AppendLog($"Запуск резервного копирования «{request.Infobase.NameText}» ({request.Trigger}, режим: {request.Mode}).");
            SaveRememberedPasswordIfRequested(request, dbms);

            // Step 0: Tool discovery & pre-checks.
            var sw = Stopwatch.StartNew();
            UpdateStep(stepIdx, BackupStepStatus.Running, percentOverride: 3);
            var tools = await toolLocator.DiscoverAsync(
                request.Profile.PlatformDirectory,
                request.Profile.PlatformVersion,
                request.PreferredPgDumpPath,
                cancellationToken).ConfigureAwait(false);
            var ibcmdPath = !string.IsNullOrWhiteSpace(request.PreferredIbcmdPath)
                ? request.PreferredIbcmdPath.Trim()
                : tools.MatchedIbcmd?.FilePath;
            var pgDumpPath = !string.IsNullOrWhiteSpace(request.PreferredPgDumpPath)
                ? request.PreferredPgDumpPath.Trim()
                : tools.PgDumpPath;
            var pgRestorePath = ResolvePgRestorePath(pgDumpPath, tools.PgRestorePath);

            if (string.IsNullOrWhiteSpace(request.Infobase.DbServer) || string.IsNullOrWhiteSpace(request.Infobase.DbName))
                throw new InvalidOperationException("Не заполнены сервер БД или имя базы в СУБД. Обновите сведения ИБ через rac infobase info.");

            var isMsSqlExpress = false;
            if (request.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt && dbms == BackupDbmsKind.MsSqlServer)
            {
                var info = await sqlEngine.CheckMsSqlAsync(
                    request.Infobase.DbServer,
                    request.Infobase.DbName,
                    request.DbAuth,
                    cancellationToken).ConfigureAwait(false);
                isMsSqlExpress = info.IsExpress;
                AppendLog($"MS SQL Server: {info.Edition} ({info.ServerVersion}), база «{request.Infobase.DbName}» обнаружена.");
                if (isMsSqlExpress && request.Compression)
                    AppendLog("Обнаружен MS SQL Server Express: параметр COMPRESSION будет пропущен автоматически.");
            }

            UpdateStep(stepIdx++, BackupStepStatus.Succeeded, duration: sw.Elapsed);

            // SQL step.
            if (request.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
            {
                if (dbms == BackupDbmsKind.MsSqlServer)
                {
                    if (string.IsNullOrWhiteSpace(request.SqlDestinationDirectory))
                        throw new InvalidOperationException("Не указана папка назначения для SQL-копии (.bak).");

                    var bakPath = BackupCommandBuilder.BuildArtifactFilePath(
                        request.SqlDestinationDirectory,
                        request.Infobase.NameText,
                        DateTimeOffset.Now,
                        BackupArtifactFormat.MsSqlBak);

                    sw.Restart();
                    UpdateStep(stepIdx, BackupStepStatus.Running);
                    AppendLog($"SQL: {BackupCommandBuilder.BuildMsSqlBackupSql(request.Infobase.DbName, bakPath, request.CopyOnly, request.Compression, request.Checksum, isMsSqlExpress)}");

                    var sqlStepIndex = stepIdx;
                    var sqlProgress = new Progress<(int Percent, string Message)>(p =>
                    {
                        var mappedPct = request.Mode == BackupMode.SqlAndDt
                            ? 10 + (int)Math.Round(p.Percent * 0.40)
                            : 10 + (int)Math.Round(p.Percent * 0.75);
                        currentPercent = Math.Clamp(mappedPct, currentPercent, 90);
                        AppendLog($"MS SQL: {p.Message}");
                        UpdateStep(sqlStepIndex, BackupStepStatus.Running, detail: $"{p.Percent}%", percentOverride: currentPercent);
                    });

                    var reportedBakBytes = await sqlEngine.ExecuteMsSqlBackupAsync(
                        request.Infobase.DbServer,
                        request.Infobase.DbName,
                        bakPath,
                        request.DbAuth,
                        request.CopyOnly,
                        request.Compression,
                        request.Checksum,
                        isMsSqlExpress,
                        request.CommandTimeoutSeconds,
                        sqlProgress,
                        cancellationToken).ConfigureAwait(false);

                    var bakSize = TryGetFileSize(bakPath) ?? reportedBakBytes;
                    var bakVerified = false;
                    UpdateStep(stepIdx++, BackupStepStatus.Succeeded, detail: BackupCommandBuilder.FormatByteSize(bakSize), duration: sw.Elapsed);

                    if (request.VerifyAfter)
                    {
                        sw.Restart();
                        UpdateStep(stepIdx, BackupStepStatus.Running);
                        await sqlEngine.VerifyMsSqlBackupAsync(
                            request.Infobase.DbServer,
                            bakPath,
                            request.DbAuth,
                            request.Checksum,
                            request.CommandTimeoutSeconds,
                            new Progress<string>(msg => AppendLog($"VERIFYONLY: {msg}")),
                            cancellationToken).ConfigureAwait(false);
                        bakVerified = true;
                        allVerified = true;
                        verificationSummary = "RESTORE VERIFYONLY пройден без ошибок.";
                        AppendLog(verificationSummary);
                        UpdateStep(stepIdx++, BackupStepStatus.Succeeded, duration: sw.Elapsed);
                    }

                    artifacts.Add(new BackupArtifactInfo
                    {
                        Format = BackupArtifactFormat.MsSqlBak,
                        FilePath = bakPath,
                        SizeBytes = bakSize,
                        Verified = bakVerified
                    });
                }
                else if (dbms == BackupDbmsKind.PostgreSql)
                {
                    if (string.IsNullOrWhiteSpace(pgDumpPath) || !File.Exists(pgDumpPath))
                        throw new InvalidOperationException("Не найдена утилита pg_dump.exe. Укажите путь в «Настройках бэкапов».");
                    if (string.IsNullOrWhiteSpace(request.SqlDestinationDirectory))
                        throw new InvalidOperationException("Не указана папка назначения для копии PostgreSQL (.dump).");

                    Directory.CreateDirectory(request.SqlDestinationDirectory);
                    var dumpPath = BackupCommandBuilder.BuildArtifactFilePath(
                        request.SqlDestinationDirectory,
                        request.Infobase.NameText,
                        DateTimeOffset.Now,
                        BackupArtifactFormat.PostgreSqlDump);
                    var (host, port) = BackupCommandBuilder.ParsePostgreSqlServer(request.Infobase.DbServer);
                    var pgUser = !string.IsNullOrWhiteSpace(request.DbAuth.UserName)
                        ? request.DbAuth.UserName.Trim()
                        : request.Infobase.DbUser?.Trim();

                    sw.Restart();
                    UpdateStep(stepIdx, BackupStepStatus.Running);
                    AppendLog($"PostgreSQL: pg_dump -Fc -h {host} -p {port} -d {request.Infobase.DbName} → {dumpPath}");

                    await sqlEngine.ExecutePgDumpAsync(
                        pgDumpPath,
                        host,
                        port,
                        pgUser,
                        request.DbAuth.Password,
                        request.Infobase.DbName,
                        dumpPath,
                        request.CommandTimeoutSeconds,
                        new Progress<string>(line => AppendLog($"pg_dump: {line}")),
                        cancellationToken).ConfigureAwait(false);

                    var dumpSize = TryGetFileSize(dumpPath);
                    var dumpVerified = false;
                    UpdateStep(stepIdx++, BackupStepStatus.Succeeded, detail: BackupCommandBuilder.FormatByteSize(dumpSize), duration: sw.Elapsed);

                    if (request.VerifyAfter)
                    {
                        sw.Restart();
                        UpdateStep(stepIdx, BackupStepStatus.Running);
                        if (string.IsNullOrWhiteSpace(pgRestorePath) || !File.Exists(pgRestorePath))
                        {
                            AppendLog("Внимание: pg_restore.exe не найдена, проверка --list пропущена.");
                            UpdateStep(stepIdx++, BackupStepStatus.Warning, detail: "pg_restore не найдена", duration: sw.Elapsed);
                        }
                        else
                        {
                            var count = await sqlEngine.VerifyPgDumpAsync(
                                pgRestorePath,
                                dumpPath,
                                request.CommandTimeoutSeconds,
                                new Progress<string>(line => AppendLog($"pg_restore: {line}")),
                                cancellationToken).ConfigureAwait(false);
                            dumpVerified = true;
                            allVerified = true;
                            verificationSummary = $"pg_restore --list: проверено объектов {count}.";
                            AppendLog(verificationSummary);
                            UpdateStep(stepIdx++, BackupStepStatus.Succeeded, detail: $"{count} объектов", duration: sw.Elapsed);
                        }
                    }

                    artifacts.Add(new BackupArtifactInfo
                    {
                        Format = BackupArtifactFormat.PostgreSqlDump,
                        FilePath = dumpPath,
                        SizeBytes = dumpSize,
                        Verified = dumpVerified
                    });
                }
                else
                {
                    throw new InvalidOperationException($"Нативный SQL-бэкап не поддерживается для СУБД «{request.Infobase.DbmsText}».");
                }
            }

            // Optional rac lock for SQL-only prepare-update flow when KeepLockAfterBackup is requested.
            if (request.Mode == BackupMode.SqlOnly && request.LockInfobaseBeforeDt && request.KeepLockAfterBackup)
            {
                sw.Restart();
                UpdateStep(stepIdx, BackupStepStatus.Running);
                await ApplyInfobaseLockAsync(request, cancellationToken).ConfigureAwait(false);
                AppendLog("Блокировка ИБ установлена и сохранена для обновления.");
                UpdateStep(stepIdx++, BackupStepStatus.Succeeded, duration: sw.Elapsed);
            }

            // ibcmd .dt step.
            if (request.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt)
            {
                if (string.IsNullOrWhiteSpace(ibcmdPath) || !File.Exists(ibcmdPath))
                    throw new InvalidOperationException($"Не найдена утилита ibcmd.exe для платформы {request.Profile.PlatformVersion}.");
                if (string.IsNullOrWhiteSpace(request.DtDestinationDirectory))
                    throw new InvalidOperationException("Не указана папка назначения для выгрузки .dt.");

                Directory.CreateDirectory(request.DtDestinationDirectory);
                var dtPath = BackupCommandBuilder.BuildArtifactFilePath(
                    request.DtDestinationDirectory,
                    request.Infobase.NameText,
                    DateTimeOffset.Now,
                    BackupArtifactFormat.OneCDt);

                try
                {
                    if (request.LockInfobaseBeforeDt)
                    {
                        sw.Restart();
                        UpdateStep(stepIdx, BackupStepStatus.Running);
                        await ApplyInfobaseLockAsync(request, cancellationToken).ConfigureAwait(false);
                        lockedByThisRun = true;
                        AppendLog($"Блокировка ИБ «{request.Infobase.NameText}» установлена через rac.");
                        UpdateStep(stepIdx++, BackupStepStatus.Succeeded, duration: sw.Elapsed);

                        if (request.TerminateSessionsBeforeDt)
                        {
                            sw.Restart();
                            UpdateStep(stepIdx, BackupStepStatus.Running);
                            var terminated = await TerminateActiveSessionsAsync(
                                request.Profile,
                                request.Cluster.Uuid,
                                request.Infobase.Uuid,
                                request.ClusterAdminPassword,
                                request.LockMessage ?? "Выполняется выгрузка информационной базы (.dt).",
                                AppendLog,
                                cancellationToken).ConfigureAwait(false);
                            UpdateStep(stepIdx++, BackupStepStatus.Succeeded, detail: $"завершено: {terminated}", duration: sw.Elapsed);
                        }
                    }

                    sw.Restart();
                    UpdateStep(stepIdx, BackupStepStatus.Running);
                    var effectiveDbUser = request.DbAuth.UseWindowsAuthentication
                        ? null
                        : !string.IsNullOrWhiteSpace(request.DbAuth.UserName)
                            ? request.DbAuth.UserName.Trim()
                            : request.Infobase.DbUser?.Trim();
                    var effectiveDbPwd = request.DbAuth.UseWindowsAuthentication ? null : request.DbAuth.Password;

                    AppendLog($"Запуск ibcmd infobase dump → {dtPath}");
                    await ibcmdEngine.ExecuteDumpAsync(
                        ibcmdPath,
                        request.Infobase,
                        effectiveDbUser,
                        effectiveDbPwd,
                        request.InfobaseAdminCredentials,
                        dtPath,
                        request.CommandTimeoutSeconds,
                        new Progress<string>(line => AppendLog($"ibcmd: {line}")),
                        cancellationToken).ConfigureAwait(false);

                    var dtSize = TryGetFileSize(dtPath);
                    AppendLog($"Выгрузка .dt завершена ({BackupCommandBuilder.FormatByteSize(dtSize)}).");
                    artifacts.Add(new BackupArtifactInfo
                    {
                        Format = BackupArtifactFormat.OneCDt,
                        FilePath = dtPath,
                        SizeBytes = dtSize,
                        Verified = false
                    });
                    UpdateStep(stepIdx++, BackupStepStatus.Succeeded, detail: BackupCommandBuilder.FormatByteSize(dtSize), duration: sw.Elapsed);
                }
                finally
                {
                    if (lockedByThisRun && !request.KeepLockAfterBackup)
                    {
                        var unlockIndex = steps.FindIndex(static s => s.Name.Contains("Снятие блокировки", StringComparison.OrdinalIgnoreCase));
                        var unlockSw = Stopwatch.StartNew();
                        if (unlockIndex >= 0) UpdateStep(unlockIndex, BackupStepStatus.Running);
                        try
                        {
                            using var unlockCts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                            await ReleaseInfobaseLockAsync(request, unlockCts.Token).ConfigureAwait(false);
                            AppendLog("finally: блокировка ИБ гарантированно снята.");
                            if (unlockIndex >= 0) UpdateStep(unlockIndex, BackupStepStatus.Succeeded, duration: unlockSw.Elapsed);
                        }
                        catch (Exception unlockEx)
                        {
                            AppendLog($"ВНИМАНИЕ (finally): не удалось снять блокировку ИБ автоматически: {unlockEx.Message}");
                            if (unlockIndex >= 0) UpdateStep(unlockIndex, BackupStepStatus.Warning, detail: "Проверьте блокировку вручную", duration: unlockSw.Elapsed);
                        }
                    }
                    else if (lockedByThisRun && request.KeepLockAfterBackup)
                    {
                        var keepIndex = steps.FindIndex(static s => s.Name.Contains("сохранена", StringComparison.OrdinalIgnoreCase));
                        AppendLog("Блокировка ИБ сохранена для обновления (режим «Подготовка к обновлению»).");
                        if (keepIndex >= 0) UpdateStep(keepIndex, BackupStepStatus.Succeeded);
                    }
                }
            }

            // Retention runs strictly after a successful backup with at least one created artifact.
            var retentionStepIdx = steps.FindIndex(static s => s.Name.StartsWith("Ротация старых копий", StringComparison.OrdinalIgnoreCase));
            if (request.RetentionPolicy is { IsEnabled: true } retentionPolicy)
            {
                if (artifacts.Count > 0 && retentionService is not null)
                {
                    var retSw = Stopwatch.StartNew();
                    if (retentionStepIdx >= 0) UpdateStep(retentionStepIdx, BackupStepStatus.Running, percentOverride: 96);
                    try
                    {
                        var completedDraft = new BackupHistoryEntry
                        {
                            Id = Guid.NewGuid(),
                            JobId = request.JobId,
                            JobName = request.JobName,
                            StartedAtUtc = startedAt,
                            FinishedAtUtc = DateTimeOffset.UtcNow,
                            ServerConnectionId = request.Profile.Id,
                            ServerName = request.Profile.Name,
                            ClusterUuid = request.Cluster.Uuid,
                            ClusterName = request.Cluster.NameText,
                            InfobaseUuid = request.Infobase.Uuid,
                            InfobaseName = request.Infobase.NameText,
                            PlatformVersion = request.Profile.PlatformVersion,
                            DbmsKind = dbms,
                            DbServer = request.Infobase.DbServer,
                            DbName = request.Infobase.DbName,
                            Mode = request.Mode,
                            Trigger = request.Trigger,
                            Status = BackupRunStatus.Succeeded,
                            StatusSummary = statusSummary,
                            Artifacts = artifacts
                        };

                        retentionSummary = await retentionService.ApplyRetentionAsync(
                            completedDraft,
                            retentionPolicy,
                            AppendLog,
                            cancellationToken).ConfigureAwait(false);

                        var detail = retentionSummary.DeletedCount > 0
                            ? $"удалено: {retentionSummary.DeletedCount} ({BackupCommandBuilder.FormatByteSize(retentionSummary.FreedBytes)})"
                            : retentionSummary.HasWarnings
                                ? "есть предупреждения"
                                : "удалять нечего";

                        if (retentionSummary.HasWarnings)
                        {
                            if (retentionStepIdx >= 0) UpdateStep(retentionStepIdx, BackupStepStatus.Warning, detail: detail, duration: retSw.Elapsed);
                        }
                        else
                        {
                            AppendLog($"Ротация завершена ({retentionPolicy.DisplayText}): {detail}.");
                            if (retentionStepIdx >= 0) UpdateStep(retentionStepIdx, BackupStepStatus.Succeeded, detail: detail, duration: retSw.Elapsed);
                        }
                    }
                    catch (Exception retEx) when (retEx is not OperationCanceledException)
                    {
                        var cleanRetErr = RedactSecrets(retEx.Message, request);
                        retentionSummary = new BackupRetentionSummary { Warnings = [cleanRetErr] };
                        AppendLog($"Предупреждение ротации: {cleanRetErr}");
                        if (retentionStepIdx >= 0) UpdateStep(retentionStepIdx, BackupStepStatus.Warning, detail: "Ошибка ротации", duration: retSw.Elapsed);
                    }
                }
                else if (retentionStepIdx >= 0)
                {
                    UpdateStep(retentionStepIdx, BackupStepStatus.Skipped, detail: "Нет новых файлов");
                }
            }

            currentPercent = 100;
            progress?.Report(new BackupProgressUpdate(100, "Готово", steps.ToArray()));
        }
        catch (OperationCanceledException)
        {
            runStatus = BackupRunStatus.Cancelled;
            statusSummary = "Отменено пользователем";
            MarkRunningStepAs(steps, BackupStepStatus.Failed, "Отменено");
            SkipPendingRetentionStep(steps, "Отменено");
            AppendLog("Операция отменена пользователем.");
        }
        catch (Exception ex)
        {
            runStatus = BackupRunStatus.Failed;
            var cleanError = RedactSecrets(ex.Message, request);
            statusSummary = artifacts.Count > 0
                ? $"Частичная ошибка: {ShortenSummary(cleanError)}"
                : $"Ошибка: {ShortenSummary(cleanError)}";
            MarkRunningStepAs(steps, BackupStepStatus.Failed, ShortenSummary(cleanError));
            SkipPendingRetentionStep(steps, "Пропущена из-за ошибки бэкапа");
            AppendLog($"ОШИБКА: {cleanError}");
        }

        var entry = new BackupHistoryEntry
        {
            Id = Guid.NewGuid(),
            JobId = request.JobId,
            JobName = request.JobName,
            StartedAtUtc = startedAt,
            FinishedAtUtc = DateTimeOffset.UtcNow,
            ServerConnectionId = request.Profile.Id,
            ServerName = request.Profile.Name,
            ClusterUuid = request.Cluster.Uuid,
            ClusterName = request.Cluster.NameText,
            InfobaseUuid = request.Infobase.Uuid,
            InfobaseName = request.Infobase.NameText,
            PlatformVersion = request.Profile.PlatformVersion,
            DbmsKind = dbms,
            DbServer = request.Infobase.DbServer,
            DbName = request.Infobase.DbName,
            DbUser = request.DbAuth.UseWindowsAuthentication ? null : (!string.IsNullOrWhiteSpace(request.DbAuth.UserName) ? request.DbAuth.UserName.Trim() : request.Infobase.DbUser),
            Mode = request.Mode,
            Trigger = request.Trigger,
            Status = runStatus,
            StatusSummary = statusSummary,
            Artifacts = artifacts,
            Steps = steps,
            LogText = logBuffer.ToString(),
            IsVerified = allVerified && runStatus == BackupRunStatus.Succeeded,
            VerifiedAtUtc = allVerified && runStatus == BackupRunStatus.Succeeded ? DateTimeOffset.UtcNow : null,
            VerificationSummary = verificationSummary,
            Retention = retentionSummary
        };

        historyStore.Append(entry);

        var shouldWriteEventLog = request.WriteEventLog ?? defaultEventLogEnabledProvider();
        if (shouldWriteEventLog && eventLogService is not null)
        {
            entry = TryWriteEventLogAndUpdateHistory(entry, AppendLog);
        }

        return entry;
    }

    public async Task<BackupVerificationResult> VerifyArtifactAsync(
        BackupVerificationRequest request,
        IProgress<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var format = BackupCommandBuilder.DetectArtifactFormat(request.ArtifactPath);
        BackupVerificationResult result;

        switch (format)
        {
            case BackupArtifactFormat.MsSqlBak:
                if (string.IsNullOrWhiteSpace(request.HistoryEntry.DbServer))
                    throw new InvalidOperationException("В записи истории отсутствует адрес MS SQL Server для выполнения RESTORE VERIFYONLY.");
                await sqlEngine.VerifyMsSqlBackupAsync(
                    request.HistoryEntry.DbServer,
                    request.ArtifactPath,
                    request.DbAuth ?? new BackupDatabaseAuth { UseWindowsAuthentication = true, TrustServerCertificate = true },
                    checksum: true,
                    request.CommandTimeoutSeconds,
                    log,
                    cancellationToken).ConfigureAwait(false);
                result = new BackupVerificationResult(
                    true,
                    format,
                    "MS SQL RESTORE VERIFYONLY WITH CHECKSUM: набор копий и контрольные суммы корректны.",
                    TryGetFileSize(request.ArtifactPath));
                break;

            case BackupArtifactFormat.PostgreSqlDump:
                var tools = await toolLocator.DiscoverAsync(null, null, request.PreferredPgRestorePath, cancellationToken).ConfigureAwait(false);
                var pgRestore = ResolvePgRestorePath(request.PreferredPgRestorePath, tools.PgRestorePath);
                if (string.IsNullOrWhiteSpace(pgRestore) || !File.Exists(pgRestore))
                    throw new InvalidOperationException("Не найдена утилита pg_restore.exe для проверки архива PostgreSQL.");
                var objectsCount = await sqlEngine.VerifyPgDumpAsync(
                    pgRestore,
                    request.ArtifactPath,
                    request.CommandTimeoutSeconds,
                    log,
                    cancellationToken).ConfigureAwait(false);
                result = new BackupVerificationResult(
                    true,
                    format,
                    $"PostgreSQL pg_restore --list: структура архива корректна (объектов: {objectsCount}).",
                    TryGetFileSize(request.ArtifactPath));
                break;

            case BackupArtifactFormat.OneCDt:
                result = await ibcmdEngine.VerifyDtFileAsync(request.ArtifactPath, cancellationToken).ConfigureAwait(false);
                break;

            default:
                throw new InvalidOperationException($"Неподдерживаемый формат файла для проверки: {Path.GetExtension(request.ArtifactPath)}");
        }

        // Persist verification marker and append line to entry log.
        var updatedArtifacts = request.HistoryEntry.Artifacts.Select(a =>
            string.Equals(a.FilePath, request.ArtifactPath, StringComparison.OrdinalIgnoreCase)
                ? a with { Verified = result.Succeeded, SizeBytes = result.SizeBytes ?? a.SizeBytes, Sha256 = result.Sha256 ?? a.Sha256 }
                : a).ToArray();
        var logLine = $"[{DateTimeOffset.Now:HH:mm:ss}] [Проверка {format}] {result.Summary}";
        var updatedLog = string.IsNullOrEmpty(request.HistoryEntry.LogText)
            ? logLine
            : request.HistoryEntry.LogText + Environment.NewLine + logLine;

        var updatedEntry = request.HistoryEntry with
        {
            Artifacts = updatedArtifacts,
            IsVerified = result.Succeeded,
            VerifiedAtUtc = DateTimeOffset.UtcNow,
            VerificationSummary = result.Summary,
            LogText = updatedLog
        };
        historyStore.Update(updatedEntry);
        return result;
    }

    public async Task<BackupHistoryEntry> ExecuteRestoreAsync(
        BackupRestoreRequest request,
        IProgress<BackupProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var expectedName = request.TargetInfobase.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(expectedName)
            || !string.Equals(request.ConfirmedInfobaseName?.Trim(), expectedName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Для подтверждения восстановления необходимо точно ввести имя целевой базы «{expectedName}».");
        }

        var format = BackupCommandBuilder.DetectArtifactFormat(request.SourceFilePath);
        var targetDbms = BackupCommandBuilder.ParseDbmsKind(request.TargetInfobase.Dbms);
        if (!BackupCommandBuilder.IsFormatCompatibleWithDbms(format, targetDbms))
        {
            throw new InvalidOperationException(
                $"Файл формата {format} несовместим с целевой СУБД {BackupCommandBuilder.FormatDbmsDisplayName(targetDbms, request.TargetInfobase.Dbms)}.");
        }

        if (string.IsNullOrWhiteSpace(request.TargetInfobase.DbServer) || string.IsNullOrWhiteSpace(request.TargetInfobase.DbName))
            throw new InvalidOperationException("Не заполнены сервер БД или имя базы в СУБД для целевой информационной базы.");

        var startedAt = DateTimeOffset.UtcNow;
        var logBuffer = new StringBuilder();
        var steps = new List<BackupStepRecord>
        {
            new() { Name = "Проверка файла и совместимости с целевой базой", Status = BackupStepStatus.Pending }
        };
        if (request.TerminateSessionsBeforeRestore)
            steps.Add(new() { Name = "Завершение активных сеансов целевой базы (rac)", Status = BackupStepStatus.Pending });
        steps.Add(new()
        {
            Name = format switch
            {
                BackupArtifactFormat.MsSqlBak => $"Восстановление MS SQL [{request.TargetInfobase.DbName}]",
                BackupArtifactFormat.PostgreSqlDump => $"Восстановление PostgreSQL ({request.TargetInfobase.DbName})",
                _ => $"Загрузка .dt через ibcmd ({request.TargetInfobase.NameText})"
            },
            Status = BackupStepStatus.Pending
        });

        var currentPercent = 0;
        void AppendLog(string message)
        {
            var redacted = SecretRedactor.Redact(
                SecretRedactor.RedactCommandLineSecrets(message),
                request.DbAuth.Password,
                request.ClusterAdminPassword,
                request.InfobaseAdminCredentials?.Password);
            var stamped = $"[{DateTimeOffset.Now:HH:mm:ss}] {redacted}";
            lock (logBuffer)
            {
                if (logBuffer.Length > 0) logBuffer.AppendLine();
                logBuffer.Append(stamped);
            }

            progress?.Report(new BackupProgressUpdate(
                currentPercent,
                steps.FirstOrDefault(static s => s.Status == BackupStepStatus.Running)?.Name ?? "Восстановление…",
                steps.ToArray(),
                stamped));
        }

        void UpdateStep(int idx, BackupStepStatus st, string? detail = null, TimeSpan? dur = null, int? pct = null)
        {
            if (idx >= 0 && idx < steps.Count)
                steps[idx] = steps[idx] with { Status = st, Detail = detail ?? steps[idx].Detail, Duration = dur ?? steps[idx].Duration };
            if (pct is { } p) currentPercent = Math.Clamp(p, 0, 100);
            progress?.Report(new BackupProgressUpdate(currentPercent, idx < steps.Count ? steps[idx].Name : "Готово", steps.ToArray()));
        }

        var stepIdx = 0;
        var status = BackupRunStatus.Succeeded;
        var statusSummary = "Восстановлено успешно";

        try
        {
            var sw = Stopwatch.StartNew();
            UpdateStep(stepIdx, BackupStepStatus.Running, pct: 5);
            if (format != BackupArtifactFormat.MsSqlBak && !File.Exists(request.SourceFilePath))
                throw new FileNotFoundException($"Файл резервной копии не найден: {request.SourceFilePath}", request.SourceFilePath);

            var tools = await toolLocator.DiscoverAsync(
                request.TargetProfile.PlatformDirectory,
                request.TargetProfile.PlatformVersion,
                request.PreferredPgRestorePath,
                cancellationToken).ConfigureAwait(false);
            AppendLog($"Начинается восстановление «{request.SourceFilePath}» → «{request.TargetInfobase.NameText}» ({request.TargetInfobase.DbServer}/{request.TargetInfobase.DbName}).");
            UpdateStep(stepIdx++, BackupStepStatus.Succeeded, dur: sw.Elapsed, pct: 15);

            if (request.TerminateSessionsBeforeRestore)
            {
                sw.Restart();
                UpdateStep(stepIdx, BackupStepStatus.Running, pct: 20);
                var count = await TerminateActiveSessionsAsync(
                    request.TargetProfile,
                    request.TargetCluster.Uuid,
                    request.TargetInfobase.Uuid,
                    request.ClusterAdminPassword,
                    "Выполняется восстановление информационной базы из резервной копии.",
                    AppendLog,
                    cancellationToken).ConfigureAwait(false);
                UpdateStep(stepIdx++, BackupStepStatus.Succeeded, detail: $"завершено: {count}", dur: sw.Elapsed, pct: 30);
            }

            sw.Restart();
            UpdateStep(stepIdx, BackupStepStatus.Running, pct: 35);

            switch (format)
            {
                case BackupArtifactFormat.MsSqlBak:
                    var restoreStepIdx = stepIdx;
                    var sqlProg = new Progress<(int Percent, string Message)>(p =>
                    {
                        var mapped = 35 + (int)Math.Round(p.Percent * 0.60);
                        AppendLog($"MS SQL RESTORE: {p.Message}");
                        UpdateStep(restoreStepIdx, BackupStepStatus.Running, detail: $"{p.Percent}%", pct: mapped);
                    });
                    await sqlEngine.ExecuteMsSqlRestoreAsync(
                        request.TargetInfobase.DbServer,
                        request.TargetInfobase.DbName,
                        request.SourceFilePath,
                        request.DbAuth,
                        request.Checksum,
                        request.CommandTimeoutSeconds,
                        sqlProg,
                        cancellationToken).ConfigureAwait(false);
                    break;

                case BackupArtifactFormat.PostgreSqlDump:
                    var pgRestore = ResolvePgRestorePath(request.PreferredPgRestorePath, tools.PgRestorePath);
                    if (string.IsNullOrWhiteSpace(pgRestore) || !File.Exists(pgRestore))
                        throw new InvalidOperationException("Не найдена утилита pg_restore.exe. Укажите путь к PostgreSQL в «Настройках бэкапов».");
                    var (host, port) = BackupCommandBuilder.ParsePostgreSqlServer(request.TargetInfobase.DbServer);
                    var pgUser = !string.IsNullOrWhiteSpace(request.DbAuth.UserName)
                        ? request.DbAuth.UserName.Trim()
                        : request.TargetInfobase.DbUser?.Trim();
                    await sqlEngine.ExecutePgRestoreAsync(
                        pgRestore,
                        host,
                        port,
                        pgUser,
                        request.DbAuth.Password,
                        request.TargetInfobase.DbName,
                        request.SourceFilePath,
                        request.CommandTimeoutSeconds,
                        new Progress<string>(line => AppendLog($"pg_restore: {line}")),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case BackupArtifactFormat.OneCDt:
                    var ibcmd = !string.IsNullOrWhiteSpace(request.PreferredIbcmdPath)
                        ? request.PreferredIbcmdPath.Trim()
                        : tools.MatchedIbcmd?.FilePath;
                    if (string.IsNullOrWhiteSpace(ibcmd) || !File.Exists(ibcmd))
                        throw new InvalidOperationException($"Не найдена утилита ibcmd.exe для платформы {request.TargetProfile.PlatformVersion}.");
                    var effectiveDbUser = request.DbAuth.UseWindowsAuthentication
                        ? null
                        : !string.IsNullOrWhiteSpace(request.DbAuth.UserName)
                            ? request.DbAuth.UserName.Trim()
                            : request.TargetInfobase.DbUser?.Trim();
                    var effectiveDbPwd = request.DbAuth.UseWindowsAuthentication ? null : request.DbAuth.Password;
                    await ibcmdEngine.ExecuteRestoreAsync(
                        ibcmd,
                        request.TargetInfobase,
                        effectiveDbUser,
                        effectiveDbPwd,
                        request.InfobaseAdminCredentials,
                        request.SourceFilePath,
                        force: true,
                        request.CommandTimeoutSeconds,
                        new Progress<string>(line => AppendLog($"ibcmd: {line}")),
                        cancellationToken).ConfigureAwait(false);
                    break;
            }

            UpdateStep(stepIdx++, BackupStepStatus.Succeeded, dur: sw.Elapsed, pct: 100);
            AppendLog("Восстановление завершено успешно.");
        }
        catch (OperationCanceledException)
        {
            status = BackupRunStatus.Cancelled;
            statusSummary = "Восстановление отменено";
            MarkRunningStepAs(steps, BackupStepStatus.Failed, "Отменено");
            AppendLog("Восстановление отменено пользователем.");
        }
        catch (Exception ex)
        {
            status = BackupRunStatus.Failed;
            var clean = SecretRedactor.Redact(
                SecretRedactor.RedactCommandLineSecrets(ex.Message),
                request.DbAuth.Password,
                request.ClusterAdminPassword,
                request.InfobaseAdminCredentials?.Password);
            statusSummary = $"Ошибка восстановления: {ShortenSummary(clean)}";
            MarkRunningStepAs(steps, BackupStepStatus.Failed, ShortenSummary(clean));
            AppendLog($"ОШИБКА: {clean}");
        }

        var entry = new BackupHistoryEntry
        {
            Id = Guid.NewGuid(),
            StartedAtUtc = startedAt,
            FinishedAtUtc = DateTimeOffset.UtcNow,
            ServerConnectionId = request.TargetProfile.Id,
            ServerName = request.TargetProfile.Name,
            ClusterUuid = request.TargetCluster.Uuid,
            ClusterName = request.TargetCluster.NameText,
            InfobaseUuid = request.TargetInfobase.Uuid,
            InfobaseName = request.TargetInfobase.NameText,
            PlatformVersion = request.TargetProfile.PlatformVersion,
            DbmsKind = targetDbms,
            DbServer = request.TargetInfobase.DbServer,
            DbName = request.TargetInfobase.DbName,
            DbUser = request.DbAuth.UseWindowsAuthentication ? null : (!string.IsNullOrWhiteSpace(request.DbAuth.UserName) ? request.DbAuth.UserName.Trim() : request.TargetInfobase.DbUser),
            Mode = format == BackupArtifactFormat.OneCDt ? BackupMode.DtOnly : BackupMode.SqlOnly,
            Trigger = "Восстановление",
            Status = status,
            StatusSummary = statusSummary,
            Artifacts =
            [
                new BackupArtifactInfo
                {
                    Format = format,
                    FilePath = request.SourceFilePath,
                    SizeBytes = TryGetFileSize(request.SourceFilePath),
                    Verified = false
                }
            ],
            Steps = steps,
            LogText = logBuffer.ToString()
        };

        historyStore.Append(entry);
        if (defaultEventLogEnabledProvider() && eventLogService is not null)
        {
            entry = TryWriteEventLogAndUpdateHistory(entry, AppendLog);
        }

        return entry;
    }

    private BackupHistoryEntry TryWriteEventLogAndUpdateHistory(BackupHistoryEntry entry, Action<string> appendLog)
    {
        try
        {
            var result = eventLogService!.WriteRunResult(entry);
            var line = result.Written
                ? $"Журнал событий Windows: записано Event ID {result.EventId} (источник {result.UsedSource})." + (string.IsNullOrWhiteSpace(result.Warning) ? string.Empty : $" {result.Warning}")
                : $"Журнал событий Windows: {result.Warning ?? "не удалось записать событие."}";
            appendLog(line);
            var updated = entry with
            {
                LogText = string.IsNullOrEmpty(entry.LogText)
                    ? $"[{DateTimeOffset.Now:HH:mm:ss}] {line}"
                    : entry.LogText + Environment.NewLine + $"[{DateTimeOffset.Now:HH:mm:ss}] {line}"
            };
            historyStore.Update(updated);
            return updated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var line = $"Журнал событий Windows: ошибка записи ({ex.Message}).";
            appendLog(line);
            return entry;
        }
    }

    private static void SkipPendingRetentionStep(List<BackupStepRecord> steps, string detail)
    {
        var idx = steps.FindIndex(static s => s.Name.StartsWith("Ротация старых копий", StringComparison.OrdinalIgnoreCase) && s.Status == BackupStepStatus.Pending);
        if (idx >= 0)
            steps[idx] = steps[idx] with { Status = BackupStepStatus.Skipped, Detail = detail };
    }

    private async Task ApplyInfobaseLockAsync(BackupExecutionRequest request, CancellationToken ct)
    {
        var target = new OneCInfobaseTarget(request.Profile.Id, request.Cluster.Uuid, request.Infobase.Uuid, request.Infobase.Name);
        var options = new OneCInfobaseUpdateOptions
        {
            SessionsDeny = true,
            ScheduledJobsDeny = true,
            DeniedFrom = string.Empty,
            DeniedTo = string.Empty,
            PermissionCode = string.IsNullOrWhiteSpace(request.PermissionCode) ? "backup" : request.PermissionCode.Trim(),
            DeniedMessage = string.IsNullOrWhiteSpace(request.LockMessage)
                ? "Выполняется резервное копирование информационной базы."
                : request.LockMessage.Trim()
        };
        await infobaseClient.UpdateAsync(
            request.Profile,
            target,
            options,
            request.ClusterAdminPassword,
            request.InfobaseAdminCredentials,
            databasePassword: null,
            cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task ReleaseInfobaseLockAsync(BackupExecutionRequest request, CancellationToken ct)
    {
        var target = new OneCInfobaseTarget(request.Profile.Id, request.Cluster.Uuid, request.Infobase.Uuid, request.Infobase.Name);
        var options = new OneCInfobaseUpdateOptions
        {
            SessionsDeny = false,
            ScheduledJobsDeny = false,
            DeniedFrom = string.Empty,
            DeniedTo = string.Empty,
            DeniedMessage = string.Empty,
            PermissionCode = string.Empty
        };
        await infobaseClient.UpdateAsync(
            request.Profile,
            target,
            options,
            request.ClusterAdminPassword,
            request.InfobaseAdminCredentials,
            databasePassword: null,
            cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task<int> TerminateActiveSessionsAsync(
        OneCServerConnectionProfile profile,
        string clusterUuid,
        string infobaseUuid,
        string? clusterAdminPassword,
        string reason,
        Action<string> appendLog,
        CancellationToken ct)
    {
        var sessions = await sessionClient.ReadInfobaseSessionsAsync(
            profile,
            clusterUuid,
            infobaseUuid,
            clusterAdminPassword,
            ct).ConfigureAwait(false);
        if (sessions.Count == 0)
        {
            appendLog("Активных сеансов для завершения нет.");
            return 0;
        }

        var targets = sessions.Select(s => new OneCSessionTarget(profile.Id, clusterUuid, s)).ToArray();
        var results = await sessionClient.TerminateAsync(profile, clusterAdminPassword, targets, reason, ct).ConfigureAwait(false);
        var ok = results.Count(static r => r.Success);
        var failed = results.Count - ok;
        appendLog(failed == 0
            ? $"Завершено активных сеансов: {ok}."
            : $"Завершено сеансов: {ok}, с ошибкой: {failed}.");
        return ok;
    }

    private void SaveRememberedPasswordIfRequested(BackupExecutionRequest request, BackupDbmsKind dbms)
    {
        if (!request.DbAuth.RememberPassword || request.DbAuth.UseWindowsAuthentication || string.IsNullOrEmpty(request.DbAuth.Password))
            return;
        var user = !string.IsNullOrWhiteSpace(request.DbAuth.UserName) ? request.DbAuth.UserName : request.Infobase.DbUser;
        if (string.IsNullOrWhiteSpace(user))
            return;
        var key = BackupCommandBuilder.BuildDatabaseCredentialKey(dbms, request.Infobase.DbServer, request.Infobase.DbName, user);
        try { credentialStore.SavePassword(key, request.DbAuth.Password); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Trace.WriteLine($"Failed to persist backup DB password: {ex.Message}");
        }
    }

    private static List<BackupStepRecord> BuildPlannedSteps(BackupExecutionRequest request, BackupDbmsKind dbms)
    {
        var steps = new List<BackupStepRecord>
        {
            new() { Name = "Проверка утилит и подключения к СУБД", Status = BackupStepStatus.Pending }
        };

        if (request.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
        {
            steps.Add(new()
            {
                Name = dbms == BackupDbmsKind.PostgreSql
                    ? $"PostgreSQL pg_dump -Fc ({request.Infobase.DbName ?? request.Infobase.NameText})"
                    : $"MS SQL BACKUP DATABASE [{request.Infobase.DbName ?? request.Infobase.NameText}]",
                Status = BackupStepStatus.Pending
            });
            if (request.VerifyAfter)
            {
                steps.Add(new()
                {
                    Name = dbms == BackupDbmsKind.PostgreSql
                        ? "Проверка архива (pg_restore --list)"
                        : "Проверка целостности (RESTORE VERIFYONLY)",
                    Status = BackupStepStatus.Pending
                });
            }
        }

        if (request.Mode == BackupMode.SqlOnly && request.LockInfobaseBeforeDt && request.KeepLockAfterBackup)
        {
            steps.Add(new() { Name = "Блокировка ИБ для обновления (rac)", Status = BackupStepStatus.Pending });
        }

        if (request.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt)
        {
            if (request.LockInfobaseBeforeDt)
            {
                steps.Add(new() { Name = "Блокировка новых сеансов и регл. заданий (rac)", Status = BackupStepStatus.Pending });
                if (request.TerminateSessionsBeforeDt)
                    steps.Add(new() { Name = "Завершение активных сеансов (rac)", Status = BackupStepStatus.Pending });
            }

            steps.Add(new() { Name = $"Выгрузка .dt через ibcmd ({request.Profile.PlatformVersion})", Status = BackupStepStatus.Pending });

            if (request.LockInfobaseBeforeDt)
            {
                steps.Add(new()
                {
                    Name = request.KeepLockAfterBackup
                        ? "Блокировка ИБ сохранена для обновления"
                        : "Снятие блокировки ИБ (finally)",
                    Status = BackupStepStatus.Pending
                });
            }
        }

        if (request.RetentionPolicy is { IsEnabled: true } policy)
        {
            steps.Add(new()
            {
                Name = $"Ротация старых копий ({policy.DisplayText})",
                Status = BackupStepStatus.Pending
            });
        }

        return steps;
    }

    private static BackupPreflightCheckItem CheckLocalDirectoryAndSpace(string title, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new(title, false, false, "Укажите каталог назначения.");

        try
        {
            var trimmed = path.Trim();
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
                return new(title, true, false, $"Сетевой путь «{trimmed}» (место на диске проверяется при записи).");

            var root = Path.GetPathRoot(Path.GetFullPath(trimmed));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    var free = drive.AvailableFreeSpace;
                    var low = free < 2L * 1024 * 1024 * 1024;
                    return new(title, true, low,
                        $"Свободно на {drive.Name}: {BackupCommandBuilder.FormatByteSize(free)}" + (low ? " (мало свободного места)." : "."));
                }
            }

            return new(title, true, false, trimmed);
        }
        catch (Exception ex)
        {
            return new(title, false, false, $"Некорректный путь: {ex.Message}");
        }
    }

    private static string? ResolvePgRestorePath(string? configuredPath, string? discoveredRestorePath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var trimmed = configuredPath.Trim();
            if (trimmed.EndsWith("pg_restore.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed))
                return trimmed;
            if (trimmed.EndsWith("pg_dump.exe", StringComparison.OrdinalIgnoreCase))
            {
                var sibling = Path.Combine(Path.GetDirectoryName(trimmed) ?? string.Empty, "pg_restore.exe");
                if (File.Exists(sibling)) return sibling;
            }
        }

        return discoveredRestorePath;
    }

    private static long? TryGetFileSize(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            return info.Exists ? info.Length : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void MarkRunningStepAs(List<BackupStepRecord> steps, BackupStepStatus status, string detail)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Status == BackupStepStatus.Running)
                steps[i] = steps[i] with { Status = status, Detail = detail };
        }
    }

    private static string ShortenSummary(string text)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var combined = lines.Length > 0 ? lines[0] : text;
        return combined.Length > 340 ? combined[..340] + "…" : combined;
    }

    private static string RedactSecrets(string text, BackupExecutionRequest request)
        => SecretRedactor.Redact(
            SecretRedactor.RedactCommandLineSecrets(text),
            request.DbAuth.Password,
            request.ClusterAdminPassword,
            request.InfobaseAdminCredentials?.Password);
}
