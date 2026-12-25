using System.Text.Json.Serialization;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Core.Backups;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupMode
{
    SqlOnly = 0,
    DtOnly = 1,
    SqlAndDt = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupDbmsKind
{
    Unknown = 0,
    MsSqlServer = 1,
    PostgreSql = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupArtifactFormat
{
    Unknown = 0,
    MsSqlBak = 1,
    PostgreSqlDump = 2,
    OneCDt = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupRunStatus
{
    Running = 0,
    Succeeded = 1,
    Cancelled = 2,
    Failed = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupStepStatus
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Warning = 3,
    Failed = 4,
    Skipped = 5
}

public sealed record BackupDatabaseAuth
{
    public bool UseWindowsAuthentication { get; init; }
    public string? UserName { get; init; }
    public string? Password { get; init; }
    public bool TrustServerCertificate { get; init; } = true;
    public bool RememberPassword { get; init; }
}

public sealed record BackupExecutionRequest
{
    public required OneCServerConnectionProfile Profile { get; init; }
    public required OneCClusterInfo Cluster { get; init; }
    public required OneCInfobaseSummaryInfo Infobase { get; init; }
    public required BackupMode Mode { get; init; }
    public Guid? JobId { get; init; }
    public string? JobName { get; init; }
    public string Trigger { get; init; } = "Вручную";
    public string? SqlDestinationDirectory { get; init; }
    public string? DtDestinationDirectory { get; init; }
    public bool CopyOnly { get; init; } = true;
    public bool Compression { get; init; } = true;
    public bool Checksum { get; init; } = true;
    public bool VerifyAfter { get; init; } = true;
    public bool LockInfobaseBeforeDt { get; init; } = true;
    public bool TerminateSessionsBeforeDt { get; init; }
    public bool KeepLockAfterBackup { get; init; }
    public string? PermissionCode { get; init; } = "backup";
    public string? LockMessage { get; init; } = "Выполняется резервное копирование информационной базы.";
    public BackupDatabaseAuth DbAuth { get; init; } = new();
    public string? ClusterAdminPassword { get; init; }
    public OneCInfobaseCredentials? InfobaseAdminCredentials { get; init; }
    public string? PreferredIbcmdPath { get; init; }
    public string? PreferredPgDumpPath { get; init; }
    public int CommandTimeoutSeconds { get; init; } = 3600;
    public BackupRetentionPolicy? RetentionPolicy { get; init; }
    public bool? WriteEventLog { get; init; }
}

public sealed record BackupStepRecord
{
    public required string Name { get; init; }
    public BackupStepStatus Status { get; init; }
    public string? Detail { get; init; }
    public TimeSpan? Duration { get; init; }

    [JsonIgnore]
    public string DurationText => Duration is { } d
        ? d.TotalMinutes >= 1
            ? $"{(int)d.TotalMinutes} мин {d.Seconds} с"
            : d.TotalSeconds >= 1
                ? $"{Math.Round(d.TotalSeconds)} с"
                : "< 1 с"
        : string.Empty;
}

public sealed record BackupProgressUpdate(
    int Percent,
    string CurrentStep,
    IReadOnlyList<BackupStepRecord> Steps,
    string? LogLine = null);

public sealed record BackupArtifactInfo
{
    public BackupArtifactFormat Format { get; init; }
    public required string FilePath { get; init; }
    public long? SizeBytes { get; init; }
    public bool Verified { get; init; }
    public string? Sha256 { get; init; }
    public bool DeletedByRetention { get; init; }
    public DateTimeOffset? DeletedAtUtc { get; init; }

    [JsonIgnore]
    public string SizeText => BackupCommandBuilder.FormatByteSize(SizeBytes);

    [JsonIgnore]
    public string FormatLabel => Format switch
    {
        BackupArtifactFormat.MsSqlBak => "MS SQL (.bak)",
        BackupArtifactFormat.PostgreSqlDump => "PostgreSQL (.dump)",
        BackupArtifactFormat.OneCDt => "ibcmd (.dt)",
        _ => "Файл"
    };
}

public sealed record BackupHistoryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? JobId { get; init; }
    public string? JobName { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset FinishedAtUtc { get; init; }
    public Guid ServerConnectionId { get; init; }
    public required string ServerName { get; init; }
    public required string ClusterUuid { get; init; }
    public required string ClusterName { get; init; }
    public required string InfobaseUuid { get; init; }
    public required string InfobaseName { get; init; }
    public string PlatformVersion { get; init; } = string.Empty;
    public BackupDbmsKind DbmsKind { get; init; }
    public string? DbServer { get; init; }
    public string? DbName { get; init; }
    public string? DbUser { get; init; }
    public BackupMode Mode { get; init; }
    public string Trigger { get; init; } = "Вручную";
    public BackupRunStatus Status { get; init; }
    public string StatusSummary { get; init; } = string.Empty;
    public IReadOnlyList<BackupArtifactInfo> Artifacts { get; init; } = [];
    public IReadOnlyList<BackupStepRecord> Steps { get; init; } = [];
    public string LogText { get; init; } = string.Empty;
    public bool IsVerified { get; init; }
    public DateTimeOffset? VerifiedAtUtc { get; init; }
    public string? VerificationSummary { get; init; }
    public BackupRetentionSummary? Retention { get; init; }

    [JsonIgnore]
    public string InfobaseKey => $"{ServerConnectionId:N}|{ClusterUuid.ToUpperInvariant()}|{InfobaseUuid.ToUpperInvariant()}";

    [JsonIgnore]
    public TimeSpan Duration => FinishedAtUtc >= StartedAtUtc ? FinishedAtUtc - StartedAtUtc : TimeSpan.Zero;

    [JsonIgnore]
    public long TotalSizeBytes => Artifacts.Sum(static a => a.SizeBytes ?? 0L);

    [JsonIgnore]
    public string PrimaryArtifactPath => Artifacts.Count > 0 ? Artifacts[0].FilePath : string.Empty;

    public bool HasSameContent(BackupHistoryEntry? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return Id == other.Id
            && JobId == other.JobId
            && string.Equals(JobName, other.JobName, StringComparison.Ordinal)
            && StartedAtUtc == other.StartedAtUtc
            && FinishedAtUtc == other.FinishedAtUtc
            && ServerConnectionId == other.ServerConnectionId
            && string.Equals(ServerName, other.ServerName, StringComparison.Ordinal)
            && string.Equals(ClusterUuid, other.ClusterUuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ClusterName, other.ClusterName, StringComparison.Ordinal)
            && string.Equals(InfobaseUuid, other.InfobaseUuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(InfobaseName, other.InfobaseName, StringComparison.Ordinal)
            && string.Equals(PlatformVersion, other.PlatformVersion, StringComparison.Ordinal)
            && DbmsKind == other.DbmsKind
            && string.Equals(DbServer, other.DbServer, StringComparison.Ordinal)
            && string.Equals(DbName, other.DbName, StringComparison.Ordinal)
            && string.Equals(DbUser, other.DbUser, StringComparison.Ordinal)
            && Mode == other.Mode
            && string.Equals(Trigger, other.Trigger, StringComparison.Ordinal)
            && Status == other.Status
            && string.Equals(StatusSummary, other.StatusSummary, StringComparison.Ordinal)
            && string.Equals(LogText, other.LogText, StringComparison.Ordinal)
            && IsVerified == other.IsVerified
            && VerifiedAtUtc == other.VerifiedAtUtc
            && string.Equals(VerificationSummary, other.VerificationSummary, StringComparison.Ordinal)
            && Artifacts.SequenceEqual(other.Artifacts)
            && Steps.SequenceEqual(other.Steps)
            && HasSameRetention(Retention, other.Retention);
    }

    public static bool NullableHasSameContent(BackupHistoryEntry? left, BackupHistoryEntry? right)
        => ReferenceEquals(left, right) || (left is not null && left.HasSameContent(right));

    private static bool HasSameRetention(BackupRetentionSummary? left, BackupRetentionSummary? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        return left.EvaluatedCount == right.EvaluatedCount
            && left.FreedBytes == right.FreedBytes
            && left.DeletedPaths.SequenceEqual(right.DeletedPaths, StringComparer.Ordinal)
            && left.Warnings.SequenceEqual(right.Warnings, StringComparer.Ordinal);
    }
}

public sealed record BackupPreflightCheckItem(string Title, bool Passed, bool IsWarning, string Detail);

public sealed record BackupPreflightResult(
    bool CanProceed,
    IReadOnlyList<BackupPreflightCheckItem> Items,
    string? ResolvedIbcmdPath,
    string? ResolvedPgDumpPath,
    bool IsMsSqlExpress = false);

public sealed record BackupVerificationRequest
{
    public required BackupHistoryEntry HistoryEntry { get; init; }
    public required string ArtifactPath { get; init; }
    public BackupDatabaseAuth? DbAuth { get; init; }
    public string? PreferredPgRestorePath { get; init; }
    public int CommandTimeoutSeconds { get; init; } = 3600;
}

public sealed record BackupVerificationResult(
    bool Succeeded,
    BackupArtifactFormat Format,
    string Summary,
    long? SizeBytes = null,
    string? Sha256 = null);

public sealed record BackupRestoreRequest
{
    public required OneCServerConnectionProfile TargetProfile { get; init; }
    public required OneCClusterInfo TargetCluster { get; init; }
    public required OneCInfobaseSummaryInfo TargetInfobase { get; init; }
    public required string SourceFilePath { get; init; }
    public required string ConfirmedInfobaseName { get; init; }
    public BackupDatabaseAuth DbAuth { get; init; } = new();
    public string? ClusterAdminPassword { get; init; }
    public OneCInfobaseCredentials? InfobaseAdminCredentials { get; init; }
    public bool TerminateSessionsBeforeRestore { get; init; } = true;
    public bool Checksum { get; init; } = true;
    public string? PreferredIbcmdPath { get; init; }
    public string? PreferredPgRestorePath { get; init; }
    public int CommandTimeoutSeconds { get; init; } = 3600;
}

public sealed record SqlServerPreflightInfo(
    string ServerVersion,
    string Edition,
    bool IsExpress,
    bool DatabaseExists,
    string? RecoveryModel,
    string? DefaultBackupPath = null);

public sealed record BackupToolInventory(
    IReadOnlyList<OneCAdministrationToolInfo> IbcmdTools,
    OneCAdministrationToolInfo? MatchedIbcmd,
    string? IbcmdMatchWarning,
    string? PgDumpPath,
    string? PgRestorePath,
    string? PgVersion);
