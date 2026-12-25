using System.Xml.Linq;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Core.Tests.Backups;

public sealed class BackupStage2CoreTests
{
    [Fact]
    public void BuildTaskName_And_IsManagedTaskPath_EnforceAdminConsoleFolderBoundary()
    {
        var id = Guid.Parse("12345678-90ab-cdef-1234-567890abcdef");
        var name = BackupTaskSchedulerXmlBuilder.BuildTaskName("УТ 11 / Тест", id);

        Assert.StartsWith(@"\AdminConsoleFor1C\Backup-", name, StringComparison.Ordinal);
        Assert.EndsWith("-12345678", name, StringComparison.Ordinal);
        Assert.True(BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(name));

        Assert.False(BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(@"\Microsoft\Windows\Defrag"));
        Assert.False(BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(@"\AdminConsoleFor1C\..\OtherTask"));
        Assert.False(BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(@"\AdminConsoleFor1C\Sub\Task"));
        Assert.False(BackupTaskSchedulerXmlBuilder.IsManagedTaskPath(@"Backup-OnlyLeaf"));
        Assert.Throws<ArgumentException>(() => BackupTaskSchedulerXmlBuilder.ExtractTaskLeafName(@"\Windows\Task"));
    }

    [Fact]
    public void BuildTaskXml_DailyInteractive_GeneratesValidV14XmlWithEscaping()
    {
        var job = CreateSampleJob(
            name: "Ночной бэкап <УТ & КА>",
            schedule: new BackupScheduleConfig
            {
                Kind = BackupScheduleKind.Daily,
                Hour = 2,
                Minute = 30,
                LogonMode = BackupSchedulerLogonMode.InteractiveToken,
                StartWhenAvailable = true
            });

        var xml = BackupTaskSchedulerXmlBuilder.BuildTaskXml(
            job,
            @"C:\Program Files\AdminConsoleFor1C\AdminConsoleFor1C.App.exe",
            @"DOMAIN\admin",
            commandTimeoutMinutes: 60,
            startBoundaryAnchor: new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.FromHours(3)));

        var doc = XDocument.Parse(xml);
        var ns = doc.Root!.Name.Namespace;
        Assert.Equal("1.4", doc.Root.Attribute("version")?.Value);
        Assert.Contains("Ночной бэкап <УТ & КА>", doc.Descendants(ns + "Description").Single().Value);
        Assert.Equal("InteractiveToken", doc.Descendants(ns + "LogonType").Single().Value);
        Assert.Equal("IgnoreNew", doc.Descendants(ns + "MultipleInstancesPolicy").Single().Value);
        Assert.Equal("2026-12-25T02:30:00", doc.Descendants(ns + "StartBoundary").Single().Value);
        Assert.Equal("1", doc.Descendants(ns + "DaysInterval").Single().Value);
        Assert.Contains("--backup-run --job-id", doc.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal(@"C:\Program Files\AdminConsoleFor1C\AdminConsoleFor1C.App.exe", doc.Descendants(ns + "Command").Single().Value);
    }

    [Fact]
    public void BuildTaskXml_WeeklyStoredPassword_And_Monthly_EmitExpectedTriggers()
    {
        var weeklyJob = CreateSampleJob(
            name: "Еженедельный",
            schedule: new BackupScheduleConfig
            {
                Kind = BackupScheduleKind.Weekly,
                Hour = 4,
                Minute = 15,
                DaysOfWeek = BackupScheduleDaysOfWeek.Monday | BackupScheduleDaysOfWeek.Friday,
                LogonMode = BackupSchedulerLogonMode.StoredPassword
            });

        var weeklyDoc = XDocument.Parse(BackupTaskSchedulerXmlBuilder.BuildTaskXml(
            weeklyJob,
            @"C:\App\AdminConsoleFor1C.App.exe",
            @"PC\User"));
        var ns = weeklyDoc.Root!.Name.Namespace;
        Assert.Equal("Password", weeklyDoc.Descendants(ns + "LogonType").Single().Value);
        Assert.NotNull(weeklyDoc.Descendants(ns + "Monday").SingleOrDefault());
        Assert.NotNull(weeklyDoc.Descendants(ns + "Friday").SingleOrDefault());
        Assert.Null(weeklyDoc.Descendants(ns + "Sunday").SingleOrDefault());

        var monthlyJob = CreateSampleJob(
            name: "Ежемесячный",
            schedule: new BackupScheduleConfig
            {
                Kind = BackupScheduleKind.Monthly,
                Hour = 1,
                Minute = 0,
                DayOfMonth = 15
            });
        var monthlyDoc = XDocument.Parse(BackupTaskSchedulerXmlBuilder.BuildTaskXml(
            monthlyJob,
            @"C:\App\AdminConsoleFor1C.App.exe",
            @"PC\User"));
        Assert.Equal("15", monthlyDoc.Descendants(ns + "Day").Single().Value);
        Assert.Equal(12, monthlyDoc.Descendants(ns + "Months").Single().Elements().Count());
    }

