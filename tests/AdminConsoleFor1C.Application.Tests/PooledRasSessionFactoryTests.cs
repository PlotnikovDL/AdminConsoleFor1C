using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class PooledRasSessionFactoryTests
{
    private static OneCServerConnectionProfile LocalProfile(string host = "localhost", int port = 1540, string version = "8.3.27.2170") => new()
    {
        Name = "Local", Host = host, AgentPort = port, PlatformVersion = version,
        PlatformDirectory = $@"C:\1C\{version}\bin", RasMode = OneCRasConnectionMode.LocalManaged
    };

    private static OneCServerConnectionProfile RemoteProfile(string host = "linux-1c.local", int rasPort = 1545) => new()
    {
        Name = "Remote", Host = host, RasPort = rasPort, PlatformVersion = "8.3.27.2170",
        PlatformDirectory = @"C:\1C\8.3.27.2170\bin", RasMode = OneCRasConnectionMode.RemoteServer
    };

    [Fact]
    public async Task ReusesLiveLocalSessionAndSeparatesDifferentKeys()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var inner = new FakeInnerFactory();
        await using var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), clock, Timeout.InfiniteTimeSpan);

        var p1 = LocalProfile(port: 1540);
        await using (var lease1 = await pool.OpenAsync(p1, CancellationToken.None))
            Assert.Equal("ok", await lease1.RunAsync(["agent", "version"], CancellationToken.None));

        Assert.Equal(1, inner.OpenCount);
        Assert.False(inner.Sessions[0].Disposed);
        Assert.Equal(1, pool.ActivePoolCount);

        clock.Advance(TimeSpan.FromMinutes(2));
        await using (var lease2 = await pool.OpenAsync(p1, CancellationToken.None))
            Assert.Equal("ok", await lease2.RunAsync(["cluster", "list"], CancellationToken.None));

        Assert.Equal(1, inner.OpenCount);

        var p2 = LocalProfile(port: 2540);
        await using (var lease3 = await pool.OpenAsync(p2, CancellationToken.None))
            await lease3.RunAsync(["agent", "version"], CancellationToken.None);

        Assert.Equal(2, inner.OpenCount);
        Assert.Equal(2, pool.ActivePoolCount);
    }

    [Fact]
    public async Task EvictsIdleSessionAfterTtlButNotWhileLeased()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var inner = new FakeInnerFactory();
        await using var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), clock, Timeout.InfiniteTimeSpan);

        var lease = await pool.OpenAsync(LocalProfile(), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(10));
        await pool.EvictExpiredAsync();
        Assert.False(inner.Sessions[0].Disposed);
        Assert.Equal(1, pool.ActivePoolCount);

        await lease.DisposeAsync();
        Assert.False(inner.Sessions[0].Disposed);

        clock.Advance(TimeSpan.FromMinutes(3));
        await pool.EvictExpiredAsync();
        Assert.True(inner.Sessions[0].Disposed);
        Assert.Equal(0, pool.ActivePoolCount);
    }

    [Fact]
    public async Task ReplacesDeadOrTransportFaultedSession()
    {
        var inner = new FakeInnerFactory();
        await using var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), TimeProvider.System, Timeout.InfiniteTimeSpan);

        await using (var lease = await pool.OpenAsync(LocalProfile(), CancellationToken.None))
        {
            inner.Sessions[0].NextError = new RacCommandFailedException(1, "lost", isTransportFailure: true);
            await Assert.ThrowsAsync<RacCommandFailedException>(() => lease.RunAsync(["cluster", "list"], CancellationToken.None));
        }

        Assert.True(inner.Sessions[0].Disposed);
        Assert.Equal(0, pool.ActivePoolCount);

        await using (var lease2 = await pool.OpenAsync(LocalProfile(), CancellationToken.None))
            await lease2.RunAsync(["agent", "version"], CancellationToken.None);

        Assert.Equal(2, inner.OpenCount);
        inner.Sessions[1].IsAlive = false;

        await using (var lease3 = await pool.OpenAsync(LocalProfile(), CancellationToken.None))
            await lease3.RunAsync(["agent", "version"], CancellationToken.None);

        Assert.Equal(3, inner.OpenCount);
        Assert.True(inner.Sessions[1].Disposed);
    }

    [Fact]
    public async Task CoalescesConcurrentStartupsForSameKey()
    {
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new FakeInnerFactory { StartDelay = startGate.Task };
        await using var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), TimeProvider.System, Timeout.InfiniteTimeSpan);

        var profile = LocalProfile();
        var tasks = Enumerable.Range(0, 5).Select(_ => pool.OpenAsync(profile, CancellationToken.None)).ToArray();
        startGate.SetResult();
        var leases = await Task.WhenAll(tasks);

        Assert.Equal(1, inner.OpenCount);
        foreach (var lease in leases) await lease.DisposeAsync();
    }

    [Fact]
    public async Task RemoteModeBypassesPoolCompletely()
    {
        var inner = new FakeInnerFactory();
        await using var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), TimeProvider.System, Timeout.InfiniteTimeSpan);

        var remote = RemoteProfile();
        await using (var lease = await pool.OpenAsync(remote, CancellationToken.None))
            await lease.RunAsync(["agent", "version"], CancellationToken.None);

        Assert.Equal(0, pool.ActivePoolCount);
        Assert.True(inner.Sessions[0].Disposed);
    }

    [Fact]
    public async Task DisposeClosesAllPooledSessionsAndRejectsFurtherOpens()
    {
        var inner = new FakeInnerFactory();
        var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), TimeProvider.System, Timeout.InfiniteTimeSpan);

        await using (await pool.OpenAsync(LocalProfile(port: 1540), CancellationToken.None)) { }
        await using (await pool.OpenAsync(LocalProfile(port: 2540), CancellationToken.None)) { }
        Assert.Equal(2, pool.ActivePoolCount);

        await pool.DisposeAsync();
        Assert.All(inner.Sessions, s => Assert.True(s.Disposed));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => pool.OpenAsync(LocalProfile(), CancellationToken.None));
    }

    [Fact]
    public async Task ReusesActivelyLeasedSessionBeyondIdleTtl()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var inner = new FakeInnerFactory();
        await using var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), clock, Timeout.InfiniteTimeSpan);
        var profile = LocalProfile();

        await using var lease1 = await pool.OpenAsync(profile, CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(10));

        await using var lease2 = await pool.OpenAsync(profile, CancellationToken.None);
        Assert.Equal(1, inner.OpenCount);
        Assert.Equal(1, pool.ActivePoolCount);
        Assert.False(inner.Sessions[0].Disposed);
    }

    [Fact]
    public async Task DisposeClosesDetachedActiveSessionAfterInvalidate()
    {
        var inner = new FakeInnerFactory();
        var pool = new PooledRasSessionFactory(inner, TimeSpan.FromMinutes(3), TimeProvider.System, Timeout.InfiniteTimeSpan);
        var profile = LocalProfile();

        var lease = await pool.OpenAsync(profile, CancellationToken.None);
        pool.Invalidate(profile);
        Assert.Equal(0, pool.ActivePoolCount);
        Assert.False(inner.Sessions[0].Disposed);

        await pool.DisposeAsync();
        Assert.True(inner.Sessions[0].Disposed);
        await lease.DisposeAsync();
    }

    private sealed class FakeInnerFactory : IOneCRasSessionFactory
    {
        private int openCount;
        public int OpenCount => Volatile.Read(ref openCount);
        public List<FakeSession> Sessions { get; } = [];
        public Task? StartDelay { get; set; }

        public async Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken)
        {
            if (StartDelay is not null) await StartDelay.WaitAsync(cancellationToken);
            Interlocked.Increment(ref openCount);
            var session = new FakeSession();
            lock (Sessions) Sessions.Add(session);
            return session;
        }
    }

    private sealed class FakeSession : IOneCRasSession, IOneCRasSessionHealth
    {
        public bool IsAlive { get; set; } = true;
        public bool Disposed { get; private set; }
        public Exception? NextError { get; set; }

        public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            if (NextError is { } error) { NextError = null; return Task.FromException<string>(error); }
            return Task.FromResult("ok");
        }

        public ValueTask DisposeAsync() { Disposed = true; IsAlive = false; return ValueTask.CompletedTask; }
    }

    private sealed class ManualTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset nowUtc = startUtc.ToUniversalTime();
        public void Advance(TimeSpan delta) => nowUtc += delta;
        public override DateTimeOffset GetUtcNow() => nowUtc;
    }
}
