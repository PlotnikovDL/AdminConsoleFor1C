using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

[SupportedOSPlatform("windows")]
public sealed class DpapiOneCCredentialStoreTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "AdminConsoleFor1C-CredTests-" + Guid.NewGuid().ToString("N"));
    private string StorePath => Path.Combine(tempDir, "credentials.dat");

    [Fact]
    public void SaveGetAndDeleteRoundTripsWithoutPlaintextOnDisk()
    {
        var id = Guid.NewGuid();
        const string clusterSecret = "Sup3r-Secret-Cluster!@#";
        const string ibSecret = "Infobase-Secret-Пароль-123";

        var store = new DpapiOneCCredentialStore(StorePath);
        Assert.False(store.HasSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.Null(store.GetSecret(id, OneCCredentialKind.ClusterAdmin));

        store.SaveSecret(id, OneCCredentialKind.ClusterAdmin, clusterSecret);
        store.SaveSecret(id, OneCCredentialKind.InfobaseAdmin, ibSecret);

        Assert.True(File.Exists(StorePath));
        var raw = File.ReadAllText(StorePath);
        Assert.DoesNotContain(clusterSecret, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(ibSecret, raw, StringComparison.Ordinal);

        // Read back from a fresh store instance (no in-memory cache).
        var reloaded = new DpapiOneCCredentialStore(StorePath);
        Assert.True(reloaded.HasSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.Equal(clusterSecret, reloaded.GetSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.Equal(ibSecret, reloaded.GetSecret(id, OneCCredentialKind.InfobaseAdmin));

        reloaded.DeleteSecret(id, OneCCredentialKind.ClusterAdmin);
        Assert.False(reloaded.HasSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.Null(reloaded.GetSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.Equal(ibSecret, reloaded.GetSecret(id, OneCCredentialKind.InfobaseAdmin));

        reloaded.DeleteAllForConnection(id);
        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public void EmptySecretDeletesExistingEntry()
    {
        var id = Guid.NewGuid();
        var store = new DpapiOneCCredentialStore(StorePath);
        store.SaveSecret(id, OneCCredentialKind.ClusterAdmin, "secret");
        store.SaveSecret(id, OneCCredentialKind.ClusterAdmin, string.Empty);
        Assert.False(store.HasSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public void CorruptFileOrCiphertextReportsWarningAndReturnsNull()
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(StorePath, "not-valid-json");
        var warnings = new List<string>();
        var store = new DpapiOneCCredentialStore(StorePath, warnings.Add);
        var id = Guid.NewGuid();
        Assert.Null(store.GetSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.NotEmpty(warnings);

        warnings.Clear();
        File.WriteAllText(StorePath, $"{{\"{id:D}:ClusterAdmin\":\"not-base64!!!\"}}");
        var store2 = new DpapiOneCCredentialStore(StorePath, warnings.Add);
        Assert.Null(store2.GetSecret(id, OneCCredentialKind.ClusterAdmin));
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void FailedPersistDoesNotCorruptInMemoryCacheOrWipeLockedFile()
    {
        var existingId = Guid.NewGuid();
        var newId = Guid.NewGuid();
        var seed = new DpapiOneCCredentialStore(StorePath);
        seed.SaveSecret(existingId, OneCCredentialKind.ClusterAdmin, "keep-me");

        // Transient read/write lock must not cache an empty map or allow SaveSecret to wipe existing secrets.
        var warnings = new List<string>();
        var lockedStore = new DpapiOneCCredentialStore(StorePath, warnings.Add);
        using (new FileStream(StorePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(lockedStore.GetSecret(existingId, OneCCredentialKind.ClusterAdmin));
            Assert.NotEmpty(warnings);
            Assert.ThrowsAny<IOException>(() => lockedStore.SaveSecret(newId, OneCCredentialKind.ClusterAdmin, "blocked"));
        }

        Assert.Equal("keep-me", lockedStore.GetSecret(existingId, OneCCredentialKind.ClusterAdmin));
        Assert.False(lockedStore.HasSecret(newId, OneCCredentialKind.ClusterAdmin));

        // When target path cannot be replaced (e.g. a directory), cache stays consistent with disk.
        var blockedPath = Path.Combine(tempDir, "as-dir");
        Directory.CreateDirectory(blockedPath);
        var failingStore = new DpapiOneCCredentialStore(blockedPath);
        Assert.ThrowsAny<Exception>(() => failingStore.SaveSecret(newId, OneCCredentialKind.ClusterAdmin, "nope"));
        Assert.False(failingStore.HasSecret(newId, OneCCredentialKind.ClusterAdmin));
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }
}
