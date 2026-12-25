using System.Diagnostics;
using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;
using Microsoft.Data.SqlClient;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class SqlBackupEngine : ISqlBackupEngine
{
    public async Task<SqlServerPreflightInfo> CheckMsSqlAsync(
        string dbServer,
        string dbName,
        BackupDatabaseAuth auth,
        CancellationToken cancellationToken = default)
    {
        var connStr = BuildMsSqlConnectionString(dbServer, "master", auth, connectTimeoutSeconds: 10);
        await using var connection = new SqlConnection(connStr);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        const string sql = """
            SELECT
                CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)),
                CAST(SERVERPROPERTY('Edition') AS nvarchar(256)),
                CAST(SERVERPROPERTY('EngineEdition') AS int),
                (SELECT recovery_model_desc FROM sys.databases WHERE name = @dbName),
                CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(512))
            """;

        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 15 };
        cmd.Parameters.AddWithValue("@dbName", dbName.Trim());
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("SQL Server не вернул сведения об экземпляре.");

        var version = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
        var edition = reader.IsDBNull(1) ? "MS SQL Server" : reader.GetString(1);
        var engineEdition = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
        var recoveryModel = reader.IsDBNull(3) ? null : reader.GetString(3);
        var defaultBackupPath = reader.IsDBNull(4) ? null : reader.GetString(4)?.Trim().TrimEnd('\\', '/');
        var isExpress = engineEdition == 4 || edition.Contains("Express", StringComparison.OrdinalIgnoreCase);

        return new SqlServerPreflightInfo(version, edition, isExpress, recoveryModel is not null, recoveryModel, defaultBackupPath);
    }

    public async Task<long?> ExecuteMsSqlBackupAsync(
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
        CancellationToken cancellationToken = default)
    {
        var connStr = BuildMsSqlConnectionString(dbServer, "master", auth);
        await using var connection = new SqlConnection(connStr);
        connection.InfoMessage += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(args.Message)) return;
            var pct = BackupCommandBuilder.TryParseMsSqlPercent(args.Message);
            progress?.Report((pct ?? 0, args.Message.Trim()));
        };

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // MS SQL BACKUP DATABASE does not create missing folders; ensure the target directory exists on the SQL host.
        var targetDirectory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(targetDirectory))
        {
            try
            {
                await using var mkdirCmd = new SqlCommand("EXEC master.sys.xp_create_subdir @dir;", connection)
                {
                    CommandTimeout = 15
                };
                mkdirCmd.Parameters.AddWithValue("@dir", targetDirectory);
                await mkdirCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SqlException)
            {
                // Ignore if xp_create_subdir is unavailable or folder already exists; BACKUP DATABASE will report any actual I/O error.
            }
        }

        var sql = BackupCommandBuilder.BuildMsSqlBackupSql(dbName, filePath, copyOnly, compression, checksum, isExpress);
        await using var cmd = new SqlCommand(sql, connection)
        {
            CommandTimeout = Math.Max(0, timeoutSeconds)
        };
        try
        {
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException ex) when (ex.Number == 3201)
        {
            var hint = ex.Message.Contains(" 5(", StringComparison.Ordinal)
                ? " У учётной записи службы MS SQL Server (NT Service\\MSSQLSERVER) нет прав записи в указанную папку - выдайте права «Изменение» или используйте штатную папку бэкапов MS SQL (кнопка «Папка SQL»)."
                : ex.Message.Contains(" 3(", StringComparison.Ordinal)
                    ? " Каталог не существует на сервере MS SQL и не удалось создать его автоматически - выберите существующую папку на сервере SQL или нажмите «Папка SQL»."
                    : string.Empty;
            throw new InvalidOperationException(ex.Message + hint, ex);
        }

        // Read actual backup size from msdb so protected local folders (MSSQL\Backup) and remote SQL hosts report exact bytes.
        try
        {
            const string sizeSql = """
                SELECT TOP (1) CAST(COALESCE(bs.compressed_backup_size, bs.backup_size) AS bigint)
                FROM msdb.dbo.backupset AS bs
                INNER JOIN msdb.dbo.backupmediafamily AS bmf ON bs.media_set_id = bmf.media_set_id
                WHERE bs.database_name = @dbName AND bmf.physical_device_name = @filePath
                ORDER BY bs.backup_finish_date DESC;
                """;
            await using var sizeCmd = new SqlCommand(sizeSql, connection) { CommandTimeout = 10 };
            sizeCmd.Parameters.AddWithValue("@dbName", dbName.Trim());
            sizeCmd.Parameters.AddWithValue("@filePath", filePath);
            var raw = await sizeCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (raw is long bytes && bytes > 0)
                return bytes;
            if (raw is decimal dec && dec > 0)
                return (long)dec;
        }
        catch (Exception)
        {
            // Size lookup is best-effort and must not fail a completed backup.
        }

        return null;
    }

    public async Task VerifyMsSqlBackupAsync(
        string dbServer,
        string filePath,
        BackupDatabaseAuth auth,
        bool checksum,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default)
    {
        var connStr = BuildMsSqlConnectionString(dbServer, "master", auth);
        await using var connection = new SqlConnection(connStr);
        connection.InfoMessage += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Message))
                log?.Report(args.Message.Trim());
        };

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var sql = BackupCommandBuilder.BuildMsSqlVerifySql(filePath, checksum);
        await using var cmd = new SqlCommand(sql, connection)
        {
            CommandTimeout = Math.Max(0, timeoutSeconds)
        };
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ExecuteMsSqlRestoreAsync(
        string dbServer,
        string dbName,
        string filePath,
        BackupDatabaseAuth auth,
        bool checksum,
        int timeoutSeconds,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken cancellationToken = default)
    {
        var connStr = BuildMsSqlConnectionString(dbServer, "master", auth);
        await using var connection = new SqlConnection(connStr);
        connection.InfoMessage += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(args.Message)) return;
            var pct = BackupCommandBuilder.TryParseMsSqlPercent(args.Message);
            progress?.Report((pct ?? 0, args.Message.Trim()));
        };

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var switchedToSingleUser = false;
        try
        {
            var singleUserSql = BackupCommandBuilder.BuildMsSqlSetSingleUserSql(dbName);
            await using (var singleCmd = new SqlCommand(singleUserSql, connection) { CommandTimeout = 60 })
            {
                await singleCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            switchedToSingleUser = true;
            var restoreSql = BackupCommandBuilder.BuildMsSqlRestoreSql(dbName, filePath, checksum);
            await using (var restoreCmd = new SqlCommand(restoreSql, connection) { CommandTimeout = Math.Max(0, timeoutSeconds) })
            {
                await restoreCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (switchedToSingleUser)
            {
                try
                {
                    if (connection.State != System.Data.ConnectionState.Open)
                        await connection.OpenAsync(CancellationToken.None).ConfigureAwait(false);
                    var multiUserSql = BackupCommandBuilder.BuildMsSqlSetMultiUserSql(dbName);
                    await using var multiCmd = new SqlCommand(multiUserSql, connection) { CommandTimeout = 30 };
                    await multiCmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Best-effort MULTI_USER recovery; original error (if any) must not be masked.
                }
            }
        }
    }

    public async Task ExecutePgDumpAsync(
        string pgDumpPath,
        string host,
        int port,
        string? user,
        string? password,
        string dbName,
        string filePath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default)
    {
        var args = BackupCommandBuilder.BuildPgDumpArguments(host, port, user, dbName, filePath);
        await RunPostgresProcessAsync(pgDumpPath, args, password, timeoutSeconds, log, captureStdoutCount: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> VerifyPgDumpAsync(
        string pgRestorePath,
        string filePath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default)
    {
        var args = BackupCommandBuilder.BuildPgRestoreListArguments(filePath);
        return await RunPostgresProcessAsync(pgRestorePath, args, password: null, timeoutSeconds, log, captureStdoutCount: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task ExecutePgRestoreAsync(
        string pgRestorePath,
        string host,
        int port,
        string? user,
        string? password,
        string dbName,
        string filePath,
        int timeoutSeconds,
        IProgress<string>? log,
        CancellationToken cancellationToken = default)
    {
        var args = BackupCommandBuilder.BuildPgRestoreArguments(host, port, user, dbName, filePath);
        await RunPostgresProcessAsync(pgRestorePath, args, password, timeoutSeconds, log, captureStdoutCount: false, cancellationToken).ConfigureAwait(false);
    }

    public static string BuildMsSqlConnectionString(
        string dbServer,
        string initialCatalog,
        BackupDatabaseAuth auth,
        int connectTimeoutSeconds = 15)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = dbServer.Trim(),
            InitialCatalog = initialCatalog,
            Encrypt = SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = auth.TrustServerCertificate,
            ConnectTimeout = connectTimeoutSeconds,
            Pooling = false,
            ApplicationName = "AdminConsoleFor1C"
        };

        if (auth.UseWindowsAuthentication)
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            builder.IntegratedSecurity = false;
            builder.UserID = auth.UserName?.Trim() ?? string.Empty;
            builder.Password = auth.Password ?? string.Empty;
        }

        return builder.ConnectionString;
    }

    private static async Task<int> RunPostgresProcessAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string? password,
        int timeoutSeconds,
        IProgress<string>? log,
        bool captureStdoutCount,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        if (!string.IsNullOrEmpty(password))
            startInfo.Environment["PGPASSWORD"] = password;
        else
            startInfo.Environment.Remove("PGPASSWORD");

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Не удалось запустить процесс «{executablePath}».");

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeoutSeconds > 0)
            linkedCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var stderrLines = new List<string>();
        var stdoutEntries = 0;

        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(linkedCts.Token).ConfigureAwait(false) is { } line)
            {
                if (captureStdoutCount)
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length > 0 && !trimmed.StartsWith(';'))
                        stdoutEntries++;
                }
                else if (!string.IsNullOrWhiteSpace(line))
                {
                    log?.Report(line);
                }
            }
        }, CancellationToken.None);

        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(linkedCts.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                lock (stderrLines)
                {
                    if (stderrLines.Count < 40)
                        stderrLines.Add(line);
                }

                log?.Report(line);
            }
        }, CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (cancellationToken.IsCancellationRequested)
                throw;
            throw new TimeoutException($"Превышено время ожидания ({timeoutSeconds} с) для утилиты «{Path.GetFileName(executablePath)}».");
        }

        try { await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false); }
        catch (OperationCanceledException) { }

        if (process.ExitCode != 0)
        {
            var errDetail = stderrLines.Count > 0
                ? string.Join(Environment.NewLine, stderrLines.TakeLast(8))
                : $"код возврата {process.ExitCode}";
            throw new InvalidOperationException($"Утилита {Path.GetFileName(executablePath)} завершилась с ошибкой ({process.ExitCode}): {errDetail}");
        }

        return stdoutEntries;
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception) { }
    }
}
