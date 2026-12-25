using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Application.Services;

public interface IBackupCredentialStore
{
    bool HasPassword(string key);
    string? GetPassword(string key);
    void SavePassword(string key, string password);
    void DeletePassword(string key);
}

public sealed class NullBackupCredentialStore : IBackupCredentialStore
{
    public static NullBackupCredentialStore Instance { get; } = new();
    public bool HasPassword(string key) => false;
    public string? GetPassword(string key) => null;
    public void SavePassword(string key, string password) { }
    public void DeletePassword(string key) { }
}

public interface IBackupHistoryStore
{
    string HistoryFilePath { get; }
    IReadOnlyList<BackupHistoryEntry> Load();
    void Append(BackupHistoryEntry entry);
    void Update(BackupHistoryEntry entry);
    void Delete(Guid entryId);
    void Clear();
}

public interface IBackupJobStore
{
    string JobsFilePath { get; }
    IReadOnlyList<BackupJobProfile> Load();
    BackupJobProfile? GetById(Guid jobId);
    void Save(BackupJobProfile job);
    void Delete(Guid jobId);
}

public interface IWindowsTaskSchedulerService
{
    Task<IReadOnlyDictionary<string, BackupScheduledTaskState>> QueryManagedTasksAsync(CancellationToken cancellationToken = default);
    Task<BackupScheduledTaskState> GetTaskStateAsync(string taskName, CancellationToken cancellationToken = default);
    Task RegisterOrUpdateTaskAsync(BackupTaskRegistrationRequest request, string? windowsPassword = null, CancellationToken cancellationToken = default);
    Task SetTaskEnabledAsync(string taskName, bool enabled, CancellationToken cancellationToken = default);
    Task DeleteTaskAsync(string taskName, CancellationToken cancellationToken = default);
}

public interface IBackupRetentionService
{
    Task<BackupRetentionSummary> ApplyRetentionAsync(
        BackupHistoryEntry completedEntry,
        BackupRetentionPolicy policy,
        Action<string>? appendLog = null,
        CancellationToken cancellationToken = default);
}

public interface IBackupEventLogService
{
    bool IsSourceRegistered();
    Task EnsureSourceRegisteredAsync(CancellationToken cancellationToken = default);
    BackupEventLogWriteResult WriteRunResult(BackupHistoryEntry entry);
    BackupEventLogWriteResult WriteTestEntry();
}

public interface IBackupToolLocator
{
    Task<BackupToolInventory> DiscoverAsync(
        string? preferredPlatformDirectory,
        string? targetPlatformVersion,
        string? configuredPgDumpPath,
        CancellationToken cancellationToken = default);
}

public interface ISqlBackupEngine
{
    Task<SqlServerPreflightInfo> CheckMsSqlAsync(
        string dbServer,
        string dbName,
        BackupDatabaseAuth auth,
        CancellationToken cancellationToken = default);

    Task<long?> ExecuteMsSqlBackupAsync(
        string dbServer,
        string dbName,
        string filePath,
        BackupDatabaseAuth auth,
        bool copyOnly,
        bool compression,
        bool checksum,
        bool isExpress,
        int timeoutSeconds,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken cancellationToken = default);

    Task VerifyMsSqlBackupAsync(
        string dbServer,
        string filePath,
        BackupDatabaseAuth auth,
        bool checksum,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default);

    Task ExecuteMsSqlRestoreAsync(
        string dbServer,
        string dbName,
        string filePath,
        BackupDatabaseAuth auth,
        bool checksum,
        int timeoutSeconds,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken cancellationToken = default);

    Task ExecutePgDumpAsync(
        string pgDumpPath,
        string host,
        int port,
        string? user,
        string? password,
        string dbName,
        string filePath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default);

    Task<int> VerifyPgDumpAsync(
        string pgRestorePath,
        string filePath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default);

    Task ExecutePgRestoreAsync(
        string pgRestorePath,
        string host,
        int port,
        string? user,
        string? password,
        string dbName,
        string filePath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default);
}

public interface IIbcmdBackupEngine
{
    Task ExecuteDumpAsync(
        string ibcmdPath,
        OneCInfobaseSummaryInfo infobase,
        string? effectiveDbUser,
        string? dbPassword,
        OneCInfobaseCredentials? ibCreds,
        string outputPath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default);

    Task ExecuteRestoreAsync(
        string ibcmdPath,
        OneCInfobaseSummaryInfo infobase,
        string? effectiveDbUser,
        string? dbPassword,
        OneCInfobaseCredentials? ibCreds,
        string sourcePath,
        bool force,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default);

    Task<BackupVerificationResult> VerifyDtFileAsync(
        string filePath,
        CancellationToken cancellationToken = default);
}
