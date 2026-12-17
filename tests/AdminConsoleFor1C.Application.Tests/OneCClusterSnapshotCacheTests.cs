using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class OneCClusterSnapshotCacheTests
{
    private static OneCServerConnectionProfile Profile(string host = "srv.test") => new()
    {
        Name = host, Host = host, PlatformVersion = "8.3.27.2170", PlatformDirectory = @"C:\1C\bin"
    };

    [Fact]
    public void EnforcesProfileEqualityTtlAndIncludesSessions()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var cache = new OneCClusterSnapshotCache(TimeSpan.FromMinutes(2), clock);
        var profile = Profile();
        var cluster = new OneCClusterInfo { Uuid = "11111111-1111-1111-1111-111111111111", Name = "Main" };

        cache.Set(profile, [cluster], clock.GetUtcNow(), includesSessions: false);
        Assert.True(cache.TryGet(profile, requireSessions: false, out _));
        Assert.False(cache.TryGet(profile, requireSessions: true, out _));

        // Full snapshot replaces infobase-only snapshot.
        cache.Set(profile, [cluster], clock.GetUtcNow().AddSeconds(10), includesSessions: true, "warn");
        Assert.True(cache.TryGet(profile, requireSessions: true, out var full));
        Assert.Equal("warn", full!.Warning);

        // Older infobase-only snapshot does not overwrite newer full snapshot.
        cache.Set(profile, [], clock.GetUtcNow().AddSeconds(5), includesSessions: false);
        Assert.True(cache.TryGet(profile, requireSessions: true, out _));

        // TTL expiry clears snapshot.
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.False(cache.TryGet(profile, requireSessions: false, out _));

        // Profile change invalidates cached entry.
        cache.Set(profile, [cluster], clock.GetUtcNow(), includesSessions: true);
        Assert.False(cache.TryGet(profile with { AgentPort = 2540 }, requireSessions: false, out _));
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public void Advance(TimeSpan delta) => now += delta;
        public override DateTimeOffset GetUtcNow() => now;
    }
}
