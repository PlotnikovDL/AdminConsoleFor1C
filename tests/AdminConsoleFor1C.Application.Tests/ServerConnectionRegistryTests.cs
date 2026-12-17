using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class ServerConnectionRegistryTests
{
    private static OneCServerConnectionProfile Profile(string host = "srv.test") => new()
    {
        Name = host, Host = host, PlatformVersion = "8.3.27.2170", PlatformDirectory = @"C:\1C\bin",
        ClusterUser = "cadmin", InfobaseUser = "ibadmin"
    };

    [Fact]
    public async Task SaveHandlesSessionOnlyAndPersistedCredentialsAndDeletesOnUncheckOrRemove()
    {
        var store = new InMemoryStore();
        var creds = new InMemoryCredentials();
        var cache = new OneCClusterSnapshotCache();
        var registry = new ServerConnectionRegistry(store, new(new EmptyInventory(), "PC"), creds, cache);
        var invalidated = new List<Guid>();
        registry.ConnectionInvalidated += (_, p) => invalidated.Add(p.Id);
        await registry.LoadAsync();

        var profile = Profile();
        // Save session-only cluster password, persisted infobase password.
        await registry.SaveConnectionAsync(profile, new OneCServerCredentialsInput("cluster-session", false, "ib-persisted", true));

        Assert.Equal("cluster-session", registry.GetPassword(profile.Id, OneCCredentialKind.ClusterAdmin));
        Assert.False(creds.HasSecret(profile.Id, OneCCredentialKind.ClusterAdmin));
        Assert.Equal("ib-persisted", registry.GetPassword(profile.Id, OneCCredentialKind.InfobaseAdmin));
        Assert.True(creds.HasSecret(profile.Id, OneCCredentialKind.InfobaseAdmin));

        // Fresh registry sees only persisted password.
        var fresh = new ServerConnectionRegistry(store, new(new EmptyInventory(), "PC"), creds, cache);
        await fresh.LoadAsync();
        Assert.Null(fresh.GetPassword(profile.Id, OneCCredentialKind.ClusterAdmin));
        Assert.Equal("ib-persisted", fresh.GetPassword(profile.Id, OneCCredentialKind.InfobaseAdmin));

        // Unchecking remember deletes persisted secret while keeping session secret.
        await registry.SaveConnectionAsync(profile, new OneCServerCredentialsInput("cluster-saved", true, "ib-session-only", false));
        Assert.True(creds.HasSecret(profile.Id, OneCCredentialKind.ClusterAdmin));
        Assert.False(creds.HasSecret(profile.Id, OneCCredentialKind.InfobaseAdmin));
        Assert.Equal("ib-session-only", registry.GetPassword(profile.Id, OneCCredentialKind.InfobaseAdmin));

        // Populate cache and verify removal invalidates cache, removes all secrets, and raises event.
        cache.Set(profile, [], DateTimeOffset.UtcNow, includesSessions: true);
        await registry.RemoveConnectionAsync(profile.Id);
        Assert.Empty(registry.Entries);
        Assert.False(creds.HasSecret(profile.Id, OneCCredentialKind.ClusterAdmin));
        Assert.False(creds.HasSecret(profile.Id, OneCCredentialKind.InfobaseAdmin));
        Assert.Null(registry.GetPassword(profile.Id, OneCCredentialKind.ClusterAdmin));
        Assert.False(cache.TryGet(profile, requireSessions: false, out _));
        Assert.Contains(profile.Id, invalidated);
    }

    [Fact]
    public async Task SaveAndRemoveStillInvalidateAndNotifyWhenCredentialStoreThrows()
    {
        var store = new InMemoryStore();
        var creds = new ThrowingCredentials();
        var cache = new OneCClusterSnapshotCache();
        var registry = new ServerConnectionRegistry(store, new(new EmptyInventory(), "PC"), creds, cache);
        var changedCount = 0;
        var invalidated = new List<Guid>();
        registry.ConnectionsChanged += (_, _) => changedCount++;
        registry.ConnectionInvalidated += (_, p) => invalidated.Add(p.Id);
        await registry.LoadAsync();

        var profile = Profile();
        cache.Set(profile, [], DateTimeOffset.UtcNow, includesSessions: true);
        await Assert.ThrowsAsync<IOException>(() =>
            registry.SaveConnectionAsync(profile, new OneCServerCredentialsInput("secret", true)));

        Assert.Single(registry.Entries);
        Assert.False(cache.TryGet(profile, requireSessions: false, out _));
        Assert.Contains(profile.Id, invalidated);
        Assert.True(changedCount >= 2);

        invalidated.Clear();
        cache.Set(profile, [], DateTimeOffset.UtcNow, includesSessions: true);
        await Assert.ThrowsAsync<IOException>(() => registry.RemoveConnectionAsync(profile.Id));

        Assert.Empty(registry.Entries);
        Assert.False(cache.TryGet(profile, requireSessions: false, out _));
        Assert.Contains(profile.Id, invalidated);
    }

    private sealed class ThrowingCredentials : IOneCCredentialStore
    {
        public bool HasSecret(Guid id, OneCCredentialKind kind) => false;
        public string? GetSecret(Guid id, OneCCredentialKind kind) => null;
        public void SaveSecret(Guid id, OneCCredentialKind kind, string secret) => throw new IOException("disk full");
        public void DeleteSecret(Guid id, OneCCredentialKind kind) => throw new IOException("disk full");
        public void DeleteAllForConnection(Guid id) => throw new IOException("disk full");
    }

    private sealed class InMemoryStore : IOneCServerConnectionStore
    {
        private IReadOnlyList<OneCServerConnectionProfile> items = [];
        public Task<IReadOnlyList<OneCServerConnectionProfile>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(items);
        public Task SaveAsync(IReadOnlyList<OneCServerConnectionProfile> profiles, CancellationToken cancellationToken = default) { items = profiles.ToArray(); return Task.CompletedTask; }
    }

    private sealed class EmptyInventory : IOneCServiceInventory
    {
        public Task<IReadOnlyList<OneCServiceInfo>> GetServicesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<OneCServiceInfo>>([]);
    }

    private sealed class InMemoryCredentials : IOneCCredentialStore
    {
        private readonly Dictionary<(Guid, OneCCredentialKind), string> map = [];
        public bool HasSecret(Guid id, OneCCredentialKind kind) => map.ContainsKey((id, kind));
        public string? GetSecret(Guid id, OneCCredentialKind kind) => map.GetValueOrDefault((id, kind));
        public void SaveSecret(Guid id, OneCCredentialKind kind, string secret) => map[(id, kind)] = secret;
        public void DeleteSecret(Guid id, OneCCredentialKind kind) => map.Remove((id, kind));
        public void DeleteAllForConnection(Guid id) { map.Remove((id, OneCCredentialKind.ClusterAdmin)); map.Remove((id, OneCCredentialKind.InfobaseAdmin)); }
    }
}
