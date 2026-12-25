using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Core.Backups;

public static partial class BackupCommandBuilder
{
    public const string DefaultLocalBackupRoot = @"C:\Backups\1C";

    public static BackupDbmsKind ParseDbmsKind(string? dbms)
    {
        if (string.IsNullOrWhiteSpace(dbms))
            return BackupDbmsKind.Unknown;

        var trimmed = dbms.Trim();
        if (trimmed.Equals("MSSQLServer", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("MS SQL", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("MSSQL", StringComparison.OrdinalIgnoreCase))
        {
            return BackupDbmsKind.MsSqlServer;
        }

        if (trimmed.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Postgres", StringComparison.OrdinalIgnoreCase))
        {
            return BackupDbmsKind.PostgreSql;
        }

        return BackupDbmsKind.Unknown;
    }

    public static string FormatDbmsDisplayName(BackupDbmsKind kind, string? rawDbms = null) => kind switch
    {
        BackupDbmsKind.MsSqlServer => "MS SQL Server",
        BackupDbmsKind.PostgreSql => "PostgreSQL",
        _ => string.IsNullOrWhiteSpace(rawDbms) ? "-" : rawDbms.Trim()
    };

    public static string? FormatRacDbmsCode(BackupDbmsKind kind, string? rawDbms = null) => kind switch
    {
        BackupDbmsKind.MsSqlServer => "MSSQLServer",
        BackupDbmsKind.PostgreSql => "PostgreSQL",
        _ => string.IsNullOrWhiteSpace(rawDbms) ? null : rawDbms.Trim()
    };

    public static (OneCInfobaseSummaryInfo Details, string? FallbackSource) ResolveBestKnownInfobaseDetails(
        Guid serverConnectionId,
        string? serverName,
        string? serverHost,
        OneCInfobaseSummaryInfo baseInfo,
        IEnumerable<BackupJobProfile>? savedJobs,
        IEnumerable<BackupHistoryEntry>? historyEntries)
    {
        ArgumentNullException.ThrowIfNull(baseInfo);

        var hasLiveDbTarget = !string.IsNullOrWhiteSpace(baseInfo.DbServer)
            && !string.IsNullOrWhiteSpace(baseInfo.DbName);
        if (hasLiveDbTarget && !string.IsNullOrWhiteSpace(baseInfo.Dbms))
            return (baseInfo with { HasDetailedInfo = true }, null);

        if (savedJobs is not null)
        {
            foreach (var job in savedJobs.OrderByDescending(static j => j.UpdatedAtUtc))
            {
                if (!MatchesServer(serverConnectionId, serverName, serverHost, job.Target.ServerConnectionId, job.Target.ServerName, job.Target.Host))
                    continue;
                if (!MatchesInfobase(baseInfo.Uuid, baseInfo.Name, job.Target.InfobaseUuid, job.Target.InfobaseName))
                    continue;

                var jobKind = job.Target.DbmsKind != BackupDbmsKind.Unknown
                    ? job.Target.DbmsKind
                    : ParseDbmsKind(job.Target.Dbms);
                if (jobKind == BackupDbmsKind.Unknown
                    || string.IsNullOrWhiteSpace(job.Target.DbServer)
                    || string.IsNullOrWhiteSpace(job.Target.DbName))
                {
                    continue;
                }

                var enriched = baseInfo with
                {
                    Dbms = FormatRacDbmsCode(jobKind, job.Target.Dbms),
                    DbServer = job.Target.DbServer.Trim(),
                    DbName = job.Target.DbName.Trim(),
                    DbUser = !string.IsNullOrWhiteSpace(job.EffectiveDbUser) ? job.EffectiveDbUser : baseInfo.DbUser,
                    HasDetailedInfo = true
                };
                return (enriched, "профиля сохранённого задания");
            }
        }

        if (historyEntries is not null)
        {
            foreach (var entry in historyEntries.OrderByDescending(static e => e.FinishedAtUtc))
            {
                if (!MatchesServer(serverConnectionId, serverName, serverHost, entry.ServerConnectionId, entry.ServerName, serverHostCandidate: null))
                    continue;
                if (!MatchesInfobase(baseInfo.Uuid, baseInfo.Name, entry.InfobaseUuid, entry.InfobaseName))
                    continue;

                if (entry.DbmsKind == BackupDbmsKind.Unknown
                    || string.IsNullOrWhiteSpace(entry.DbServer)
                    || string.IsNullOrWhiteSpace(entry.DbName))
                {
                    continue;
                }

                var enriched = baseInfo with
                {
                    Dbms = FormatRacDbmsCode(entry.DbmsKind),
                    DbServer = entry.DbServer.Trim(),
                    DbName = entry.DbName.Trim(),
                    DbUser = !string.IsNullOrWhiteSpace(entry.DbUser) ? entry.DbUser.Trim() : baseInfo.DbUser,
                    HasDetailedInfo = true
                };
                return (enriched, "журнала прошлых копий");
            }
        }

        return (baseInfo, null);
    }

    public static (BackupDbmsKind DbmsKind, string DbServer, string? DbUser) SuggestServerDbDefaults(
        Guid serverConnectionId,
        string? serverName,
        string? serverHost,
        IEnumerable<OneCInfobaseSummaryInfo>? siblingLiveDetails,
        IEnumerable<BackupJobProfile>? savedJobs,
        IEnumerable<BackupHistoryEntry>? historyEntries)
    {
        if (siblingLiveDetails is not null)
        {
            foreach (var sibling in siblingLiveDetails)
            {
                var kind = ParseDbmsKind(sibling.Dbms);
                if (kind is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql
                    && !string.IsNullOrWhiteSpace(sibling.DbServer))
                {
                    return (kind, sibling.DbServer.Trim(), string.IsNullOrWhiteSpace(sibling.DbUser) ? null : sibling.DbUser.Trim());
                }
            }
        }

        if (savedJobs is not null)
        {
            foreach (var job in savedJobs.OrderByDescending(static j => j.UpdatedAtUtc))
            {
                if (!MatchesServer(serverConnectionId, serverName, serverHost, job.Target.ServerConnectionId, job.Target.ServerName, job.Target.Host))
                    continue;
                var kind = job.Target.DbmsKind != BackupDbmsKind.Unknown
                    ? job.Target.DbmsKind
                    : ParseDbmsKind(job.Target.Dbms);
                if (kind is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql
                    && !string.IsNullOrWhiteSpace(job.Target.DbServer))
                {
                    var user = !string.IsNullOrWhiteSpace(job.EffectiveDbUser) ? job.EffectiveDbUser : null;
                    return (kind, job.Target.DbServer.Trim(), user);
                }
            }
        }

        if (historyEntries is not null)
        {
            foreach (var entry in historyEntries.OrderByDescending(static e => e.FinishedAtUtc))
            {
                if (!MatchesServer(serverConnectionId, serverName, serverHost, entry.ServerConnectionId, entry.ServerName, serverHostCandidate: null))
                    continue;
                if (entry.DbmsKind is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql
                    && !string.IsNullOrWhiteSpace(entry.DbServer))
                {
                    return (entry.DbmsKind, entry.DbServer.Trim(), string.IsNullOrWhiteSpace(entry.DbUser) ? null : entry.DbUser.Trim());
                }
            }
        }

        return (BackupDbmsKind.MsSqlServer, string.IsNullOrWhiteSpace(serverHost) ? "localhost" : serverHost.Trim(), null);
    }

    private static bool MatchesServer(
        Guid serverConnectionId,
        string? serverName,
        string? serverHost,
        Guid candidateConnectionId,
        string? candidateServerName,
        string? serverHostCandidate)
    {
        if (serverConnectionId != Guid.Empty && candidateConnectionId == serverConnectionId)
            return true;
        if (!string.IsNullOrWhiteSpace(serverName)
            && !string.IsNullOrWhiteSpace(candidateServerName)
            && string.Equals(serverName.Trim(), candidateServerName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!string.IsNullOrWhiteSpace(serverHost)
            && !string.IsNullOrWhiteSpace(serverHostCandidate)
            && string.Equals(serverHost.Trim(), serverHostCandidate.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    private static bool MatchesInfobase(
        string? uuid,
        string? name,
        string? candidateUuid,
        string? candidateName)
    {
        if (!string.IsNullOrWhiteSpace(uuid)
            && !string.IsNullOrWhiteSpace(candidateUuid)
            && string.Equals(uuid.Trim(), candidateUuid.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return !string.IsNullOrWhiteSpace(name)
            && !string.IsNullOrWhiteSpace(candidateName)
            && string.Equals(name.Trim(), candidateName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static BackupArtifactFormat DetectArtifactFormat(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return BackupArtifactFormat.Unknown;

        var ext = Path.GetExtension(filePath.Trim());
        if (ext.Equals(".bak", StringComparison.OrdinalIgnoreCase))
            return BackupArtifactFormat.MsSqlBak;
        if (ext.Equals(".dump", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".backup", StringComparison.OrdinalIgnoreCase))
        {
            return BackupArtifactFormat.PostgreSqlDump;
        }

        if (ext.Equals(".dt", StringComparison.OrdinalIgnoreCase))
            return BackupArtifactFormat.OneCDt;

        return BackupArtifactFormat.Unknown;
    }

    public static bool IsFormatCompatibleWithDbms(BackupArtifactFormat format, BackupDbmsKind dbms) => format switch
    {
        BackupArtifactFormat.MsSqlBak => dbms == BackupDbmsKind.MsSqlServer,
        BackupArtifactFormat.PostgreSqlDump => dbms == BackupDbmsKind.PostgreSql,
        BackupArtifactFormat.OneCDt => dbms is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql,
        _ => false
    };

    public static (string Host, int Port) ParsePostgreSqlServer(string? dbServer)
    {
        if (string.IsNullOrWhiteSpace(dbServer))
            return ("localhost", 5432);

        var cleaned = dbServer.Trim().TrimEnd(';').Trim();
        var port = 5432;

        var portParam = PgPortParamRegex().Match(cleaned);
        if (portParam.Success && int.TryParse(portParam.Groups["port"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPort)
            && parsedPort is > 0 and <= 65535)
        {
            port = parsedPort;
            cleaned = PgPortParamRegex().Replace(cleaned, string.Empty).Trim().TrimEnd(';').Trim();
        }

        var hostToken = cleaned.Split([' ', '\t', ';'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "localhost";

        // Handle host:port when IPv6 brackets aren't involved (single colon).
        var firstColon = hostToken.IndexOf(':');
        var lastColon = hostToken.LastIndexOf(':');
        if (firstColon > 0 && firstColon == lastColon)
        {
            var maybePort = hostToken[(firstColon + 1)..];
            if (int.TryParse(maybePort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var colonPort)
                && colonPort is > 0 and <= 65535)
            {
                port = colonPort;
                hostToken = hostToken[..firstColon];
            }
        }

        return (string.IsNullOrWhiteSpace(hostToken) ? "localhost" : hostToken, port);
    }

    public static string SanitizeFileNamePart(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "infobase";

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim())
        {
            if (Array.IndexOf(invalid, ch) >= 0 || char.IsControl(ch) || ch == ' ')
                sb.Append('_');
            else
                sb.Append(ch);
        }

        var result = sb.ToString().Trim('.', '_');
        return string.IsNullOrWhiteSpace(result) ? "infobase" : result;
    }

    public static string BuildArtifactFilePath(
        string directory,
        string infobaseName,
        DateTimeOffset timestamp,
        BackupArtifactFormat format)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Укажите каталог назначения резервной копии.", nameof(directory));

        var ext = format switch
        {
            BackupArtifactFormat.MsSqlBak => ".bak",
            BackupArtifactFormat.PostgreSqlDump => ".dump",
            BackupArtifactFormat.OneCDt => ".dt",
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Неизвестный формат архива.")
        };

        var safeName = SanitizeFileNamePart(infobaseName);
        var stamp = timestamp.ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var trimmedDir = directory.Trim().TrimEnd('\\', '/');
        if (trimmedDir.Length == 2 && trimmedDir[1] == ':')
            trimmedDir += "\\";
        return Path.Combine(trimmedDir, $"{safeName}_{stamp}{ext}");
    }

    public static string BuildDefaultSubdirectory(string? configuredRoot, string subfolder, string infobaseName)
    {
        var root = string.IsNullOrWhiteSpace(configuredRoot) ? DefaultLocalBackupRoot : configuredRoot.Trim();
        var safeName = SanitizeFileNamePart(infobaseName);
        return Path.Combine(root, subfolder, safeName);
    }

    public static string EscapeSqlIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            throw new ArgumentException("Имя базы данных СУБД не может быть пустым.", nameof(identifier));
        return "[" + identifier.Trim().Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    public static string EscapeSqlStringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    public static string BuildMsSqlBackupSql(
        string dbName,
        string filePath,
        bool copyOnly,
        bool compression,
        bool checksum,
        bool isExpress)
    {
        var flags = new List<string>();
        if (copyOnly) flags.Add("COPY_ONLY");
        if (compression && !isExpress) flags.Add("COMPRESSION");
        if (checksum) flags.Add("CHECKSUM");
        flags.Add("INIT");
        flags.Add("STATS = 5");

        return $"BACKUP DATABASE {EscapeSqlIdentifier(dbName)} TO DISK = {EscapeSqlStringLiteral(filePath)} WITH {string.Join(", ", flags)};";
    }

    public static string BuildMsSqlVerifySql(string filePath, bool checksum)
    {
        var withClause = checksum ? " WITH CHECKSUM" : string.Empty;
        return $"RESTORE VERIFYONLY FROM DISK = {EscapeSqlStringLiteral(filePath)}{withClause};";
    }

    public static string BuildMsSqlSetSingleUserSql(string dbName)
        => $"IF DB_ID({EscapeSqlStringLiteral(dbName)}) IS NOT NULL ALTER DATABASE {EscapeSqlIdentifier(dbName)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;";

    public static string BuildMsSqlRestoreSql(string dbName, string filePath, bool checksum)
    {
        var flags = new List<string> { "REPLACE", "RECOVERY" };
        if (checksum) flags.Add("CHECKSUM");
        flags.Add("STATS = 5");
        return $"RESTORE DATABASE {EscapeSqlIdentifier(dbName)} FROM DISK = {EscapeSqlStringLiteral(filePath)} WITH {string.Join(", ", flags)};";
    }

    public static string BuildMsSqlSetMultiUserSql(string dbName)
        => $"IF DB_ID({EscapeSqlStringLiteral(dbName)}) IS NOT NULL ALTER DATABASE {EscapeSqlIdentifier(dbName)} SET MULTI_USER;";

    public static IReadOnlyList<string> BuildPgDumpArguments(
        string host,
        int port,
        string? user,
        string dbName,
        string outputPath)
    {
        var args = new List<string>
        {
            "-Fc",
            "-Z", "6",
            "-v",
            "-h", host,
            "-p", port.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(user))
        {
            args.Add("-U");
            args.Add(user.Trim());
        }

        args.Add("-d");
        args.Add(dbName.Trim());
        args.Add("-f");
        args.Add(outputPath);
        return args;
    }

    public static IReadOnlyList<string> BuildPgRestoreListArguments(string archivePath)
        => ["--list", archivePath];

    public static IReadOnlyList<string> BuildPgRestoreArguments(
        string host,
        int port,
        string? user,
        string dbName,
        string archivePath)
    {
        var args = new List<string>
        {
            "--clean",
            "--if-exists",
            "--no-owner",
            "-v",
            "-h", host,
            "-p", port.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(user))
        {
            args.Add("-U");
            args.Add(user.Trim());
        }

        args.Add("-d");
        args.Add(dbName.Trim());
        args.Add(archivePath);
        return args;
    }

    public static IReadOnlyList<string> BuildIbcmdDumpArguments(
        OneCInfobaseSummaryInfo infobase,
        string dataDirectory,
        string outputPath,
        string? effectiveDbUser,
        bool useDatabasePasswordStdin,
        OneCInfobaseCredentials? ibCreds)
    {
        var args = BuildIbcmdConnectionArguments("dump", infobase, dataDirectory, effectiveDbUser, useDatabasePasswordStdin);
        AddIbcmdInfobaseCredentials(args, ibCreds);
        args.Add(outputPath);
        return args;
    }

    public static IReadOnlyList<string> BuildIbcmdRestoreArguments(
        OneCInfobaseSummaryInfo infobase,
        string dataDirectory,
        string sourcePath,
        string? effectiveDbUser,
        bool useDatabasePasswordStdin,
        OneCInfobaseCredentials? ibCreds,
        bool force)
    {
        var args = BuildIbcmdConnectionArguments("restore", infobase, dataDirectory, effectiveDbUser, useDatabasePasswordStdin);
        AddIbcmdInfobaseCredentials(args, ibCreds);
        if (force)
            args.Add("--force");
        args.Add(sourcePath);
        return args;
    }

    private static List<string> BuildIbcmdConnectionArguments(
        string command,
        OneCInfobaseSummaryInfo infobase,
        string dataDirectory,
        string? effectiveDbUser,
        bool useDatabasePasswordStdin)
    {
        var args = new List<string> { "infobase", command };
        if (!string.IsNullOrWhiteSpace(infobase.Dbms))
            args.Add($"--dbms={infobase.Dbms.Trim()}");
        if (!string.IsNullOrWhiteSpace(infobase.DbServer))
            args.Add($"--database-server={infobase.DbServer.Trim()}");
        if (!string.IsNullOrWhiteSpace(infobase.DbName))
            args.Add($"--database-name={infobase.DbName.Trim()}");
        var dbUser = !string.IsNullOrWhiteSpace(effectiveDbUser) ? effectiveDbUser.Trim() : infobase.DbUser?.Trim();
        if (!string.IsNullOrWhiteSpace(dbUser))
            args.Add($"--database-user={dbUser}");
        if (useDatabasePasswordStdin)
            args.Add("--request-database-password");
        args.Add($"--data={dataDirectory}");
        return args;
    }

    private static void AddIbcmdInfobaseCredentials(List<string> args, OneCInfobaseCredentials? ibCreds)
    {
        if (ibCreds is null || string.IsNullOrWhiteSpace(ibCreds.UserName))
            return;
        args.Add($"--user={ibCreds.UserName.Trim()}");
        if (!string.IsNullOrEmpty(ibCreds.Password))
            args.Add($"--password={ibCreds.Password}");
    }

    public static int? TryParseMsSqlPercent(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;
        var match = MsSqlPercentRegex().Match(message);
        if (match.Success && int.TryParse(match.Groups["pct"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
            return Math.Clamp(pct, 0, 100);
        return null;
    }

    public static string BuildMaskedPreview(
        BackupExecutionRequest request,
        string? ibcmdPath,
        string? pgDumpPath,
        bool isMsSqlExpress = false)
    {
        var lines = new List<string>();
        var dbms = ParseDbmsKind(request.Infobase.Dbms);
        var now = DateTimeOffset.Now;
        var dbName = request.Infobase.DbName ?? request.Infobase.NameText;
        var dbServer = request.Infobase.DbServer ?? "localhost";
        var dbUser = !string.IsNullOrWhiteSpace(request.DbAuth.UserName)
            ? request.DbAuth.UserName.Trim()
            : request.Infobase.DbUser?.Trim();

        if (request.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
        {
            if (dbms == BackupDbmsKind.MsSqlServer)
            {
                var dir = string.IsNullOrWhiteSpace(request.SqlDestinationDirectory)
                    ? @"C:\Backups\SQL"
                    : request.SqlDestinationDirectory.Trim();
                var file = BuildArtifactFilePath(dir, request.Infobase.NameText, now, BackupArtifactFormat.MsSqlBak);
                lines.Add($"-- MS SQL Server ({dbServer}), драйвер Microsoft.Data.SqlClient");
                lines.Add(BuildMsSqlBackupSql(dbName, file, request.CopyOnly, request.Compression, request.Checksum, isMsSqlExpress));
                if (request.VerifyAfter)
                    lines.Add(BuildMsSqlVerifySql(file, request.Checksum));
            }
            else if (dbms == BackupDbmsKind.PostgreSql)
            {
                var (host, port) = ParsePostgreSqlServer(dbServer);
                var dir = string.IsNullOrWhiteSpace(request.SqlDestinationDirectory)
                    ? BuildDefaultSubdirectory(null, "pg", request.Infobase.NameText)
                    : request.SqlDestinationDirectory.Trim();
                var file = BuildArtifactFilePath(dir, request.Infobase.NameText, now, BackupArtifactFormat.PostgreSqlDump);
                var exe = string.IsNullOrWhiteSpace(pgDumpPath) ? "pg_dump.exe" : pgDumpPath;
                lines.Add("# PostgreSQL (пароль передаётся только через окружение PGPASSWORD)");
                lines.Add("$env:PGPASSWORD = \"***\"");
                lines.Add($"& \"{exe}\" -Fc -Z 6 -v -h \"{host}\" -p {port} {(string.IsNullOrWhiteSpace(dbUser) ? string.Empty : $"-U \"{dbUser}\" ")}-d \"{dbName}\" -f \"{file}\"");
                if (request.VerifyAfter)
                {
                    var pgRestore = exe.EndsWith("pg_dump.exe", StringComparison.OrdinalIgnoreCase)
                        ? exe[..^"pg_dump.exe".Length] + "pg_restore.exe"
                        : "pg_restore.exe";
                    lines.Add($"& \"{pgRestore}\" --list \"{file}\" > $null");
                }
            }
            else
            {
                lines.Add($"-- СУБД «{request.Infobase.DbmsText}» не поддерживается для нативного SQL-бэкапа.");
            }
        }

        if (request.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt)
        {
            if (lines.Count > 0) lines.Add(string.Empty);
            if (request.LockInfobaseBeforeDt)
            {
                lines.Add("# Блокировка ИБ через rac (с гарантированным снятием в finally)");
                lines.Add($"rac.exe infobase update --sessions-deny=on --scheduled-jobs-deny=on --permission-code=\"{request.PermissionCode ?? "backup"}\"");
                if (request.TerminateSessionsBeforeDt)
                    lines.Add("# Завершение активных сеансов выбранной базы через rac session terminate");
            }

            var dtDir = string.IsNullOrWhiteSpace(request.DtDestinationDirectory)
                ? BuildDefaultSubdirectory(null, "dt", request.Infobase.NameText)
                : request.DtDestinationDirectory.Trim();
            var dtFile = BuildArtifactFilePath(dtDir, request.Infobase.NameText, now, BackupArtifactFormat.OneCDt);
            var ibcmd = string.IsNullOrWhiteSpace(ibcmdPath) ? "ibcmd.exe" : ibcmdPath;
            lines.Add("# Выгрузка .dt через ibcmd (пароль СУБД передаётся через STDIN)");
            lines.Add($"& \"{ibcmd}\" infobase dump `");
            lines.Add($"  --dbms={request.Infobase.Dbms ?? "MSSQLServer"} --database-server=\"{dbServer}\" `");
            lines.Add($"  --database-name=\"{dbName}\"{(string.IsNullOrWhiteSpace(dbUser) || request.DbAuth.UseWindowsAuthentication ? string.Empty : $" --database-user=\"{dbUser}\" --request-database-password")} `");
            lines.Add("  --data=\"%TEMP%\\ac1c-ibcmd-<runId>\" `");
            var userPart = request.InfobaseAdminCredentials is { UserName.Length: > 0 } creds
                ? $"--user=\"{creds.UserName.Trim()}\"" + (string.IsNullOrEmpty(creds.Password) ? string.Empty : " --password=***") + " "
                : string.Empty;
            lines.Add($"  {userPart}\"{dtFile}\"");
            if (request.LockInfobaseBeforeDt)
            {
                lines.Add(request.KeepLockAfterBackup
                    ? "# Блокировка ИБ сохраняется после выгрузки (режим подготовки к обновлению)"
                    : "# finally: rac infobase update --sessions-deny=off --scheduled-jobs-deny=off");
            }
        }

        return SecretRedactor.RedactCommandLineSecrets(string.Join(Environment.NewLine, lines));
    }

    public static string BuildMaskedRestorePreview(
        BackupRestoreRequest request,
        string? ibcmdPath,
        string? pgRestorePath)
    {
        var format = DetectArtifactFormat(request.SourceFilePath);
        var dbName = request.TargetInfobase.DbName ?? request.TargetInfobase.NameText;
        var dbServer = request.TargetInfobase.DbServer ?? "localhost";
        var dbUser = !string.IsNullOrWhiteSpace(request.DbAuth.UserName)
            ? request.DbAuth.UserName.Trim()
            : request.TargetInfobase.DbUser?.Trim();
        var lines = new List<string>();

        switch (format)
        {
            case BackupArtifactFormat.MsSqlBak:
                lines.Add($"-- Восстановление MS SQL Server ({dbServer})");
                lines.Add(BuildMsSqlSetSingleUserSql(dbName));
                lines.Add(BuildMsSqlRestoreSql(dbName, request.SourceFilePath, request.Checksum));
                lines.Add("-- finally:");
                lines.Add(BuildMsSqlSetMultiUserSql(dbName));
                break;

            case BackupArtifactFormat.PostgreSqlDump:
                var (host, port) = ParsePostgreSqlServer(dbServer);
                var exe = string.IsNullOrWhiteSpace(pgRestorePath) ? "pg_restore.exe" : pgRestorePath;
                lines.Add("# Восстановление PostgreSQL (пароль передаётся через PGPASSWORD)");
                lines.Add("$env:PGPASSWORD = \"***\"");
                lines.Add($"& \"{exe}\" --clean --if-exists --no-owner -v -h \"{host}\" -p {port} {(string.IsNullOrWhiteSpace(dbUser) ? string.Empty : $"-U \"{dbUser}\" ")}-d \"{dbName}\" \"{request.SourceFilePath}\"");
                break;

            case BackupArtifactFormat.OneCDt:
                var ibcmd = string.IsNullOrWhiteSpace(ibcmdPath) ? "ibcmd.exe" : ibcmdPath;
                if (request.TerminateSessionsBeforeRestore)
                    lines.Add("# Завершение активных сеансов целевой базы через rac");
                lines.Add("# Загрузка .dt через ibcmd (пароль СУБД передаётся через STDIN)");
                lines.Add($"& \"{ibcmd}\" infobase restore `");
                lines.Add($"  --dbms={request.TargetInfobase.Dbms ?? "MSSQLServer"} --database-server=\"{dbServer}\" `");
                lines.Add($"  --database-name=\"{dbName}\"{(string.IsNullOrWhiteSpace(dbUser) || request.DbAuth.UseWindowsAuthentication ? string.Empty : $" --database-user=\"{dbUser}\" --request-database-password")} `");
                lines.Add("  --data=\"%TEMP%\\ac1c-restore-<runId>\" `");
                var userPart = request.InfobaseAdminCredentials is { UserName.Length: > 0 } creds
                    ? $"--user=\"{creds.UserName.Trim()}\"" + (string.IsNullOrEmpty(creds.Password) ? string.Empty : " --password=***") + " "
                    : string.Empty;
                lines.Add($"  {userPart}--force \"{request.SourceFilePath}\"");
                break;

            default:
                lines.Add("# Выберите файл резервной копии (.bak, .dump или .dt).");
                break;
        }

        return SecretRedactor.RedactCommandLineSecrets(string.Join(Environment.NewLine, lines));
    }

    public static string BuildPowerShellScriptPreview(
        BackupExecutionRequest request,
        string? ibcmdPath,
        string? pgDumpPath,
        bool isMsSqlExpress = false)
    {
        var dbms = ParseDbmsKind(request.Infobase.Dbms);
        var dbName = request.Infobase.DbName ?? request.Infobase.NameText;
        var dbServer = request.Infobase.DbServer ?? "localhost";
        var dbUser = !string.IsNullOrWhiteSpace(request.DbAuth.UserName)
            ? request.DbAuth.UserName.Trim()
            : request.Infobase.DbUser?.Trim();
        var sqlDir = string.IsNullOrWhiteSpace(request.SqlDestinationDirectory)
            ? @"C:\Backups\SQL"
            : request.SqlDestinationDirectory.Trim();
        var dtDir = string.IsNullOrWhiteSpace(request.DtDestinationDirectory)
            ? BuildDefaultSubdirectory(null, "dt", request.Infobase.NameText)
            : request.DtDestinationDirectory.Trim();
        var safeBase = SanitizeFileNamePart(request.Infobase.NameText);
        var ibcmd = string.IsNullOrWhiteSpace(ibcmdPath) ? "ibcmd.exe" : ibcmdPath;
        var pgDump = string.IsNullOrWhiteSpace(pgDumpPath) ? "pg_dump.exe" : pgDumpPath;

        var lines = new List<string>
        {
            "# Автономный скрипт резервного копирования (Центр администрирования 1С)",
            $"# База: {request.Infobase.NameText} ({FormatDbmsDisplayName(dbms, request.Infobase.Dbms)}, {request.Profile.PlatformVersion})",
            "$ErrorActionPreference = 'Stop'",
            "$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'",
            $"$ibcmd = '{ibcmd.Replace("'", "''", StringComparison.Ordinal)}'",
            "$tempData = Join-Path $env:TEMP ('ac1c-ibcmd-' + [guid]::NewGuid().ToString('N'))",
            string.Empty,
            "try {"
        };

        if (request.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
        {
            if (dbms == BackupDbmsKind.MsSqlServer)
            {
                var sqlFlags = new List<string>();
                if (request.CopyOnly) sqlFlags.Add("COPY_ONLY");
                if (request.Compression && !isMsSqlExpress) sqlFlags.Add("COMPRESSION");
                if (request.Checksum) sqlFlags.Add("CHECKSUM");
                sqlFlags.Add("INIT");
                sqlFlags.Add("STATS = 5");

                lines.Add($"  $bakFile = '{sqlDir.Replace("'", "''", StringComparison.Ordinal)}\\{safeBase}_' + $stamp + '.bak'");
                var authArgs = request.DbAuth.UseWindowsAuthentication || string.IsNullOrWhiteSpace(dbUser)
                    ? "-E"
                    : $"-U '{dbUser.Replace("'", "''", StringComparison.Ordinal)}'";
                lines.Add($"  sqlcmd -S '{dbServer.Replace("'", "''", StringComparison.Ordinal)}' {authArgs} -b -Q \"BACKUP DATABASE {EscapeSqlIdentifier(dbName)} TO DISK = N'$bakFile' WITH {string.Join(", ", sqlFlags)}\"");
                lines.Add("  if ($LASTEXITCODE -ne 0) { throw \"sqlcmd BACKUP завершился с кодом $LASTEXITCODE\" }");
                if (request.VerifyAfter)
                {
                    var verifyWith = request.Checksum ? " WITH CHECKSUM" : string.Empty;
                    lines.Add($"  sqlcmd -S '{dbServer.Replace("'", "''", StringComparison.Ordinal)}' {authArgs} -b -Q \"RESTORE VERIFYONLY FROM DISK = N'$bakFile'{verifyWith}\"");
                    lines.Add("  if ($LASTEXITCODE -ne 0) { throw \"RESTORE VERIFYONLY завершился с кодом $LASTEXITCODE\" }");
                }

                lines.Add(string.Empty);
            }
            else if (dbms == BackupDbmsKind.PostgreSql)
            {
                var (host, port) = ParsePostgreSqlServer(dbServer);
                lines.Add($"  $dumpFile = '{sqlDir.Replace("'", "''", StringComparison.Ordinal)}\\{safeBase}_' + $stamp + '.dump'");
                lines.Add("  # Используйте .pgpass или задайте $env:PGPASSWORD перед запуском");
                lines.Add($"  & '{pgDump.Replace("'", "''", StringComparison.Ordinal)}' -Fc -Z 6 -h '{host}' -p '{port}' {(string.IsNullOrWhiteSpace(dbUser) ? string.Empty : $"-U '{dbUser.Replace("'", "''", StringComparison.Ordinal)}' ")}-d '{dbName.Replace("'", "''", StringComparison.Ordinal)}' -f $dumpFile");
                lines.Add("  if ($LASTEXITCODE -ne 0) { throw \"pg_dump завершился с кодом $LASTEXITCODE\" }");
                if (request.VerifyAfter)
                {
                    var pgRestore = pgDump.EndsWith("pg_dump.exe", StringComparison.OrdinalIgnoreCase)
                        ? pgDump[..^"pg_dump.exe".Length] + "pg_restore.exe"
                        : "pg_restore.exe";
                    lines.Add($"  & '{pgRestore.Replace("'", "''", StringComparison.Ordinal)}' --list $dumpFile | Out-Null");
                    lines.Add("  if ($LASTEXITCODE -ne 0) { throw \"pg_restore --list завершился с кодом $LASTEXITCODE\" }");
                }

                lines.Add(string.Empty);
            }
        }

        if (request.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt)
        {
            lines.Add($"  $dtFile = '{dtDir.Replace("'", "''", StringComparison.Ordinal)}\\{safeBase}_' + $stamp + '.dt'");
            lines.Add("  New-Item -ItemType Directory -Path $tempData -Force | Out-Null");
            if (!request.DbAuth.UseWindowsAuthentication && !string.IsNullOrWhiteSpace(dbUser))
            {
                lines.Add("  $dbPwd = if ($env:ONEC_DB_PWD) { $env:ONEC_DB_PWD } else { [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR((Read-Host 'Пароль СУБД' -AsSecureString))) }");
                lines.Add($"  $dbPwd | & $ibcmd infobase dump --dbms={request.Infobase.Dbms ?? "MSSQLServer"} --database-server=\"{dbServer}\" `");
                lines.Add($"    --database-name=\"{dbName}\" --database-user=\"{dbUser}\" --request-database-password `");
                lines.Add("    --data=\"$tempData\" \"$dtFile\"");
            }
            else
            {
                lines.Add($"  & $ibcmd infobase dump --dbms={request.Infobase.Dbms ?? "MSSQLServer"} --database-server=\"{dbServer}\" `");
                lines.Add($"    --database-name=\"{dbName}\" --data=\"$tempData\" \"$dtFile\"");
            }

            lines.Add("  if ($LASTEXITCODE -ne 0) { throw \"ibcmd dump завершился с кодом $LASTEXITCODE\" }");
        }

        lines.Add("} finally {");
        lines.Add("  if (Test-Path $tempData) { Remove-Item $tempData -Recurse -Force -ErrorAction SilentlyContinue }");
        lines.Add("}");
        return string.Join(Environment.NewLine, lines);
    }

    public static string FormatByteSize(long? bytes)
    {
        if (bytes is null or < 0)
            return "-";

        double value = bytes.Value;
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var unitIdx = 0;
        while (value >= 1024.0 && unitIdx < units.Length - 1)
        {
            value /= 1024.0;
            unitIdx++;
        }

        return unitIdx == 0
            ? $"{bytes.Value.ToString("N0", CultureInfo.GetCultureInfo("ru-RU"))} Б"
            : $"{value.ToString("0.0", CultureInfo.GetCultureInfo("ru-RU"))} {units[unitIdx]}";
    }

    public static string BuildDatabaseCredentialKey(BackupDbmsKind dbms, string? dbServer, string? dbName, string? dbUser)
        => $"{dbms}|{(dbServer ?? string.Empty).Trim().ToLowerInvariant()}|{(dbName ?? string.Empty).Trim().ToLowerInvariant()}|{(dbUser ?? string.Empty).Trim().ToLowerInvariant()}";

    public static string BuildInfobaseAdminCredentialKey(Guid serverConnectionId, string? clusterUuid, string? infobaseUuid, string? userName)
        => $"OneCAdmin|{serverConnectionId:N}|{(clusterUuid ?? string.Empty).Trim().ToUpperInvariant()}|{(infobaseUuid ?? string.Empty).Trim().ToUpperInvariant()}|{(userName ?? string.Empty).Trim().ToLowerInvariant()}";

    [GeneratedRegex(@"\bport\s*=\s*(?<port>\d+)\s*;?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PgPortParamRegex();

    [GeneratedRegex(@"(?:(?<pct>\d{1,3})\s*(?:percent|%|проц\.?)|Обработано\s+(?<pct>\d{1,3})\s*%?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MsSqlPercentRegex();
}