    [Fact]
    public void FormatScheduleSummary_And_RetentionDisplayText_FormatRussianCorrectly()
    {
        Assert.Equal("Только вручную", BackupTaskSchedulerXmlBuilder.FormatScheduleSummary(new BackupScheduleConfig { Kind = BackupScheduleKind.Manual }));
        Assert.Equal("Ежедневно, 03:00", BackupTaskSchedulerXmlBuilder.FormatScheduleSummary(new BackupScheduleConfig { Kind = BackupScheduleKind.Daily, Hour = 3, Minute = 0 }));
        Assert.Equal("Пн-Пт, 22:30", BackupTaskSchedulerXmlBuilder.FormatScheduleSummary(new BackupScheduleConfig { Kind = BackupScheduleKind.Weekly, DaysOfWeek = BackupScheduleDaysOfWeek.Workdays, Hour = 22, Minute = 30 }));
        Assert.Equal("5-го числа, 04:00", BackupTaskSchedulerXmlBuilder.FormatScheduleSummary(new BackupScheduleConfig { Kind = BackupScheduleKind.Monthly, DayOfMonth = 5, Hour = 4, Minute = 0 }));

        Assert.Equal("1 копия", BackupRetentionPolicy.FormatCopiesCount(1));
        Assert.Equal("3 копии", BackupRetentionPolicy.FormatCopiesCount(3));
        Assert.Equal("7 копий", BackupRetentionPolicy.FormatCopiesCount(7));
        Assert.Equal("21 копия", BackupRetentionPolicy.FormatCopiesCount(21));
        Assert.Equal("1 день", BackupRetentionPolicy.FormatDaysCount(1));
        Assert.Equal("4 дня", BackupRetentionPolicy.FormatDaysCount(4));
        Assert.Equal("14 дней", BackupRetentionPolicy.FormatDaysCount(14));
    }

    [Fact]
    public void RetentionEvaluator_TryParseManagedArtifactFileName_RejectsForeignFiles()
    {
        Assert.True(BackupRetentionEvaluator.TryParseManagedArtifactFileName(
            @"D:\Backups\UT_Prod_20261225_030015.bak",
            "UT_Prod",
            out var fmt,
            out _));
        Assert.Equal(BackupArtifactFormat.MsSqlBak, fmt);

        Assert.False(BackupRetentionEvaluator.TryParseManagedArtifactFileName(@"D:\Backups\OtherBase_20261225_030015.bak", "UT_Prod", out _, out _));
        Assert.False(BackupRetentionEvaluator.TryParseManagedArtifactFileName(@"D:\Backups\UT_Prod_manual.bak", "UT_Prod", out _, out _));
        Assert.False(BackupRetentionEvaluator.TryParseManagedArtifactFileName(@"D:\Backups\readme.txt", "UT_Prod", out _, out _));
    }

    [Fact]
    public void RetentionEvaluator_KeepLastCount_EvaluatesFormatsIndependentlyAndProtectsCurrentRun()
    {
        var now = DateTimeOffset.UtcNow;
        var candidates = new List<BackupRetentionCandidate>
        {
            new(@"C:\b\UT_20261225_030000.bak", BackupArtifactFormat.MsSqlBak, now.AddHours(-1), 100),
            new(@"C:\b\UT_20261224_030000.bak", BackupArtifactFormat.MsSqlBak, now.AddDays(-1), 100),
            new(@"C:\b\UT_20261223_030000.bak", BackupArtifactFormat.MsSqlBak, now.AddDays(-2), 100),
            new(@"C:\b\UT_20261225_030500.dt", BackupArtifactFormat.OneCDt, now.AddHours(-1), 50),
            new(@"C:\b\UT_20261224_030500.dt", BackupArtifactFormat.OneCDt, now.AddDays(-1), 50),
            new(@"C:\b\UT_20261223_030500.dt", BackupArtifactFormat.OneCDt, now.AddDays(-2), 50)
        };

        var policy = new BackupRetentionPolicy { Kind = BackupRetentionKind.KeepLastCount, KeepCount = 2 };
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\b\UT_20261225_030000.bak",
            @"C:\b\UT_20261225_030500.dt"
        };

