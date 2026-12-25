using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Collections;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class ObservableCollectionReconcilerTests
{
    private sealed record RowItem(string Key, string Value, int Generation);

    [Fact]
    public void SyncByKey_EmitsNoEventsAndPreservesReferences_WhenUnchanged()
    {
        var first = new RowItem("a", "one", 1);
        var second = new RowItem("b", "two", 1);
        var collection = new ObservableCollection<RowItem> { first, second };
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        var freshFirst = new RowItem("a", "one", 2);
        var freshSecond = new RowItem("b", "two", 2);
        var changed = ObservableCollectionReconciler.SyncByKey(
            collection,
            [freshFirst, freshSecond],
            static r => r.Key,
            static (a, b) => a.Value == b.Value,
            StringComparer.Ordinal);

        Assert.False(changed);
        Assert.Empty(events);
        Assert.Same(first, collection[0]);
        Assert.Same(second, collection[1]);
    }

    [Fact]
    public void SyncByKey_ReplacesOnlyModifiedRowWithoutReset()
    {
        var first = new RowItem("a", "one", 1);
        var second = new RowItem("b", "two", 1);
        var third = new RowItem("c", "three", 1);
        var collection = new ObservableCollection<RowItem> { first, second, third };
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        var updatedSecond = new RowItem("b", "two-updated", 2);
        var changed = ObservableCollectionReconciler.SyncByKey(
            collection,
            [new RowItem("a", "one", 2), updatedSecond, new RowItem("c", "three", 2)],
            static r => r.Key,
            static (a, b) => a.Value == b.Value,
            StringComparer.Ordinal);

        Assert.True(changed);
        Assert.Equal([NotifyCollectionChangedAction.Replace], events);
        Assert.Same(first, collection[0]);
        Assert.Same(updatedSecond, collection[1]);
        Assert.Same(third, collection[2]);
    }

    [Fact]
    public void SyncByKey_HandlesProgressiveAddRemoveMoveAndDuplicates_WithoutReset()
    {
        var a = new RowItem("a", "1", 1);
        var b = new RowItem("b", "2", 1);
        var c = new RowItem("c", "3", 1);
        var collection = new ObservableCollection<RowItem> { a, b, c };
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        // Remove "b", reorder "c" before "a", insert "d" and a duplicate key "a".
        var d = new RowItem("d", "4", 2);
        var dupA = new RowItem("a", "1-dup", 2);
        var changed = ObservableCollectionReconciler.SyncByKey(
            collection,
            [new RowItem("c", "3", 2), new RowItem("a", "1", 2), d, dupA],
            static r => r.Key,
            static (x, y) => x.Value == y.Value,
            StringComparer.Ordinal);

        Assert.True(changed);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, events);
        Assert.Equal(["c", "a", "d", "a"], collection.Select(static r => r.Key).ToArray());
        Assert.Same(c, collection[0]);
        Assert.Same(a, collection[1]);
        Assert.Same(d, collection[2]);
        Assert.Same(dupA, collection[3]);

        // Clearing to empty resets only when desired is genuinely empty.
        events.Clear();
        Assert.True(ObservableCollectionReconciler.SyncByKey(collection, [], static r => r.Key));
        Assert.Empty(collection);
        Assert.False(ObservableCollectionReconciler.SyncByKey(collection, [], static r => r.Key));
    }

    [Fact]
    public void SyncSequence_UpdatesPositionalItemsWithoutReset()
    {
        var collection = new ObservableCollection<string> { "step1", "step2" };
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        Assert.False(ObservableCollectionReconciler.SyncSequence(collection, ["step1", "step2"], StringComparer.Ordinal.Equals));
        Assert.Empty(events);

        Assert.True(ObservableCollectionReconciler.SyncSequence(collection, ["step1", "step2-edited", "step3"], StringComparer.Ordinal.Equals));
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, events);
        Assert.Equal(["step1", "step2-edited", "step3"], collection);
    }

    [Fact]
    public void CoreRecords_HasSameContent_IgnoresFreshPropertiesDictionaryAndArrayReferences()
    {
        var ib1 = new OneCInfobaseSummaryInfo
        {
            Uuid = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            Name = "Accounting",
            Dbms = "MSSQLServer",
            SessionsDeny = "on",
            HasDetailedInfo = true,
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["name"] = "Accounting" }
        };
        var ib2 = ib1 with
        {
            Uuid = "AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA",
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["name"] = "Accounting" }
        };
        Assert.NotEqual(ib1, ib2);
        Assert.True(ib1.HasSameContent(ib2));
        Assert.False(ib1.HasSameContent(ib2 with { SessionsDeny = "off" }));

        var cl1 = new OneCClusterInfo
        {
            Uuid = "11111111-1111-1111-1111-111111111111",
            Name = "Локальный кластер",
            Host = "srv1",
            Port = 1541,
            Infobases = [ib1],
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["port"] = "1541" }
        };
        var cl2 = cl1 with
        {
            Infobases = [ib2],
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["port"] = "1541" }
        };
        Assert.True(cl1.HasSameClusterMetadata(cl2));
        Assert.False(cl1.HasSameClusterMetadata(cl2 with { Port = 2541 }));

        var s1 = new OneCSessionInfo
        {
            Uuid = "22222222-2222-2222-2222-222222222222",
            SessionId = "42",
            UserName = "Admin",
            MemoryCurrent = 1024,
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["session-id"] = "42" }
        };
        var s2 = s1 with
        {
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["session-id"] = "42" }
        };
        Assert.True(s1.HasSameContent(s2));
        Assert.False(s1.HasSameContent(s2 with { MemoryCurrent = 2048 }));

        var srv1 = new OneCClusterServerInfo
        {
            Uuid = "33333333-3333-3333-3333-333333333333",
            Name = "srv1",
            AgentPort = 1540,
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["name"] = "srv1" }
        };
        var srv2 = srv1 with
        {
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["name"] = "srv1" }
        };
        Assert.True(srv1.HasSameContent(srv2));
        Assert.False(srv1.HasSameContent(srv2 with { AgentPort = 2540 }));

        var proc1 = new OneCWorkingProcessInfo
        {
            Uuid = "44444444-4444-4444-4444-444444444444",
            Host = "srv1",
            Port = 1560,
            MemorySizeKb = 1000,
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["port"] = "1560" }
        };
        var proc2 = proc1 with
        {
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["port"] = "1560" }
        };
        Assert.True(proc1.HasSameContent(proc2));
        Assert.False(proc1.HasSameContent(proc2 with { MemorySizeKb = 2000 }));

        var lic1 = new OneCOccupiedLicenseInfo
        {
            OwnerKind = OneCLicenseOwnerKind.Session,
            SessionUuid = "55555555-5555-5555-5555-555555555555",
            UserName = "User1",
            LicenseType = "soft",
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["license-type"] = "soft" }
        };
        var lic2 = lic1 with
        {
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["license-type"] = "soft" }
        };
        Assert.True(lic1.HasSameContent(lic2));
        Assert.False(lic1.HasSameContent(lic2 with { UserName = "User2" }));

        var now = DateTimeOffset.UtcNow;
        var entryId = Guid.NewGuid();
        var serverId = Guid.NewGuid();
        var h1 = new BackupHistoryEntry
        {
            Id = entryId,
            StartedAtUtc = now,
            FinishedAtUtc = now.AddSeconds(5),
            ServerConnectionId = serverId,
            ServerName = "srv1",
            ClusterUuid = "11111111-1111-1111-1111-111111111111",
            ClusterName = "Local",
            InfobaseUuid = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            InfobaseName = "Accounting",
            Status = BackupRunStatus.Succeeded,
            Artifacts = [new BackupArtifactInfo { Format = BackupArtifactFormat.MsSqlBak, FilePath = @"C:\b\a.bak", SizeBytes = 100 }],
            Steps = [new BackupStepRecord { Name = "SQL", Status = BackupStepStatus.Succeeded }]
        };
        var h2 = h1 with
        {
            Artifacts = [new BackupArtifactInfo { Format = BackupArtifactFormat.MsSqlBak, FilePath = @"C:\b\a.bak", SizeBytes = 100 }],
            Steps = [new BackupStepRecord { Name = "SQL", Status = BackupStepStatus.Succeeded }]
        };
        Assert.NotEqual(h1, h2);
        Assert.True(h1.HasSameContent(h2));
        Assert.False(h1.HasSameContent(h2 with { IsVerified = true }));
    }
}
