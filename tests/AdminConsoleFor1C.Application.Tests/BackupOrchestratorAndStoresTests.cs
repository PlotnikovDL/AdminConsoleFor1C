using System.Runtime.Versioning;
using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Settings;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class BackupOrchestratorAndStoresTests : IDisposable
{
    private readonly string tempDir;

    public BackupOrchestratorAndStoresTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "ac1c-backup-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
        catch (Exception) { }
    }

    [Fact]
    public async Task ExecuteBackupAsync_SqlAndDt_LocksTerminatesAndUnlocksInFinally()
    {
        var fakeIbcmd = CreateDummyFile("ibcmd.exe");
        var sqlEngine = new FakeSqlBackupEngine { Express = true };
        var ibcmdEngine = new FakeIbcmdBackupEngine();
        var ibClient = new FakeInfobaseClient();
        var sessionClient = new FakeSessionClient();
        var history = new JsonBackupHistoryStore(Path.Combine(tempDir, "history.json"));
        var creds = new DpapiBackupCredentialStore(Path.Combine(tempDir, "creds.dat"));

        var orchestrator = new OneCBackupOrchestrator(
            new FakeToolLocator(fakeIbcmd, null, null),
            sqlEngine,
            ibcmdEngine,
            ibClient,
            sessionClient,
            history,
            creds);

        var req = CreateRequest(BackupMode.SqlAndDt, "MSSQLServer", lockBeforeDt: true, terminateSessions: true, keepLockAfter: false, rememberPwd: true);
        var entry = await orchestrator.ExecuteBackupAsync(req);

        Assert.Equal(BackupRunStatus.Succeeded, entry.Status);
        Assert.Equal(2, entry.Artifacts.Count);
        Assert.True(sqlEngine.LastBackupIsExpress);
        Assert.True(sqlEngine.VerifyCalled);
        Assert.Equal(1, ibcmdEngine.DumpCalls);
        Assert.Equal(2, ibClient.Updates.Count);
        Assert.True(ibClient.Updates[0].SessionsDeny);
        Assert.False(ibClient.Updates[1].SessionsDeny);
        Assert.Equal(1, sessionClient.TerminateCalls);
        Assert.DoesNotContain("SecretDbPwd99", entry.LogText);
        Assert.DoesNotContain("SecretIbPwd99", entry.LogText);

        var credKey = BackupCommandBuilder.BuildDatabaseCredentialKey(BackupDbmsKind.MsSqlServer, req.Infobase.DbServer, req.Infobase.DbName, "svc_1c");
        Assert.Equal("SecretDbPwd99", creds.GetPassword(credKey));
        Assert.Single(history.Load());
    }

    [Fact]
    public async Task ExecuteBackupAsync_WhenIbcmdFails_StillReleasesLockInFinally()
    {
        var fakeIbcmd = CreateDummyFile("ibcmd.exe");
        var ibcmdEngine = new FakeIbcmdBackupEngine { ThrowOnDump = new InvalidOperationException("Активный сеанс Конфигуратора") };
        var ibClient = new FakeInfobaseClient();
        var history = new JsonBackupHistoryStore(Path.Combine(tempDir, "history-fail.json"));

        var orchestrator = new OneCBackupOrchestrator(
            new FakeToolLocator(fakeIbcmd, null, null),
            new FakeSqlBackupEngine(),
            ibcmdEngine,
            ibClient,
            new FakeSessionClient(),
            history);

        var req = CreateRequest(BackupMode.DtOnly, "MSSQLServer", lockBeforeDt: true, terminateSessions: false, keepLockAfter: false);
        var entry = await orchestrator.ExecuteBackupAsync(req);

        Assert.Equal(BackupRunStatus.Failed, entry.Status);
        Assert.Equal(2, ibClient.Updates.Count);
        Assert.True(ibClient.Updates[0].SessionsDeny);
        Assert.False(ibClient.Updates[1].SessionsDeny);
        Assert.Contains("finally", entry.LogText, StringComparison.OrdinalIgnoreCase);
        Assert.Single(history.Load());
    }

    [Fact]
    public async Task ExecuteBackupAsync_KeepLockAfterBackup_DoesNotUnlockInfobase()
    {
        var fakeIbcmd = CreateDummyFile("ibcmd.exe");
        var ibClient = new FakeInfobaseClient();
        var history = new JsonBackupHistoryStore(Path.Combine(tempDir, "history-keep.json"));

        var orchestrator = new OneCBackupOrchestrator(
            new FakeToolLocator(fakeIbcmd, null, null),
            new FakeSqlBackupEngine(),
            new FakeIbcmdBackupEngine(),
            ibClient,
            new FakeSessionClient(),
            history);

        var req = CreateRequest(BackupMode.DtOnly, "MSSQLServer", lockBeforeDt: true, terminateSessions: false, keepLockAfter: true);
        var entry = await orchestrator.ExecuteBackupAsync(req);

        Assert.Equal(BackupRunStatus.Succeeded, entry.Status);
        Assert.Single(ibClient.Updates);
        Assert.True(ibClient.Updates[0].SessionsDeny);
    }

    [Fact]
    public async Task ExecuteBackupAsync_PostgreSql_RunsPgDumpAndPgRestoreList()
    {
        var fakePgDump = CreateDummyFile("pg_dump.exe");
        var fakePgRestore = CreateDummyFile("pg_restore.exe");
        var sqlEngine = new FakeSqlBackupEngine();
        var history = new JsonBackupHistoryStore(Path.Combine(tempDir, "history-pg.json"));

        var orchestrator = new OneCBackupOrchestrator(
            new FakeToolLocator(null, fakePgDump, fakePgRestore),
            sqlEngine,
            new FakeIbcmdBackupEngine(),
            new FakeInfobaseClient(),
            new FakeSessionClient(),
            history);

        var req = CreateRequest(BackupMode.SqlOnly, "PostgreSQL", lockBeforeDt: false, terminateSessions: false, keepLockAfter: false);
        var entry = await orchestrator.ExecuteBackupAsync(req);

        Assert.Equal(BackupRunStatus.Succeeded, entry.Status);
        Assert.True(entry.IsVerified);
        Assert.True(sqlEngine.PgDumpCalled);
        Assert.True(sqlEngine.PgVerifyCalled);
        Assert.Equal(BackupArtifactFormat.PostgreSqlDump, entry.Artifacts[0].Format);
    }

    [Fact]
    public async Task VerifyArtifactAsync_DispatchesByActualFileExtension_NeverRunsSqlVerifyOnDt()
    {
        var dtFile = Path.Combine(tempDir, "zup_prod.dt");
        File.WriteAllBytes(dtFile, Encoding.ASCII.GetBytes("1CIBDmpF0123456789abcdef"));

        var sqlEngine = new FakeSqlBackupEngine();
        var realIbcmdEngine = new IbcmdBackupEngine();
        var history = new JsonBackupHistoryStore(Path.Combine(tempDir, "history-verify.json"));
        var entry = new BackupHistoryEntry
        {
            ServerName = "SRV-1C-01",
            ClusterUuid = "c1",
            ClusterName = "Main",
            InfobaseUuid = "i1",
            InfobaseName = "zup_prod",
            DbmsKind = BackupDbmsKind.MsSqlServer,
            DbServer = @"SRV-SQL\PROD",
            DbName = "zup_db",
            Mode = BackupMode.DtOnly,
            Status = BackupRunStatus.Succeeded,
            Artifacts = [new BackupArtifactInfo { Format = BackupArtifactFormat.OneCDt, FilePath = dtFile }]
        };
        history.Append(entry);

        var orchestrator = new OneCBackupOrchestrator(
            new FakeToolLocator(null, null, null),
            sqlEngine,
            realIbcmdEngine,
            new FakeInfobaseClient(),
            new FakeSessionClient(),
            history);

        var res = await orchestrator.VerifyArtifactAsync(new BackupVerificationRequest
        {
            HistoryEntry = entry,
            ArtifactPath = dtFile
        });

        Assert.True(res.Succeeded);
        Assert.Equal(BackupArtifactFormat.OneCDt, res.Format);
        Assert.False(string.IsNullOrWhiteSpace(res.Sha256));
        Assert.False(sqlEngine.VerifyCalled);

        var updated = history.Load().Single();
        Assert.True(updated.IsVerified);
        Assert.Contains("SHA-256", updated.LogText);
    }

    [Fact]
    public async Task ExecuteRestoreAsync_EnforcesConfirmationNameAndFormatCompatibility()
    {
        var orchestrator = new OneCBackupOrchestrator(
            new FakeToolLocator(CreateDummyFile("ibcmd.exe"), null, null),
            new FakeSqlBackupEngine(),
            new FakeIbcmdBackupEngine(),
            new FakeInfobaseClient(),
            new FakeSessionClient(),
            new JsonBackupHistoryStore(Path.Combine(tempDir, "history-restore.json")));

        var baseReq = new BackupRestoreRequest
        {
            TargetProfile = CreateProfile(),
            TargetCluster = new OneCClusterInfo { Uuid = "22222222-2222-2222-2222-222222222222", Name = "Main" },
            TargetInfobase = new OneCInfobaseSummaryInfo
            {
                Uuid = "11111111-1111-1111-1111-111111111111",
                Name = "erp_stage",
                Dbms = "PostgreSQL",
                DbServer = "srv-pg-01",
                DbName = "erp_stage_db"
            },
            SourceFilePath = @"D:\Backups\erp.bak",
            ConfirmedInfobaseName = "wrong_name"
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.ExecuteRestoreAsync(baseReq));
        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.ExecuteRestoreAsync(baseReq with { ConfirmedInfobaseName = "erp_stage" }));
    }

    [Fact]
    public void JsonBackupHistoryStore_RecoversFromCorruptJson_AndSupportsCrud()
    {
        var path = Path.Combine(tempDir, "corrupt-history.json");
        File.WriteAllText(path, "{ broken json");
        string? warning = null;
        var store = new JsonBackupHistoryStore(path, w => warning = w);

        Assert.Empty(store.Load());
        Assert.NotNull(warning);
        Assert.True(File.Exists(path + ".corrupt.bak"));

        var e = new BackupHistoryEntry
        {
            ServerName = "S1",
            ClusterUuid = "c",
            ClusterName = "C1",
            InfobaseUuid = "i",
            InfobaseName = "buh",
            Status = BackupRunStatus.Succeeded
        };
        store.Append(e);
        Assert.Single(store.Load());

        store.Update(e with { IsVerified = true });
        Assert.True(store.Load()[0].IsVerified);

        store.Delete(e.Id);
        Assert.Empty(store.Load());
    }

    [Fact]
    public void SqlBackupEngine_BuildMsSqlConnectionString_RespectsAuthAndTrustCert()
    {
        var winConn = SqlBackupEngine.BuildMsSqlConnectionString(@"SRV-SQL\PROD", "master",
            new BackupDatabaseAuth { UseWindowsAuthentication = true, TrustServerCertificate = true });
        Assert.Contains("Integrated Security=True", winConn, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Trust Server Certificate=True", winConn, StringComparison.OrdinalIgnoreCase);

        var sqlConn = SqlBackupEngine.BuildMsSqlConnectionString(@"SRV-SQL\PROD", "master",
            new BackupDatabaseAuth { UseWindowsAuthentication = false, UserName = "sa", Password = "pwd", TrustServerCertificate = false });
        Assert.Contains("User ID=sa", sqlConn, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Trust Server Certificate=False", sqlConn, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void JsonAppSettingsStore_PersistsBackupDefaults()
    {
        var path = Path.Combine(tempDir, "settings.json");
        var store = new JsonAppSettingsStore(path);
        store.Save(new AppSettings
        {
            BackupDefaultRootDirectory = @"E:\1CBackups",
            BackupDefaultSqlDirectory = @"\\nas\sql",
            PgDumpExecutablePath = @"C:\PostgreSQL\16\bin\pg_dump.exe",
            BackupDefaultCopyOnly = false,
            BackupDefaultCompression = false,
            BackupDefaultTrustServerCertificate = false,
            BackupCommandTimeoutMinutes = 90
        });

        var reloaded = new JsonAppSettingsStore(path).Load();
        Assert.Equal(@"E:\1CBackups", reloaded.BackupDefaultRootDirectory);
        Assert.Equal(@"\\nas\sql", reloaded.BackupDefaultSqlDirectory);
        Assert.Equal(@"C:\PostgreSQL\16\bin\pg_dump.exe", reloaded.PgDumpExecutablePath);
        Assert.False(reloaded.BackupDefaultCopyOnly);
        Assert.False(reloaded.BackupDefaultCompression);
        Assert.False(reloaded.BackupDefaultTrustServerCertificate);
        Assert.Equal(90, reloaded.BackupCommandTimeoutMinutes);
    }

    private string CreateDummyFile(string name)
    {
        var p = Path.Combine(tempDir, name);
        File.WriteAllText(p, "stub");
        return p;
    }

    private static OneCServerConnectionProfile CreateProfile() => new()
    {
        Name = "SRV-1C-01",
        Host = "srv-1c-01",
        PlatformDirectory = @"C:\Program Files\1cv8\8.3.27.1688\bin",
        PlatformVersion = "8.3.27.1688"
    };

    private BackupExecutionRequest CreateRequest(
        BackupMode mode,
        string dbms,
        bool lockBeforeDt,
        bool terminateSessions,
        bool keepLockAfter,
        bool rememberPwd = false)
        => new()
        {
            Profile = CreateProfile(),
            Cluster = new OneCClusterInfo { Uuid = "22222222-2222-2222-2222-222222222222", Name = "Main" },
            Infobase = new OneCInfobaseSummaryInfo
            {
                Uuid = "11111111-1111-1111-1111-111111111111",
                Name = "erp_prod",
                Dbms = dbms,
                DbServer = dbms == "PostgreSQL" ? "srv-pg-01 port=5432;" : @"SRV-SQL-01\PROD",
                DbName = "erp_prod_db",
                DbUser = "svc_1c"
            },
            Mode = mode,
            SqlDestinationDirectory = Path.Combine(tempDir, "sql"),
            DtDestinationDirectory = Path.Combine(tempDir, "dt"),
            CopyOnly = true,
            Compression = true,
            Checksum = true,
            VerifyAfter = true,
            LockInfobaseBeforeDt = lockBeforeDt,
            TerminateSessionsBeforeDt = terminateSessions,
            KeepLockAfterBackup = keepLockAfter,
            DbAuth = new BackupDatabaseAuth { UserName = "svc_1c", Password = "SecretDbPwd99", RememberPassword = rememberPwd },
            InfobaseAdminCredentials = new OneCInfobaseCredentials("Admin", "SecretIbPwd99")
        };

    private sealed class FakeToolLocator(string? ibcmd, string? pgDump, string? pgRestore) : IBackupToolLocator
    {
        public Task<BackupToolInventory> DiscoverAsync(string? preferredPlatformDirectory, string? targetPlatformVersion, string? configuredPgDumpPath, CancellationToken cancellationToken = default)
        {
            var matched = ibcmd is null ? null : new OneCAdministrationToolInfo { Kind = OneCAdministrationToolKind.Ibcmd, FilePath = ibcmd, Version = "8.3.27.1688" };
            return Task.FromResult(new BackupToolInventory(
                matched is null ? [] : [matched], matched, null, pgDump, pgRestore, "16.4"));
        }
    }

    private sealed class FakeSqlBackupEngine : ISqlBackupEngine
    {
        public bool Express { get; init; }
        public bool LastBackupIsExpress { get; private set; }
        public bool VerifyCalled { get; private set; }
        public bool PgDumpCalled { get; private set; }
        public bool PgVerifyCalled { get; private set; }

        public Task<SqlServerPreflightInfo> CheckMsSqlAsync(string dbServer, string dbName, BackupDatabaseAuth auth, CancellationToken cancellationToken = default)
            => Task.FromResult(new SqlServerPreflightInfo("16.0.1000", Express ? "Express Edition" : "Standard Edition", Express, true, "SIMPLE"));

        public Task<long?> ExecuteMsSqlBackupAsync(string dbServer, string dbName, string filePath, BackupDatabaseAuth auth, bool copyOnly, bool compression, bool checksum, bool isExpress, int timeoutSeconds, IProgress<(int Percent, string Message)>? progress, CancellationToken cancellationToken = default)
        {
            LastBackupIsExpress = isExpress;
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, "bak-data");
            progress?.Report((100, "100 percent processed."));
            return Task.FromResult<long?>(8L);
        }

        public Task VerifyMsSqlBackupAsync(string dbServer, string filePath, BackupDatabaseAuth auth, bool checksum, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
        {
            VerifyCalled = true;
            log?.Report("OK");
            return Task.CompletedTask;
        }

        public Task ExecuteMsSqlRestoreAsync(string dbServer, string dbName, string filePath, BackupDatabaseAuth auth, bool checksum, int timeoutSeconds, IProgress<(int Percent, string Message)>? progress, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task ExecutePgDumpAsync(string pgDumpPath, string host, int port, string? user, string? password, string dbName, string filePath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
        {
            PgDumpCalled = true;
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, "pg-dump-data");
            return Task.CompletedTask;
        }

        public Task<int> VerifyPgDumpAsync(string pgRestorePath, string filePath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
        {
            PgVerifyCalled = true;
            return Task.FromResult(42);
        }

        public Task ExecutePgRestoreAsync(string pgRestorePath, string host, int port, string? user, string? password, string dbName, string filePath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class FakeIbcmdBackupEngine : IIbcmdBackupEngine
    {
        public Exception? ThrowOnDump { get; init; }
        public int DumpCalls { get; private set; }

        public Task ExecuteDumpAsync(string ibcmdPath, OneCInfobaseSummaryInfo infobase, string? effectiveDbUser, string? dbPassword, OneCInfobaseCredentials? ibCreds, string outputPath, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
        {
            DumpCalls++;
            if (ThrowOnDump is not null) throw ThrowOnDump;
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllBytes(outputPath, Encoding.ASCII.GetBytes("1CIBDmpF-dummy-dt-content"));
            return Task.CompletedTask;
        }

        public Task ExecuteRestoreAsync(string ibcmdPath, OneCInfobaseSummaryInfo infobase, string? effectiveDbUser, string? dbPassword, OneCInfobaseCredentials? ibCreds, string sourcePath, bool force, int timeoutSeconds, IProgress<string>? log, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<BackupVerificationResult> VerifyDtFileAsync(string filePath, CancellationToken cancellationToken = default)
            => Task.FromResult(new BackupVerificationResult(true, BackupArtifactFormat.OneCDt, "OK", 100, "abc"));
    }

    private sealed class FakeInfobaseClient : IOneCInfobaseClient
    {
        public List<OneCInfobaseUpdateOptions> Updates { get; } = [];
        public Task<IReadOnlyList<OneCClusterInfo>> ReadAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OneCClusterInfo>>([]);
        public Task<string> CreateAsync(OneCServerConnectionProfile profile, OneCInfobaseCreationTarget target, OneCEmptyInfobaseOptions options, string? clusterPassword, string? databasePassword, CancellationToken cancellationToken = default)
            => Task.FromResult("new");
        public Task UpdateAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target, OneCInfobaseUpdateOptions options, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null, string? databasePassword = null, CancellationToken cancellationToken = default)
        {
            Updates.Add(options);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSessionClient : IOneCServerSessionClient
    {
        public int TerminateCalls { get; private set; }
        public Task<OneCServerSessionSnapshot> ReadAsync(OneCServerConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult(new OneCServerSessionSnapshot([], DateTimeOffset.UtcNow));
        public Task<IReadOnlyList<OneCSessionInfo>> ReadInfobaseSessionsAsync(OneCServerConnectionProfile profile, string clusterUuid, string infobaseUuid, string? password, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OneCSessionInfo>>([new OneCSessionInfo { Uuid = "33333333-3333-3333-3333-333333333333", InfobaseUuid = infobaseUuid, UserName = "User1" }]);
        public Task<IReadOnlyList<OneCSessionTerminationResult>> TerminateAsync(OneCServerConnectionProfile profile, string? password, IReadOnlyList<OneCSessionTarget> targets, string message, CancellationToken cancellationToken = default)
        {
            TerminateCalls++;
            return Task.FromResult<IReadOnlyList<OneCSessionTerminationResult>>(targets.Select(t => new OneCSessionTerminationResult(t.Session.Uuid, true, "OK")).ToArray());
        }
    }
}