        var expired = BackupRetentionEvaluator.SelectExpiredCandidates(candidates, policy, protectedPaths, now);
        Assert.Equal(2, expired.Count);
        Assert.Contains(expired, static c => c.FilePath.EndsWith("20261223_030000.bak", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(expired, static c => c.FilePath.EndsWith("20261223_030500.dt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RetentionEvaluator_KeepDays_AlwaysPreservesMinimumOneCopy()
    {
        var now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var candidates = new List<BackupRetentionCandidate>
        {
            new(@"C:\b\UT_20261101_030000.bak", BackupArtifactFormat.MsSqlBak, now.AddDays(-54), 100),
            new(@"C:\b\UT_20261110_030000.bak", BackupArtifactFormat.MsSqlBak, now.AddDays(-45), 100),
            new(@"C:\b\UT_20261120_030000.bak", BackupArtifactFormat.MsSqlBak, now.AddDays(-35), 100)
        };

        var policy = new BackupRetentionPolicy { Kind = BackupRetentionKind.KeepDays, KeepDays = 7, MinimumCopiesToKeep = 1 };
        var expired = BackupRetentionEvaluator.SelectExpiredCandidates(candidates, policy, protectedPaths: null, now);

        Assert.Equal(2, expired.Count);
        Assert.DoesNotContain(expired, static c => c.FilePath.EndsWith("20261120_030000.bak", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BackupEventLogFormatter_MapsEventIdsAndRedactsSecrets()
    {
        var okEntry = CreateHistoryEntry(BackupRunStatus.Succeeded, "Расписание", "Успешно");
        var okFmt = BackupEventLogFormatter.Format(okEntry);
        Assert.Equal(BackupEventLogFormatter.BackupSucceededEventId, okFmt.EventId);
        Assert.Equal(BackupEventLogSeverity.Information, okFmt.Severity);

        var failEntry = CreateHistoryEntry(BackupRunStatus.Failed, "Расписание", "Ошибка --db-pwd=TopSecret999");
        var failFmt = BackupEventLogFormatter.Format(failEntry);
        Assert.Equal(BackupEventLogFormatter.BackupFailedEventId, failFmt.EventId);
        Assert.Equal(BackupEventLogSeverity.Error, failFmt.Severity);
        Assert.DoesNotContain("TopSecret999", failFmt.Message);

        var retWarnEntry = okEntry with { Retention = new BackupRetentionSummary { Warnings = ["Нет доступа к папке SQL"] } };
        var retFmt = BackupEventLogFormatter.Format(retWarnEntry);
        Assert.Equal(BackupEventLogFormatter.RetentionWarningEventId, retFmt.EventId);
        Assert.Equal(BackupEventLogSeverity.Warning, retFmt.Severity);

        var restoreFail = CreateHistoryEntry(BackupRunStatus.Failed, "Восстановление", "Сбой");
        Assert.Equal(BackupEventLogFormatter.RestoreFailedEventId, BackupEventLogFormatter.Format(restoreFail).EventId);
    }

    [Fact]
    public void AppSettings_NormalizesAndComparesStage2BackupOptions()
    {
        var defaults = new AppSettings();
        Assert.Equal(BackupSchedulerLogonMode.StoredPassword, defaults.BackupDefaultSchedulerLogonMode);
        Assert.Equal(BackupSchedulerLogonMode.StoredPassword, new BackupScheduleConfig().LogonMode);

        var raw = new AppSettings
        {
            BackupEventLogEnabled = true,
            BackupDefaultSchedulerLogonMode = BackupSchedulerLogonMode.InteractiveToken,
            BackupDefaultRetentionKind = BackupRetentionKind.KeepDays,
            BackupDefaultRetentionCount = 9999,
            BackupDefaultRetentionDays = 99999
        };

        var normalized = raw.Normalize();
        Assert.True(normalized.BackupEventLogEnabled);
        Assert.Equal(BackupSchedulerLogonMode.InteractiveToken, normalized.BackupDefaultSchedulerLogonMode);
        Assert.Equal(BackupRetentionKind.KeepDays, normalized.BackupDefaultRetentionKind);
        Assert.Equal(BackupRetentionPolicy.MaxKeepCount, normalized.BackupDefaultRetentionCount);
        Assert.Equal(BackupRetentionPolicy.MaxKeepDays, normalized.BackupDefaultRetentionDays);
        Assert.False(normalized.ValueEquals(defaults));
    }

    [Fact]
    public void ResolveBestKnownInfobaseDetails_And_SuggestServerDbDefaults_PrioritizeLiveJobsAndHistory()
    {
        var serverId = Guid.NewGuid();
        var clusterId = "11111111-1111-1111-1111-111111111111";
        var baseUuid = "22222222-2222-2222-2222-222222222222";
        var bareBase = new AdminConsoleFor1C.Core.Administration.OneCInfobaseSummaryInfo
        {
            Uuid = baseUuid,
            Name = "DemoTrade"
        };

        var history = new[]
        {
            CreateHistoryEntry(BackupRunStatus.Succeeded, "Вручную", "OK") with
            {
                ServerConnectionId = serverId,
                ServerName = "SRV-1C-01:6540",
                ClusterUuid = clusterId,
                InfobaseUuid = baseUuid,
                InfobaseName = "DemoTrade",
                DbmsKind = BackupDbmsKind.MsSqlServer,
                DbServer = "SRV-1C-01",
                DbName = "DemoTrade_Hist",
                DbUser = "sa"
            }
        };

        // 1. Falls back to history when live rac info is absent and no saved job exists.
        var (fromHistory, historySource) = BackupCommandBuilder.ResolveBestKnownInfobaseDetails(
            serverId, "SRV-1C-01:6540", "SRV-1C-01", bareBase, savedJobs: [], historyEntries: history);
        Assert.Equal("журнала прошлых копий", historySource);
        Assert.Equal("MSSQLServer", fromHistory.Dbms);
        Assert.Equal("SRV-1C-01", fromHistory.DbServer);
        Assert.Equal("DemoTrade_Hist", fromHistory.DbName);
        Assert.Equal("sa", fromHistory.DbUser);
        Assert.True(fromHistory.HasDetailedInfo);

        // 2. Saved job takes priority over history.
        var savedJob = CreateSampleJob("DemoTrade", new BackupScheduleConfig()) with
        {
            Target = new BackupJobTargetSnapshot
            {
                ServerConnectionId = serverId,
                ServerName = "SRV-1C-01:6540",
                Host = "SRV-1C-01",
                ClusterUuid = clusterId,
                ClusterName = "Main",
                InfobaseUuid = baseUuid,
                InfobaseName = "DemoTrade",
                Dbms = "PostgreSQL",
                DbmsKind = BackupDbmsKind.PostgreSql,
                DbServer = "PG-SRV-01",
                DbName = "demo_trade_pg",
                DbUser = "postgres"
            },
            DbUserName = "postgres"
        };
        var (fromJob, jobSource) = BackupCommandBuilder.ResolveBestKnownInfobaseDetails(
            serverId, "SRV-1C-01:6540", "SRV-1C-01", bareBase, savedJobs: [savedJob], historyEntries: history);
        Assert.Equal("профиля сохранённого задания", jobSource);
        Assert.Equal("PostgreSQL", fromJob.Dbms);
        Assert.Equal("PG-SRV-01", fromJob.DbServer);
        Assert.Equal("demo_trade_pg", fromJob.DbName);

        // 3. Live rac info takes priority over everything.
        var liveBase = bareBase with { Dbms = "MSSQLServer", DbServer = "LIVE-SQL", DbName = "LiveDb", HasDetailedInfo = true };
        var (fromLive, liveSource) = BackupCommandBuilder.ResolveBestKnownInfobaseDetails(
            serverId, "SRV-1C-01:6540", "SRV-1C-01", liveBase, savedJobs: [savedJob], historyEntries: history);
        Assert.Null(liveSource);
        Assert.Equal("LIVE-SQL", fromLive.DbServer);
        Assert.Equal("LiveDb", fromLive.DbName);

        // 4. Server-level suggestion for a brand-new base reuses sibling server defaults without guessing DbName.
        var (suggestedDbms, suggestedServer, suggestedUser) = BackupCommandBuilder.SuggestServerDbDefaults(
            serverId, "SRV-1C-01:6540", "SRV-1C-01", siblingLiveDetails: [], savedJobs: [], historyEntries: history);
        Assert.Equal(BackupDbmsKind.MsSqlServer, suggestedDbms);
        Assert.Equal("SRV-1C-01", suggestedServer);
        Assert.Equal("sa", suggestedUser);
    }

    private static BackupJobProfile CreateSampleJob(string name, BackupScheduleConfig schedule) => new()
    {
        Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
        Name = name,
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
            DbName = "ut_prod_db"
        },
        Mode = BackupMode.SqlOnly,
        SqlDestinationDirectory = @"\\srv-nas\backups\ut",
        Schedule = schedule
    };

    private static BackupHistoryEntry CreateHistoryEntry(BackupRunStatus status, string trigger, string summary) => new()
    {
        StartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
        FinishedAtUtc = DateTimeOffset.UtcNow,
        ServerConnectionId = Guid.NewGuid(),
        ServerName = "SRV-1C-01:1540",
        ClusterUuid = "c1",
        ClusterName = "Main",
        InfobaseUuid = "i1",
        InfobaseName = "UT_Prod",
        PlatformVersion = "8.3.27.2214",
        DbmsKind = BackupDbmsKind.MsSqlServer,
        DbServer = "SRV-SQL-01",
        DbName = "ut_prod_db",
        Mode = BackupMode.SqlOnly,
        Trigger = trigger,
        Status = status,
        StatusSummary = summary
    };
}
