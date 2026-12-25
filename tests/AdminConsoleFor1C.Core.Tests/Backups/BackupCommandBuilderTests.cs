using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Diagnostics;
using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Core.Tests.Backups;

public sealed class BackupCommandBuilderTests
{
    [Theory]
    [InlineData("MSSQLServer", BackupDbmsKind.MsSqlServer)]
    [InlineData("MS SQL Server", BackupDbmsKind.MsSqlServer)]
    [InlineData("PostgreSQL", BackupDbmsKind.PostgreSql)]
    [InlineData("OracleDatabase", BackupDbmsKind.Unknown)]
    [InlineData(null, BackupDbmsKind.Unknown)]
    public void ParseDbmsKind_MapsKnownValues(string? raw, BackupDbmsKind expected)
    {
        Assert.Equal(expected, BackupCommandBuilder.ParseDbmsKind(raw));
    }

    [Theory]
    [InlineData(@"D:\Backups\erp.bak", BackupArtifactFormat.MsSqlBak)]
    [InlineData(@"D:\Backups\doc.dump", BackupArtifactFormat.PostgreSqlDump)]
    [InlineData(@"D:\Backups\doc.backup", BackupArtifactFormat.PostgreSqlDump)]
    [InlineData(@"D:\Backups\erp.dt", BackupArtifactFormat.OneCDt)]
    [InlineData(@"D:\Backups\readme.txt", BackupArtifactFormat.Unknown)]
    public void DetectArtifactFormat_DetectsByExtension(string path, BackupArtifactFormat expected)
    {
        Assert.Equal(expected, BackupCommandBuilder.DetectArtifactFormat(path));
    }

    [Theory]
    [InlineData(BackupArtifactFormat.MsSqlBak, BackupDbmsKind.MsSqlServer, true)]
    [InlineData(BackupArtifactFormat.MsSqlBak, BackupDbmsKind.PostgreSql, false)]
    [InlineData(BackupArtifactFormat.PostgreSqlDump, BackupDbmsKind.PostgreSql, true)]
    [InlineData(BackupArtifactFormat.PostgreSqlDump, BackupDbmsKind.MsSqlServer, false)]
    [InlineData(BackupArtifactFormat.OneCDt, BackupDbmsKind.MsSqlServer, true)]
    [InlineData(BackupArtifactFormat.OneCDt, BackupDbmsKind.PostgreSql, true)]
    [InlineData(BackupArtifactFormat.Unknown, BackupDbmsKind.MsSqlServer, false)]
    public void IsFormatCompatibleWithDbms_ValidatesMatrix(BackupArtifactFormat format, BackupDbmsKind dbms, bool expected)
    {
        Assert.Equal(expected, BackupCommandBuilder.IsFormatCompatibleWithDbms(format, dbms));
    }

    [Theory]
    [InlineData("srv-pg-01 port=5432;", "srv-pg-01", 5432)]
    [InlineData("srv-pg-02 port=6432", "srv-pg-02", 6432)]
    [InlineData("localhost:5433", "localhost", 5433)]
    [InlineData("pg.internal", "pg.internal", 5432)]
    [InlineData("", "localhost", 5432)]
    public void ParsePostgreSqlServer_ExtractsHostAndPort(string raw, string expectedHost, int expectedPort)
    {
        var (host, port) = BackupCommandBuilder.ParsePostgreSqlServer(raw);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Fact]
    public void BuildMsSqlBackupSql_SkipsCompressionOnExpress_AndEscapesIdentifiers()
    {
        var sqlStandard = BackupCommandBuilder.BuildMsSqlBackupSql(
            "erp]prod", @"D:\Backups\it's\erp.bak", copyOnly: true, compression: true, checksum: true, isExpress: false);
        Assert.Contains("[erp]]prod]", sqlStandard);
        Assert.Contains("N'D:\\Backups\\it''s\\erp.bak'", sqlStandard);
        Assert.Contains("COPY_ONLY", sqlStandard);
        Assert.Contains("COMPRESSION", sqlStandard);
        Assert.Contains("CHECKSUM", sqlStandard);

        var sqlExpress = BackupCommandBuilder.BuildMsSqlBackupSql(
            "erp_prod", @"D:\Backups\erp.bak", copyOnly: true, compression: true, checksum: true, isExpress: true);
        Assert.DoesNotContain("COMPRESSION", sqlExpress);
        Assert.Contains("COPY_ONLY", sqlExpress);
        Assert.Contains("CHECKSUM", sqlExpress);
    }

    [Fact]
    public void BuildIbcmdArguments_UsesCanonicalOrderAndStdinPasswordFlag()
    {
        var ib = new OneCInfobaseSummaryInfo
        {
            Uuid = "11111111-1111-1111-1111-111111111111",
            Name = "erp_prod",
            Dbms = "MSSQLServer",
            DbServer = @"SRV-SQL\PROD",
            DbName = "erp_prod_db",
            DbUser = "svc_1c"
        };

        var dumpArgs = BackupCommandBuilder.BuildIbcmdDumpArguments(
            ib, @"C:\Temp\data1", @"D:\Backups\erp.dt", "svc_1c", useDatabasePasswordStdin: true,
            new OneCInfobaseCredentials("Admin", "TopSecret123"));

        Assert.Equal("infobase", dumpArgs[0]);
        Assert.Equal("dump", dumpArgs[1]);
        Assert.Contains("--dbms=MSSQLServer", dumpArgs);
        Assert.Contains("--database-server=SRV-SQL\\PROD", dumpArgs);
        Assert.Contains("--database-name=erp_prod_db", dumpArgs);
        Assert.Contains("--database-user=svc_1c", dumpArgs);
        Assert.Contains("--request-database-password", dumpArgs);
        Assert.Contains("--data=C:\\Temp\\data1", dumpArgs);
        Assert.Contains("--user=Admin", dumpArgs);
        Assert.Contains("--password=TopSecret123", dumpArgs);
        Assert.Equal(@"D:\Backups\erp.dt", dumpArgs[^1]);

        var restoreArgs = BackupCommandBuilder.BuildIbcmdRestoreArguments(
            ib, @"C:\Temp\data2", @"D:\Backups\erp.dt", "svc_1c", useDatabasePasswordStdin: true, null, force: true);
        Assert.Equal("infobase", restoreArgs[0]);
        Assert.Equal("restore", restoreArgs[1]);
        Assert.Contains("--force", restoreArgs);
    }

