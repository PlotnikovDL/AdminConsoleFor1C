using System.Diagnostics;
using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Settings;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class BackupStage2Tests : IDisposable
{
    private readonly string tempDir;

    public BackupStage2Tests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "ac1c-backup-stage2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"BackupStage2Tests cleanup skipped: {ex.Message}");
            }
        }
    }

    [Fact]
    public void JsonBackupJobStore_SupportsCrudCorruptBackupAndExternalReload()
    {
        var path = Path.Combine(tempDir, "backup-jobs.json");
        var storeA = new JsonBackupJobStore(path);
        var storeB = new JsonBackupJobStore(path);

        var job = CreateSampleJob();
        storeA.Save(job);

        var loadedByB = storeB.Load();
        Assert.Single(loadedByB);
        Assert.Equal(job.Id, loadedByB[0].Id);

        // External modification via storeB must be visible to storeA immediately.
        var renamed = job with { Name = "Обновлённое задание", Enabled = false };
        storeB.Save(renamed);
        var reloadedByA = storeA.GetById(job.Id);
        Assert.NotNull(reloadedByA);
        Assert.Equal("Обновлённое задание", reloadedByA!.Name);
        Assert.False(reloadedByA.Enabled);

        storeA.Delete(job.Id);
        Assert.Empty(storeB.Load());

        // Corrupt JSON must be backed up to .corrupt.bak without crashing.
        File.WriteAllText(path, "{ broken json");
        var warnings = new List<string>();
        var storeC = new JsonBackupJobStore(path, warnings.Add);
        Assert.Empty(storeC.Load());
        Assert.True(File.Exists(path + ".corrupt.bak"));
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void JsonBackupHistoryStore_ReloadsExternalWritesWithoutOverwriting()
    {
        var path = Path.Combine(tempDir, "backup-history.json");
        var guiStore = new JsonBackupHistoryStore(path);
        var cliStore = new JsonBackupHistoryStore(path);

        var entry1 = CreateHistoryEntry("BaseA", "Вручную");
        guiStore.Append(entry1);

        // Overnight CLI process writes entry2 while GUI already cached entry1.
        var entry2 = CreateHistoryEntry("BaseB", "Расписание");
        cliStore.Append(entry2);

        // GUI appends entry3: both entry2 and entry1 must be preserved.
        var entry3 = CreateHistoryEntry("BaseC", "Вручную");
        guiStore.Append(entry3);

        var all = cliStore.Load();
        Assert.Equal(3, all.Count);
        Assert.Contains(all, e => e.Id == entry1.Id);
        Assert.Contains(all, e => e.Id == entry2.Id);
        Assert.Contains(all, e => e.Id == entry3.Id);
    }

    [Fact]
    public async Task Orchestrator_AppliesRetentionOnlyAfterSuccess_AndProtectsForeignFiles()
    {
        var destDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(destDir);

        var oldBak1 = Path.Combine(destDir, "UT_Prod_20261220_030000.bak");
        var oldBak2 = Path.Combine(destDir, "UT_Prod_20261221_030000.bak");
        var foreignFile = Path.Combine(destDir, "notes.bak");
        var otherBaseFile = Path.Combine(destDir, "Buh_20261219_030000.bak");
        File.WriteAllBytes(oldBak1, new byte[2048]);
        File.WriteAllBytes(oldBak2, new byte[2048]);
        File.WriteAllBytes(foreignFile, new byte[128]);
        File.WriteAllBytes(otherBaseFile, new byte[128]);

        var historyPath = Path.Combine(tempDir, "history-ret.json");
        var historyStore = new JsonBackupHistoryStore(historyPath);
        var retentionService = new BackupRetentionService(historyStore);
        var eventLog = new FakeEventLogService();
        var sqlEngine = new Stage2FakeSqlEngine();

        var orchestrator = new OneCBackupOrchestrator(
            new Stage2FakeToolLocator(),
            sqlEngine,
            new Stage2FakeIbcmdEngine(),
            new Stage2FakeInfobaseClient(),
            new Stage2FakeSessionClient(),
            historyStore,
            NullBackupCredentialStore.Instance,
            retentionService,
            eventLog,
            static () => true);

        var job = CreateSampleJob(destDir) with
        {
            Retention = new BackupRetentionPolicy { Kind = BackupRetentionKind.KeepLastCount, KeepCount = 2 }
        };

        var req = OneCBackupOrchestrator.BuildJobExecutionRequest(
            job,
            job.Target.ToFallbackProfile(),
            job.Target.ToFallbackCluster(),
            job.Target.ToFallbackInfobase(),
            "Расписание",
            "DbPwd123",
            null,
            null,
            null,
            60);

        var entry = await orchestrator.ExecuteBackupAsync(req);

        Assert.Equal(BackupRunStatus.Succeeded, entry.Status);
        Assert.NotNull(entry.Retention);
        Assert.Equal(1, entry.Retention!.DeletedCount);
        Assert.False(File.Exists(oldBak1)); // Oldest expired copy deleted
        Assert.True(File.Exists(oldBak2));  // Second newest kept (alongside current run = 2 total)
        Assert.True(File.Exists(foreignFile));   // Foreign file untouched
        Assert.True(File.Exists(otherBaseFile)); // Another base untouched
        Assert.Single(eventLog.WrittenEntries);
        Assert.Equal(entry.Id, eventLog.WrittenEntries[0].Id);
    }

    [Fact]
    public async Task Orchestrator_SkipsRetentionWhenBackupFails_AndRespectsEventLogOverride()
    {
        var destDir = Path.Combine(tempDir, "backups-fail");
        Directory.CreateDirectory(destDir);
        var oldBak = Path.Combine(destDir, "UT_Prod_20261220_030000.bak");
        File.WriteAllBytes(oldBak, new byte[1024]);

        var historyStore = new JsonBackupHistoryStore(Path.Combine(tempDir, "history-fail.json"));
        var retentionService = new BackupRetentionService(historyStore);
        var eventLog = new FakeEventLogService();
        var sqlEngine = new Stage2FakeSqlEngine { ThrowOnBackup = new InvalidOperationException("SQL timeout") };

        var orchestrator = new OneCBackupOrchestrator(
            new Stage2FakeToolLocator(),
            sqlEngine,
            new Stage2FakeIbcmdEngine(),
            new Stage2FakeInfobaseClient(),
            new Stage2FakeSessionClient(),
            historyStore,
            NullBackupCredentialStore.Instance,
            retentionService,
            eventLog,
            static () => true);

        var job = CreateSampleJob(destDir) with
        {
            Retention = new BackupRetentionPolicy { Kind = BackupRetentionKind.KeepLastCount, KeepCount = 1 },
            WriteEventLog = false // Explicit per-job override disables Event Log even when global is true
        };

        var req = OneCBackupOrchestrator.BuildJobExecutionRequest(
            job,
            job.Target.ToFallbackProfile(),
            job.Target.ToFallbackCluster(),
            job.Target.ToFallbackInfobase(),
            "Расписание",
            "DbPwd123",
            null,
            null,
            null,
            60);

        var entry = await orchestrator.ExecuteBackupAsync(req);

        Assert.Equal(BackupRunStatus.Failed, entry.Status);
        Assert.True(File.Exists(oldBak)); // Never deleted on failed backup!
        Assert.Contains(entry.Steps, static s => s.Name.StartsWith("Ротация", StringComparison.Ordinal) && s.Status == BackupStepStatus.Skipped);
        Assert.Empty(eventLog.WrittenEntries);
    }

    [Fact]
    public async Task BackupJobCommandRunner_HandlesArgsExitCodesDisabledAndBusyMutex()
    {
        var destDir = Path.Combine(tempDir, "cli-backups");
        Directory.CreateDirectory(destDir);

        var settingsStore = new InMemorySettingsStore(new AppSettings { BackupEventLogEnabled = true });
        var jobStore = new JsonBackupJobStore(Path.Combine(tempDir, "cli-jobs.json"));
        var historyStore = new JsonBackupHistoryStore(Path.Combine(tempDir, "cli-history.json"));
        var credStore = new DpapiBackupCredentialStore(Path.Combine(tempDir, "cli-creds.dat"));
        var eventLog = new FakeEventLogService();

        var orchestrator = new OneCBackupOrchestrator(
            new Stage2FakeToolLocator(),
            new Stage2FakeSqlEngine(),
            new Stage2FakeIbcmdEngine(),
            new Stage2FakeInfobaseClient(),
            new Stage2FakeSessionClient(),
            historyStore,
            credStore,
            new BackupRetentionService(historyStore),
            eventLog,
            () => settingsStore.Current.BackupEventLogEnabled);

        var job = CreateSampleJob(destDir) with { Enabled = false };
        jobStore.Save(job);

        var deps = new BackupJobCommandRunner.BackupJobRunnerDependencies(
            settingsStore,
            jobStore,
            credStore,
            NullOneCCredentialStore.Instance,
            orchestrator,
            InfobaseClient: null,
            _ => Task.FromResult<IReadOnlyList<OneCServerConnectionProfile>>([]),
            _ => { },
            _ => { });

        // Missing --job-id -> exit 2
        Assert.Equal(BackupJobCommandRunner.ExitCodeInvalidOrSkipped,
            await BackupJobCommandRunner.RunAsync([], deps));

        // Unknown job -> exit 2
        Assert.Equal(BackupJobCommandRunner.ExitCodeInvalidOrSkipped,
            await BackupJobCommandRunner.RunAsync(["--job-id", Guid.NewGuid().ToString("D")], deps));

        // Disabled job without --force -> exit 2
        Assert.Equal(BackupJobCommandRunner.ExitCodeInvalidOrSkipped,
            await BackupJobCommandRunner.RunAsync(["--job-id", job.Id.ToString("D")], deps));

        // Disabled job WITH --force -> exit 0
        var okCode = await BackupJobCommandRunner.RunAsync(["--job-id", job.Id.ToString("D"), "--trigger", "scheduled", "--force"], deps);
        Assert.Equal(BackupJobCommandRunner.ExitCodeSuccess, okCode);
        Assert.Single(historyStore.Load());
        Assert.Equal("Расписание", historyStore.Load()[0].Trigger);
        Assert.Single(eventLog.WrittenEntries);

        // Concurrent busy mutex (held on another thread because Mutex is thread-reentrant on the same thread) -> exit 3
        using var heldSignal = new ManualResetEventSlim(false);
        using var releaseSignal = new ManualResetEventSlim(false);
        var holder = Task.Run(() =>
        {
            using var busyMutex = new Mutex(initiallyOwned: true, $"Local\\AdminConsoleFor1C.BackupJob.{job.Id:N}");
            heldSignal.Set();
            releaseSignal.Wait(TimeSpan.FromSeconds(5));
            busyMutex.ReleaseMutex();
        });
        heldSignal.Wait(TimeSpan.FromSeconds(5));
        try
        {
            var busyCode = await BackupJobCommandRunner.RunAsync(["--job-id", job.Id.ToString("D"), "--force"], deps);
            Assert.Equal(BackupJobCommandRunner.ExitCodeAlreadyRunning, busyCode);
        }
        finally
        {
            releaseSignal.Set();
            await holder;
        }
    }

    [Fact]
    public void JsonAppSettingsStore_PersistsStage2BackupOptionsAndDefaultsLogonModeToStoredPassword()
    {
        var path = Path.Combine(tempDir, "settings-stage2.json");
        File.WriteAllText(path, """{"theme":"Dark"}""");

        var initialStore = new JsonAppSettingsStore(path);
        var loadedDefaults = initialStore.Load();
        Assert.Equal(BackupSchedulerLogonMode.StoredPassword, loadedDefaults.BackupDefaultSchedulerLogonMode);
        Assert.False(loadedDefaults.BackupEventLogEnabled);

        initialStore.Save(loadedDefaults with
        {
            BackupEventLogEnabled = true,
            BackupDefaultSchedulerLogonMode = BackupSchedulerLogonMode.InteractiveToken,
            BackupDefaultRetentionKind = BackupRetentionKind.KeepDays,
            BackupDefaultRetentionCount = 12,
            BackupDefaultRetentionDays = 30
        });

        var reloadedStore = new JsonAppSettingsStore(path);
        var reloaded = reloadedStore.Load();
        Assert.True(reloaded.BackupEventLogEnabled);
        Assert.Equal(BackupSchedulerLogonMode.InteractiveToken, reloaded.BackupDefaultSchedulerLogonMode);
        Assert.Equal(BackupRetentionKind.KeepDays, reloaded.BackupDefaultRetentionKind);
        Assert.Equal(12, reloaded.BackupDefaultRetentionCount);
        Assert.Equal(30, reloaded.BackupDefaultRetentionDays);
    }

    [Fact]
    public async Task RacInfobaseClient_ReadInfoAsync_TranslatesSilentMinusOneIntoRphostHint()
    {
        var profile = new OneCServerConnectionProfile
        {
            Name = "SRV-85",
            Host = "localhost",
            AgentPort = 6540,
            PlatformVersion = "8.5.1.1529",
            PlatformDirectory = @"C:\1cv8\8.5.1.1529\bin",
            RasMode = OneCRasConnectionMode.LocalManaged
        };
        var target = new OneCInfobaseTarget(
            profile.Id,
            "4d5bc12a-6ce8-425b-b515-fd8ddad98293",
            "3a7a04f1-5673-41ee-a91f-11c320add48d",
            "DemoTrade");
        var client = new RacInfobaseClient(new SilentRacFailFactory());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ReadInfoAsync(profile, target, clusterPassword: null));

        Assert.Contains("rphost.exe", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("-1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsTaskSchedulerService_FiltersSentinelDatesAndHasNotRunCode()
    {
        Assert.Null(WindowsTaskSchedulerService.ParseComDateTime(new DateTime(1899, 12, 30, 0, 0, 0)));
        Assert.Null(WindowsTaskSchedulerService.ParseComDateTime(new DateTime(1999, 11, 30, 0, 0, 0)));
        var valid = WindowsTaskSchedulerService.ParseComDateTime(new DateTime(2026, 12, 26, 3, 0, 0));
        Assert.NotNull(valid);
        Assert.Equal(2026, valid!.Value.Year);
        Assert.Equal(3, valid.Value.Hour);

        Assert.Null(WindowsTaskSchedulerService.NormalizeLastTaskResult(valid, WindowsTaskSchedulerService.SchedSTaskHasNotRun));
        Assert.Null(WindowsTaskSchedulerService.NormalizeLastTaskResult(null, 0));
        Assert.Equal(0, WindowsTaskSchedulerService.NormalizeLastTaskResult(valid, 0));
        Assert.Equal(1, WindowsTaskSchedulerService.NormalizeLastTaskResult(valid, 1));
    }

    [Fact]
    public void WindowsTaskSchedulerService_TranslatesSidAndFallsBackToAuthor()
    {
        const string systemSidXml = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>SRV-1C\Admin</Author></RegistrationInfo>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><LogonType>Password</LogonType></Principal></Principals>
            </Task>
            """;
        WindowsTaskSchedulerService.ParsePrincipalFromXml(systemSidXml, out var resolvedSystem, out var logonMode);
        Assert.Equal(BackupSchedulerLogonMode.StoredPassword, logonMode);
        Assert.False(string.IsNullOrWhiteSpace(resolvedSystem));
        Assert.DoesNotContain("S-1-5-18", resolvedSystem!, StringComparison.OrdinalIgnoreCase);

        const string unmappedSidXml = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>CORP\BackupUser</Author></RegistrationInfo>
              <Principals><Principal id="Author"><UserId>S-1-5-21-999999999-888888888-777777777-55555</UserId><LogonType>InteractiveToken</LogonType></Principal></Principals>
            </Task>
            """;
        WindowsTaskSchedulerService.ParsePrincipalFromXml(unmappedSidXml, out var fallbackAuthor, out var interactiveMode);
        Assert.Equal(BackupSchedulerLogonMode.InteractiveToken, interactiveMode);
        Assert.Equal(@"CORP\BackupUser", fallbackAuthor);
    }

    [Fact]
    public async Task WindowsTaskSchedulerService_QueryManagedTasksAsync_DoesNotThrowOnLiveCom()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var service = new WindowsTaskSchedulerService();
        var tasks = await service.QueryManagedTasksAsync();
        Assert.NotNull(tasks);
        foreach (var state in tasks.Values)
        {
            Assert.True(state.Exists);
            Assert.True(BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(state.TaskName));
            if (state.LastRunTime is { } lastRun)
                Assert.True(lastRun.Year >= 2000);
            Assert.NotEqual(WindowsTaskSchedulerService.SchedSTaskHasNotRun, state.LastTaskResult);
            if (!string.IsNullOrWhiteSpace(state.UserId))
                Assert.False(state.UserId.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase));
        }
    }

    private sealed class SilentRacFailFactory : IOneCRasSessionFactory
    {
        public Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken = default)
            => Task.FromResult<IOneCRasSession>(new SilentRacFailSession());
    }

    private sealed class SilentRacFailSession : IOneCRasSession
    {
        public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
            => throw new RacCommandFailedException(-1, "Команда rac.exe завершилась с кодом -1 без сообщения.", hasDiagnosticOutput: false, isTransportFailure: false);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static BackupJobProfile CreateSampleJob(string? sqlDir = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "УТ - ночной бэкап",
        Enabled = true,
        Target = new BackupJobTargetSnapshot
        {
            ServerConnectionId = Guid.NewGuid(),
            ServerName = "SRV-1C-01:1540",
            Host = "SRV-1C-01",
            ClusterUuid = "c1",
            ClusterName = "Main",
            InfobaseUuid = "i1",
            InfobaseName = "UT_Prod",
            PlatformVersion = "8.3.27.2214",
            Dbms = "MSSQLServer",
            DbmsKind = BackupDbmsKind.MsSqlServer,
            DbServer = "SRV-SQL-01",
            DbName = "ut_prod_db",
            DbUser = "sa"
        },
        Mode = BackupMode.SqlOnly,
        SqlDestinationDirectory = sqlDir ?? @"C:\Backups\SQL\UT_Prod",
        Schedule = new BackupScheduleConfig { Kind = BackupScheduleKind.Daily, Hour = 3, Minute = 0 }
    };

    private static BackupHistoryEntry CreateHistoryEntry(string baseName, string trigger) => new()
    {
        StartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
        FinishedAtUtc = DateTimeOffset.UtcNow,
        ServerConnectionId = Guid.NewGuid(),
        ServerName = "SRV-1C-01:1540",
        ClusterUuid = "c1",
        ClusterName = "Main",
        InfobaseUuid = Guid.NewGuid().ToString("D"),
        InfobaseName = baseName,
        DbmsKind = BackupDbmsKind.MsSqlServer,
        Mode = BackupMode.SqlOnly,
        Trigger = trigger,
        Status = BackupRunStatus.Succeeded,
        StatusSummary = "Успешно"
    };

    private sealed class FakeEventLogService : IBackupEventLogService
    {
        public List<BackupHistoryEntry> WrittenEntries { get; } = [];
        public bool IsSourceRegistered() => true;
        public Task EnsureSourceRegisteredAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BackupEventLogWriteResult WriteRunResult(BackupHistoryEntry entry)
        {
            WrittenEntries.Add(entry);
            return new BackupEventLogWriteResult(true, BackupEventLogFormatter.EventSourceName, BackupEventLogFormatter.BackupSucceededEventId);
        }
        public BackupEventLogWriteResult WriteTestEntry()
            => new(true, BackupEventLogFormatter.EventSourceName, BackupEventLogFormatter.TestEventId);
    }

    private sealed class InMemorySettingsStore(AppSettings initial) : IAppSettingsStore
    {
        public string SettingsFilePath => "in-memory-settings.json";
        public AppSettings Current { get; private set; } = initial.Normalize();
        public string? LastLoadWarning => null;
        public event EventHandler<AppSettings>? SettingsChanged;
        public AppSettings Load() => Current;
        public void Save(AppSettings settings) { Current = settings.Normalize(); SettingsChanged?.Invoke(this, Current); }
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) { Save(settings); return Task.CompletedTask; }
        public AppSettings Update(Func<AppSettings, AppSettings> updater) { Save(updater(Current)); return Current; }
        public void ClearLoadWarning() { }
    }

    private sealed class Stage2FakeToolLocator : IBackupToolLocator
    {
        public Task<BackupToolInventory> DiscoverAsync(string? preferredPlatformDirectory, string? targetPlatformVersion, string? configuredPgDumpPath, CancellationToken cancellationToken = default)
            => Task.FromResult(new BackupToolInventory([], null, null, null, null, null));
    }

    private sealed class Stage2FakeSqlEngine : ISqlBackupEngine
    {
        public Exception? ThrowOnBackup { get; init; }

        public Task<SqlServerPreflightInfo> CheckMsSqlAsync(string dbServer, string dbName, BackupDatabaseAuth auth, CancellationToken cancellationToken = default)
            => Task.FromResult(new SqlServerPreflightInfo("16.0", "Standard Edition", false, true, "SIMPLE", @"C:\Backups"));

        public Task<long?> ExecuteMsSqlBackupAsync(string dbServer, string dbName, string filePath, BackupDatabaseAuth auth, bool copyOnly, bool compression, bool checksum, bool isExpress, int timeoutSeconds, IProgress<(int Percent, string Message)>? progress, CancellationToken cancellationToken = default)
        {
            if (ThrowOnBackup is not null)
                throw ThrowOnBackup;
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(filePath, new byte[4096]);
            return Task.FromResult<long?>(4096);
        }

        public Task VerifyMsSqlBackupAsync(string dbServer, string filePath, BackupDatabaseAuth auth, bool checksum, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task ExecuteMsSqlRestoreAsync(string dbServer, string dbName, string filePath, BackupDatabaseAuth auth, bool checksum, int timeoutSeconds, IProgress<(int Percent, string Message)>? progress, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task ExecutePgDumpAsync(string pgDumpPath, string host, int port, string? user, string? password, string dbName, string filePath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<int> VerifyPgDumpAsync(string pgRestorePath, string filePath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.FromResult(10);

        public Task ExecutePgRestoreAsync(string pgRestorePath, string host, int port, string? user, string? password, string dbName, string filePath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class Stage2FakeIbcmdEngine : IIbcmdBackupEngine
    {
        public Task ExecuteDumpAsync(string ibcmdPath, OneCInfobaseSummaryInfo infobase, string? effectiveDbUser, string? dbPassword, OneCInfobaseCredentials? ibCreds, string outputPath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task ExecuteRestoreAsync(string ibcmdPath, OneCInfobaseSummaryInfo infobase, string? effectiveDbUser, string? dbPassword, OneCInfobaseCredentials? ibCreds, string sourcePath, bool force, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<BackupVerificationResult> VerifyDtFileAsync(string filePath, CancellationToken cancellationToken = default)
            => Task.FromResult(new BackupVerificationResult(true, BackupArtifactFormat.OneCDt, "OK"));
    }

    private sealed class Stage2FakeInfobaseClient : IOneCInfobaseClient
    {
        public Task<IReadOnlyList<OneCClusterInfo>> ReadAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OneCClusterInfo>>([]);
        public Task<OneCInfobaseSummaryInfo> ReadInfoAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new OneCInfobaseSummaryInfo { Uuid = target.InfobaseUuid, Name = target.InfobaseUuid });
        public Task<string> CreateAsync(OneCServerConnectionProfile profile, OneCInfobaseCreationTarget target, OneCEmptyInfobaseOptions options, string? clusterPassword, string? databasePassword, CancellationToken cancellationToken = default)
            => Task.FromResult("new-uuid");
        public Task UpdateAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target, OneCInfobaseUpdateOptions options, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null, string? databasePassword = null, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task DropAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target, OneCInfobaseDropOptions options, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class Stage2FakeSessionClient : IOneCServerSessionClient
    {
        public Task<OneCServerSessionSnapshot> ReadAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult(new OneCServerSessionSnapshot([], DateTimeOffset.UtcNow));
        public Task<IReadOnlyList<OneCSessionInfo>> ReadInfobaseSessionsAsync(OneCServerConnectionProfile profile, string clusterUuid, string infobaseUuid, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OneCSessionInfo>>([]);
        public Task<IReadOnlyList<OneCSessionTerminationResult>> TerminateAsync(OneCServerConnectionProfile profile, string? password, IReadOnlyList<OneCSessionTarget> targets, string message, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OneCSessionTerminationResult>>([]);
    }
}
