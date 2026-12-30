using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Core.Tests.Administration;

public sealed class OverviewHealthEvaluatorTests
{
    [Fact]
    public void EvaluateReturnsHealthySnapshotWhenInfrastructureIsCalm()
    {
        var snapshot = OverviewHealthEvaluator.Evaluate(new OverviewHealthInput
        {
            TotalServers = 4,
            ConnectedServers = 4,
            ClusterCount = 4,
            InfobaseCount = 8,
            HasLocalServicesLoaded = true,
            LocalServiceCount = 4,
            RunningLocalServiceCount = 3,
            BackupJobsCount = 4,
            EnabledBackupJobsCount = 4,
            BackedUp24hCount = 6,
            TotalBackupArchiveSizeText = "69,8 ГБ",
            NextScheduledBackupText = "27.12.2026 02:30",
            ActiveSessionCount = 12,
            LocalProcessCount = 8,
            LocalProcessRamText = "10,5 ГБ",
            HasLicensesLoaded = true,
            LicenseHasKnownSeats = true,
            LicenseTotalKnownSeats = 106,
            LicenseOccupiedCount = 15,
            LicenseRemainingKnownSeats = 91,
            LicensePoolCount = 6,
            LicenseSoftCount = 5,
            LicenseHaspCount = 1
        });

        Assert.Equal(OverviewHealthLevel.Healthy, snapshot.Level);
        Assert.Equal("Всё работает штатно", snapshot.HeroTitle);
        Assert.Empty(snapshot.AttentionItems);
        Assert.False(snapshot.IsEmptyOnboarding);
        Assert.Equal("4 / 4", snapshot.PrimaryStatValue);
        Assert.Equal("91", snapshot.SecondaryStatValue);
        Assert.Equal("В норме", snapshot.ServersCard.BadgeText);
        Assert.Equal("В норме", snapshot.BackupsCard.BadgeText);
        Assert.Equal("Спокойно", snapshot.SessionsCard.BadgeText);
        Assert.Equal("В норме", snapshot.LicensesCard.BadgeText);
    }

    [Fact]
    public void EvaluateReturnsWarningWhenLicenseExpiresAndSessionsBlocked()
    {
        var snapshot = OverviewHealthEvaluator.Evaluate(new OverviewHealthInput
        {
            TotalServers = 2,
            ConnectedServers = 2,
            ClusterCount = 2,
            InfobaseCount = 3,
            BackupJobsCount = 2,
            EnabledBackupJobsCount = 2,
            BackedUp24hCount = 2,
            ActiveSessionCount = 9,
            BlockedSessionCount = 2,
            HasLicensesLoaded = true,
            LicensePoolCount = 2,
            LicenseExpiringSoonCount = 1
        });

        Assert.Equal(OverviewHealthLevel.Warning, snapshot.Level);
        Assert.Equal(2, snapshot.AttentionItems.Count);
        Assert.All(snapshot.AttentionItems, static item => Assert.Equal(OverviewHealthLevel.Warning, item.Level));
        Assert.Contains("2 пункта", snapshot.HeroTitle, StringComparison.Ordinal);
        Assert.Equal(TableCellTone.Attention, snapshot.LicensesCard.BadgeTone);
        Assert.Equal(TableCellTone.Attention, snapshot.SessionsCard.BadgeTone);
    }

    [Fact]
    public void EvaluatePrioritizesCriticalItemsBeforeWarnings()
    {
        var snapshot = OverviewHealthEvaluator.Evaluate(new OverviewHealthInput
        {
            TotalServers = 3,
            ConnectedServers = 2,
            ServerErrorCount = 1,
            InfobaseCount = 4,
            BackupJobsCount = 2,
            FailedBackupsAttentionCount = 1,
            BlockedSessionCount = 1,
            HasLicensesLoaded = true,
            LicenseExpiringSoonCount = 1
        });

        Assert.Equal(OverviewHealthLevel.Critical, snapshot.Level);
        Assert.Equal(4, snapshot.AttentionItems.Count);
        Assert.Equal(OverviewHealthLevel.Critical, snapshot.AttentionItems[0].Level);
        Assert.Equal(OverviewHealthLevel.Critical, snapshot.AttentionItems[1].Level);
        Assert.Equal(OverviewHealthLevel.Warning, snapshot.AttentionItems[2].Level);
        Assert.Equal(OverviewHealthLevel.Warning, snapshot.AttentionItems[3].Level);
        Assert.Equal(OverviewTargetKind.Clusters, snapshot.AttentionItems[0].Target);
        Assert.Equal(OverviewTargetKind.BackupsHistory, snapshot.AttentionItems[1].Target);
    }

    [Fact]
    public void EvaluateShowsFriendlyOnboardingWithoutFalseAlarmOnCleanPc()
    {
        var snapshot = OverviewHealthEvaluator.Evaluate(new OverviewHealthInput
        {
            HasLocalServicesLoaded = true,
            LocalServiceCount = 0,
            TotalServers = 0,
            IsLoadingAny = false
        });

        Assert.Equal(OverviewHealthLevel.Healthy, snapshot.Level);
        Assert.True(snapshot.IsEmptyOnboarding);
        Assert.Equal("Подключите первый сервер 1С", snapshot.HeroTitle);
        Assert.Empty(snapshot.AttentionItems);
    }

    [Fact]
    public void EvaluateWarnsWhenInfobasesHaveNoBackupScheduleAndNoRecentCopies()
    {
        var snapshot = OverviewHealthEvaluator.Evaluate(new OverviewHealthInput
        {
            TotalServers = 1,
            ConnectedServers = 1,
            InfobaseCount = 2,
            BackupJobsCount = 0,
            BackedUp24hCount = 0
        });

        Assert.Equal(OverviewHealthLevel.Warning, snapshot.Level);
        var item = Assert.Single(snapshot.AttentionItems);
        Assert.Equal(OverviewTargetKind.BackupsJobs, item.Target);
        Assert.Equal("Почти всё спокойно - есть 1 замечание", snapshot.HeroTitle);
    }
}