    [Theory]
    [InlineData("10 percent processed.", 10)]
    [InlineData("5 проц. обработано.", 5)]
    [InlineData("100 проц. обработано.", 100)]
    [InlineData("Обработано 75 процентов.", 75)]
    [InlineData("100 percent processed.", 100)]
    [InlineData("Processed 420 pages for database 'erp'.", null)]
    public void TryParseMsSqlPercent_ParsesEnglishAndRussianStats(string msg, int? expected)
    {
        Assert.Equal(expected, BackupCommandBuilder.TryParseMsSqlPercent(msg));
    }

    [Fact]
    public void BuildMaskedPreview_AndPowerShellPreview_NeverLeakSecrets()
    {
        var req = CreateSampleRequest(BackupMode.SqlAndDt, "MSSQLServer");
        var preview = BackupCommandBuilder.BuildMaskedPreview(req, @"C:\1cv8\ibcmd.exe", null);
        Assert.DoesNotContain("SuperSecretDbPwd!", preview);
        Assert.DoesNotContain("SuperSecretIbPwd!", preview);
        Assert.Contains("--request-database-password", preview);
        Assert.Contains("--password=***", preview);

        var ps = BackupCommandBuilder.BuildPowerShellScriptPreview(req, @"C:\1cv8\ibcmd.exe", null);
        Assert.DoesNotContain("SuperSecretDbPwd!", ps);
        Assert.DoesNotContain("SuperSecretIbPwd!", ps);
        Assert.Contains("sqlcmd", ps);
        Assert.Contains(" -b ", ps);
        Assert.Contains("`", ps);
    }

    [Fact]
    public void SecretRedactor_MasksNewBackupPasswordPatterns()
    {
        var text = "ibcmd infobase dump --database-password=secret1 --password=\"my pass\" -P shortPass Password=sqlSecret;PGPASSWORD=pgSecret";
        var redacted = SecretRedactor.RedactCommandLineSecrets(text);
        Assert.DoesNotContain("secret1", redacted);
        Assert.DoesNotContain("my pass", redacted);
        Assert.DoesNotContain("shortPass", redacted);
        Assert.DoesNotContain("sqlSecret", redacted);
        Assert.DoesNotContain("pgSecret", redacted);
        Assert.Contains("--database-password=***", redacted);
        Assert.Contains("--password=***", redacted);
        Assert.Contains("-P ***", redacted);
        Assert.Contains("Password=***", redacted);
        Assert.Contains("PGPASSWORD=***", redacted);
    }

    [Fact]
    public void AppSettings_NormalizesBackupFields()
    {
        var raw = new AppSettings
        {
            BackupDefaultRootDirectory = @"  ""D:\Backups\1C\""  ",
            BackupDefaultSqlDirectory = @"  \\nas\sql\  ",
            PgDumpExecutablePath = @"  ""C:\Program Files\PostgreSQL\16\bin\pg_dump.exe"" ",
            BackupCommandTimeoutMinutes = 99999
        };

        var normalized = raw.Normalize();
        Assert.Equal(@"D:\Backups\1C", normalized.BackupDefaultRootDirectory);
        Assert.Equal(@"\\nas\sql", normalized.BackupDefaultSqlDirectory);
        Assert.Equal(@"C:\Program Files\PostgreSQL\16\bin\pg_dump.exe", normalized.PgDumpExecutablePath);
        Assert.Equal(AppSettings.MaxBackupCommandTimeoutMinutes, normalized.BackupCommandTimeoutMinutes);
        Assert.True(normalized.ValueEquals(normalized with { }));
        Assert.False(normalized.ValueEquals(normalized with { BackupDefaultCopyOnly = false }));
    }

    [Fact]
    public void OneCAdministrationToolInfo_SupportsIbcmd()
    {
        var tool = new OneCAdministrationToolInfo
        {
            Kind = OneCAdministrationToolKind.Ibcmd,
            FilePath = @"C:\Program Files\1cv8\8.3.27.1688\bin\ibcmd.exe",
            Version = "8.3.27.1688"
        };
        Assert.Equal("ibcmd.exe", tool.FileName);
        Assert.Contains("ibcmd", tool.KindDisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private static BackupExecutionRequest CreateSampleRequest(BackupMode mode, string dbms)
        => new()
        {
            Profile = new OneCServerConnectionProfile
            {
                Name = "SRV-1C-01",
                Host = "srv-1c-01",
                PlatformDirectory = @"C:\Program Files\1cv8\8.3.27.1688\bin",
                PlatformVersion = "8.3.27.1688"
            },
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
            SqlDestinationDirectory = @"D:\Backups\sql",
            DtDestinationDirectory = @"D:\Backups\dt",
            DbAuth = new BackupDatabaseAuth { UserName = "svc_1c", Password = "SuperSecretDbPwd!" },
            InfobaseAdminCredentials = new OneCInfobaseCredentials("Admin", "SuperSecretIbPwd!")
        };
}
