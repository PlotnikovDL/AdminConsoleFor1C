using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCCachedServerSnapshot(
    OneCServerConnectionProfile Profile,
    IReadOnlyList<OneCClusterInfo> Clusters,
    DateTimeOffset UpdatedAt,
    bool IncludesSessions,
    string? Warning = null);

// Shares fresh cluster/infobase/session snapshots across views without serving stale profiles or fake empty sessions.
public sealed class OneCClusterSnapshotCache
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(3);

    private readonly object sync = new();
    private readonly Dictionary<Guid, OneCCachedServerSnapshot> entries = [];
    private readonly TimeSpan ttl;
    private readonly TimeProvider timeProvider;

    public OneCClusterSnapshotCache(TimeSpan? ttl = null, TimeProvider? timeProvider = null)
    {
        var resolvedTtl = ttl ?? DefaultTtl;
        if (resolvedTtl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl), "Время жизни кэша должно быть положительным.");
        this.ttl = resolvedTtl;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool TryGet(OneCServerConnectionProfile profile, bool requireSessions, out OneCCachedServerSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(profile);
        lock (sync)
        {
            if (!entries.TryGetValue(profile.Id, out var existing))
            {
                snapshot = null;
                return false;
            }

            if (existing.Profile != profile || IsExpired(existing))
            {
                entries.Remove(profile.Id);
                snapshot = null;
                return false;
            }

            if (requireSessions && !existing.IncludesSessions)
            {
                snapshot = null;
                return false;
            }

            snapshot = existing;
            return true;
        }
    }

    public void Set(OneCServerConnectionProfile profile, IReadOnlyList<OneCClusterInfo> clusters,
        DateTimeOffset updatedAt, bool includesSessions, string? warning = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clusters);
        lock (sync)
        {
            if (!includesSessions
                && entries.TryGetValue(profile.Id, out var existing)
                && existing.Profile == profile
                && existing.IncludesSessions
                && !IsExpired(existing)
                && existing.UpdatedAt >= updatedAt)
            {
                // Do not replace a newer full snapshot (with sessions) with an infobases-only snapshot.
                return;
            }

            entries[profile.Id] = new(profile, clusters, updatedAt, includesSessions, warning);
        }
    }

    public void Invalidate(Guid connectionId)
    {
        lock (sync) entries.Remove(connectionId);
    }

    public void Clear()
    {
        lock (sync) entries.Clear();
    }

    private bool IsExpired(OneCCachedServerSnapshot snapshot)
        => timeProvider.GetUtcNow() - snapshot.UpdatedAt.ToUniversalTime() >= ttl;
}
