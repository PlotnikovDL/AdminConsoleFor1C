using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Infrastructure.Services;

// Pools locally managed ras.exe processes by (platform directory, agent address, version) with idle TTL,
// while bypassing the pool for direct remote RAS connections.
public sealed class PooledRasSessionFactory : IOneCRasSessionFactory, IAsyncDisposable, IDisposable
{
    public static readonly TimeSpan DefaultIdleTtl = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan DefaultCleanupInterval = TimeSpan.FromSeconds(30);

    private readonly IOneCRasSessionFactory inner;
    private TimeSpan idleTtl;
    private readonly TimeProvider timeProvider;
    private readonly object sync = new();
    private readonly Dictionary<string, PooledEntry> activeEntries = new(StringComparer.Ordinal);
    private readonly HashSet<PooledEntry> liveEntries = [];
    private readonly Dictionary<string, TaskCompletionSource<PooledEntry>> pendingStarts = new(StringComparer.Ordinal);
    private readonly ITimer? cleanupTimer;
    private bool disposed;

    public PooledRasSessionFactory(
        IOneCRasSessionFactory inner,
        TimeSpan? idleTtl = null,
        TimeProvider? timeProvider = null,
        TimeSpan? cleanupInterval = null)
    {
        this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
        var resolvedTtl = idleTtl ?? DefaultIdleTtl;
        if (resolvedTtl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleTtl), "Время жизни пула RAS должно быть положительным.");
        this.idleTtl = resolvedTtl;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        var interval = cleanupInterval ?? DefaultCleanupInterval;
        if (interval > TimeSpan.Zero && interval != Timeout.InfiniteTimeSpan)
            cleanupTimer = this.timeProvider.CreateTimer(OnCleanupTick, this, interval, interval);
    }

    public int ActivePoolCount
    {
        get { lock (sync) return activeEntries.Count; }
    }

    public TimeSpan IdleTtl
    {
        get { lock (sync) return idleTtl; }
    }

    public void UpdateIdleTtl(TimeSpan newIdleTtl)
    {
        if (newIdleTtl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(newIdleTtl), "Время жизни пула RAS должно быть положительным.");

        var changed = false;
        lock (sync)
        {
            if (disposed || idleTtl == newIdleTtl) return;
            idleTtl = newIdleTtl;
            changed = true;
        }

        if (changed)
            OnCleanupTick(this);
    }

    public async Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        lock (sync) ObjectDisposedException.ThrowIf(disposed, this);

        if (profile.RasMode == OneCRasConnectionMode.RemoteServer)
            return await inner.OpenAsync(profile, cancellationToken);

        var key = BuildKey(profile);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TaskCompletionSource<PooledEntry>? starterTcs = null;
            Task<PooledEntry>? waiterTask = null;
            PooledEntry? staleToDispose = null;

            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (activeEntries.TryGetValue(key, out var existing))
                {
                    if (IsReusableLocked(existing))
                    {
                        existing.ActiveLeases++;
                        existing.LastUsedUtc = timeProvider.GetUtcNow();
                        return new PooledLease(this, existing);
                    }

                    activeEntries.Remove(key);
                    existing.Removed = true;
                    if (existing.ActiveLeases == 0)
                    {
                        liveEntries.Remove(existing);
                        staleToDispose = existing;
                    }
                }

                if (pendingStarts.TryGetValue(key, out var pending))
                {
                    waiterTask = pending.Task;
                }
                else
                {
                    starterTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    pendingStarts[key] = starterTcs;
                }
            }

            if (staleToDispose is not null)
                await SafeDisposeAsync(staleToDispose);

            if (starterTcs is not null)
            {
                IOneCRasSession session;
                try
                {
                    session = await inner.OpenAsync(profile, cancellationToken);
                }
                catch (Exception ex)
                {
                    lock (sync) pendingStarts.Remove(key);
                    starterTcs.TrySetException(ex);
                    _ = starterTcs.Task.Exception;
                    throw;
                }

                var entry = new PooledEntry(key, session, timeProvider.GetUtcNow());
                var disposeImmediately = false;
                lock (sync)
                {
                    pendingStarts.Remove(key);
                    if (disposed)
                    {
                        entry.Removed = true;
                        disposeImmediately = true;
                    }
                    else
                    {
                        entry.ActiveLeases = 1;
                        activeEntries[key] = entry;
                        liveEntries.Add(entry);
                    }
                }

                if (disposeImmediately)
                {
                    starterTcs.TrySetException(new ObjectDisposedException(nameof(PooledRasSessionFactory)));
                    _ = starterTcs.Task.Exception;
                    await SafeDisposeAsync(entry);
                    throw new ObjectDisposedException(nameof(PooledRasSessionFactory));
                }

                starterTcs.TrySetResult(entry);
                return new PooledLease(this, entry);
            }

            PooledEntry awaited;
            try
            {
                awaited = await waiterTask!.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The starter was canceled while we were waiting; retry as the new starter.
                continue;
            }

            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (!awaited.Removed && IsReusableLocked(awaited))
                {
                    awaited.ActiveLeases++;
                    awaited.LastUsedUtc = timeProvider.GetUtcNow();
                    return new PooledLease(this, awaited);
                }
            }
        }
    }

    public void Invalidate(OneCServerConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.RasMode != OneCRasConnectionMode.LocalManaged) return;
        var key = BuildKey(profile);
        PooledEntry? toDispose = null;
        lock (sync)
        {
            if (activeEntries.Remove(key, out var existing))
            {
                existing.Removed = true;
                if (existing.ActiveLeases == 0)
                {
                    liveEntries.Remove(existing);
                    toDispose = existing;
                }
            }
        }

        if (toDispose is not null)
            SafeDisposeSync(toDispose);
    }

    public async Task EvictExpiredAsync()
    {
        List<PooledEntry>? expired = null;
        lock (sync)
        {
            if (activeEntries.Count == 0) return;
            foreach (var pair in activeEntries.ToArray())
            {
                var entry = pair.Value;
                if (entry.ActiveLeases == 0 && !IsReusableLocked(entry))
                {
                    activeEntries.Remove(pair.Key);
                    liveEntries.Remove(entry);
                    entry.Removed = true;
                    (expired ??= []).Add(entry);
                }
            }
        }

        if (expired is null) return;
        foreach (var entry in expired)
            await SafeDisposeAsync(entry);
    }

    public void Dispose()
    {
        List<PooledEntry> toDispose;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            toDispose = liveEntries.ToList();
            foreach (var entry in toDispose) entry.Removed = true;
            activeEntries.Clear();
            liveEntries.Clear();
        }

        cleanupTimer?.Dispose();
        foreach (var entry in toDispose)
            SafeDisposeSync(entry);
    }

    public async ValueTask DisposeAsync()
    {
        List<PooledEntry> toDispose;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            toDispose = liveEntries.ToList();
            foreach (var entry in toDispose) entry.Removed = true;
            activeEntries.Clear();
            liveEntries.Clear();
        }

        if (cleanupTimer is not null)
            await cleanupTimer.DisposeAsync();
        foreach (var entry in toDispose)
            await SafeDisposeAsync(entry);
    }

    private ValueTask ReleaseAsync(PooledEntry entry)
    {
        PooledEntry? toDispose = null;
        lock (sync)
        {
            entry.ActiveLeases = Math.Max(0, entry.ActiveLeases - 1);
            entry.LastUsedUtc = timeProvider.GetUtcNow();
            if (entry.IsFaulted || !IsSessionAlive(entry.Session) || disposed || entry.Removed)
            {
                if (activeEntries.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
                    activeEntries.Remove(entry.Key);
                entry.Removed = true;
                if (entry.ActiveLeases == 0)
                {
                    liveEntries.Remove(entry);
                    toDispose = entry;
                }
            }
        }

        return toDispose is null ? ValueTask.CompletedTask : SafeDisposeAsync(toDispose);
    }

    private bool IsReusableLocked(PooledEntry entry)
        => !entry.IsFaulted && IsSessionAlive(entry.Session)
            && (entry.ActiveLeases > 0 || timeProvider.GetUtcNow() - entry.LastUsedUtc < idleTtl);

    private static bool IsSessionAlive(IOneCRasSession session)
        => session is not IOneCRasSessionHealth health || health.IsAlive;

    private static string BuildKey(OneCServerConnectionProfile profile)
    {
        string normalizedDir;
        try { normalizedDir = Path.GetFullPath(profile.PlatformDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception) { normalizedDir = profile.PlatformDirectory.Trim(); }
        return $"{normalizedDir.ToUpperInvariant()}|{profile.AgentAddress.ToUpperInvariant()}|{profile.PlatformVersion}";
    }

    private static void OnCleanupTick(object? state)
    {
        if (state is not PooledRasSessionFactory factory) return;
        _ = factory.EvictExpiredAsync().ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async ValueTask SafeDisposeAsync(PooledEntry entry)
    {
        if (Interlocked.Exchange(ref entry.Disposed, 1) != 0) return;
        try { await entry.Session.DisposeAsync(); }
        catch (Exception) { }
    }

    private static void SafeDisposeSync(PooledEntry entry)
    {
        if (Interlocked.Exchange(ref entry.Disposed, 1) != 0) return;
        try
        {
            if (entry.Session is IDisposable disposable)
                disposable.Dispose();
            else
                entry.Session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception) { }
    }

    private sealed class PooledEntry(string key, IOneCRasSession session, DateTimeOffset createdUtc)
    {
        public string Key { get; } = key;
        public IOneCRasSession Session { get; } = session;
        public DateTimeOffset LastUsedUtc { get; set; } = createdUtc;
        public int ActiveLeases { get; set; }
        public volatile bool IsFaulted;
        public bool Removed { get; set; }
        public int Disposed;
    }

    private sealed class PooledLease(PooledRasSessionFactory owner, PooledEntry entry) : IOneCRasSession
    {
        private int released;

        public async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref released) != 0, this);
            try
            {
                return await entry.Session.RunAsync(arguments, cancellationToken);
            }
            catch (RacCommandFailedException ex) when (ex.IsTransportFailure)
            {
                entry.IsFaulted = true;
                throw;
            }
            catch (TimeoutException)
            {
                entry.IsFaulted = true;
                throw;
            }
            catch (Exception) when (!IsSessionAlive(entry.Session))
            {
                entry.IsFaulted = true;
                throw;
            }
        }

        public ValueTask DisposeAsync()
            => Interlocked.Exchange(ref released, 1) == 0 ? owner.ReleaseAsync(entry) : ValueTask.CompletedTask;
    }
}
