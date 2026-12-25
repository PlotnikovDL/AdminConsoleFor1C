using System.ComponentModel;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCServerCredentialsInput(
    string? ClusterPassword,
    bool RememberClusterPassword,
    string? InfobasePassword = null,
    bool RememberInfobasePassword = false);

// Single owner of saved profiles, discovered local services, and runtime/persisted credentials.
public sealed class ServerConnectionRegistry : INotifyPropertyChanged, IDisposable
{
    private readonly IOneCServerConnectionStore store;
    private readonly LocalServerConnectionCatalog localServers;
    private readonly IOneCCredentialStore credentialStore;
    private readonly OneCClusterSnapshotCache? snapshotCache;
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private readonly Dictionary<(Guid ConnectionId, OneCCredentialKind Kind), string> sessionSecrets = [];
    private readonly object secretSync = new();
    private List<ServerConnectionEntry> entries = [];
    private Task? loadTask;
    private bool isLoaded;
    private bool isBusy;
    private string? discoveryError;
    private string? loadError;
    private int disposed;

    public ServerConnectionRegistry(
        IOneCServerConnectionStore store,
        LocalServerConnectionCatalog localServers,
        IOneCCredentialStore? credentialStore = null,
        OneCClusterSnapshotCache? snapshotCache = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.localServers = localServers ?? throw new ArgumentNullException(nameof(localServers));
        this.credentialStore = credentialStore ?? NullOneCCredentialStore.Instance;
        this.snapshotCache = snapshotCache;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? ConnectionsChanged;
    public event EventHandler<OneCServerConnectionProfile>? ConnectionInvalidated;

    public IReadOnlyList<ServerConnectionEntry> Entries => entries;
    public Guid? LastSavedConnectionId { get; private set; }

    public bool IsLoaded
    {
        get => isLoaded;
        private set
        {
            if (isLoaded == value) return;
            isLoaded = value;
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(CanEdit));
        }
    }

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (isBusy == value) return;
            isBusy = value;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanEdit));
        }
    }

    public bool CanEdit => IsLoaded && !IsBusy;

    public string? DiscoveryError
    {
        get => discoveryError;
        private set
        {
            if (string.Equals(discoveryError, value, StringComparison.Ordinal)) return;
            discoveryError = value;
            OnPropertyChanged(nameof(DiscoveryError));
            OnPropertyChanged(nameof(HasDiscoveryError));
        }
    }

    public bool HasDiscoveryError => !string.IsNullOrWhiteSpace(DiscoveryError);

    public string? LoadError
    {
        get => loadError;
        private set
        {
            if (string.Equals(loadError, value, StringComparison.Ordinal)) return;
            loadError = value;
            OnPropertyChanged(nameof(LoadError));
        }
    }

    public string? GetPassword(Guid connectionId, OneCCredentialKind kind = OneCCredentialKind.ClusterAdmin)
    {
        lock (secretSync)
        {
            if (sessionSecrets.TryGetValue((connectionId, kind), out var cached))
                return cached;
        }

        var persisted = credentialStore.GetSecret(connectionId, kind);
        if (persisted is not null)
        {
            lock (secretSync)
            {
                sessionSecrets.TryAdd((connectionId, kind), persisted);
                return sessionSecrets[(connectionId, kind)];
            }
        }

        return null;
    }

    public bool HasPersistedPassword(Guid connectionId, OneCCredentialKind kind)
        => credentialStore.HasSecret(connectionId, kind);

    public async Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        await operationGate.WaitAsync(cancellationToken);
        operationGate.Release();
    }

    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (isLoaded) return Task.CompletedTask;
        if (loadTask is { IsCompleted: false }) return loadTask;
        return loadTask = RunOperationAsync(async () =>
        {
            if (isLoaded) return;
            try
            {
                var profiles = await store.LoadAsync(cancellationToken);
                entries = profiles.Select(p => new ServerConnectionEntry(p, false, null)).ToList();
                await RefreshLocalConnectionsCoreAsync(cancellationToken);
                LoadError = null;
                IsLoaded = true;
                ConnectionsChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                IsLoaded = false;
                LoadError = "Не удалось загрузить подключения: " + ex.Message;
            }
        }, cancellationToken);
    }

    public Task RefreshLocalConnectionsAsync(CancellationToken cancellationToken = default)
        => !IsLoaded ? LoadAsync(cancellationToken) : RunOperationAsync(async () =>
        {
            await RefreshLocalConnectionsCoreAsync(cancellationToken);
            ConnectionsChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);

    public Task SaveConnectionAsync(OneCServerConnectionProfile profile, OneCServerCredentialsInput credentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(credentials);
        profile.Validate();
        if (!CanEdit) throw new InvalidOperationException("Дождитесь завершения текущей операции.");

        return RunOperationAsync(async () =>
        {
            var previous = entries.FirstOrDefault(e => e.Profile.Id == profile.Id);
            var savedProfiles = entries
                .Where(e => !e.IsDiscovered)
                .Select(e => e.Profile)
                .Where(p => p.Id != profile.Id)
                .Append(profile)
                .ToArray();
            await store.SaveAsync(savedProfiles, cancellationToken);

            entries = entries
                .Where(e => e.Profile.Id != profile.Id)
                .Append(new ServerConnectionEntry(profile, false, previous?.LocalService))
                .ToList();

            Exception? credentialError = null;
            try
            {
                ApplyCredential(profile.Id, OneCCredentialKind.ClusterAdmin, credentials.ClusterPassword, credentials.RememberClusterPassword);
                ApplyCredential(profile.Id, OneCCredentialKind.InfobaseAdmin, credentials.InfobasePassword, credentials.RememberInfobasePassword);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                credentialError = ex;
            }
            finally
            {
                snapshotCache?.Invalidate(profile.Id);
                if (previous is not null)
                    NotifyInvalidated(previous.Profile);
                NotifyInvalidated(profile);
            }

            await RefreshLocalConnectionsCoreAsync(cancellationToken);
            LastSavedConnectionId = profile.Id;
            ConnectionsChanged?.Invoke(this, EventArgs.Empty);
            if (credentialError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(credentialError).Throw();
        }, cancellationToken);
    }

    public Task RemoveConnectionAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        if (!CanEdit) return Task.CompletedTask;
        return RunOperationAsync(async () =>
        {
            var existing = entries.FirstOrDefault(e => e.Profile.Id == connectionId);
            if (existing is null || existing.IsDiscovered) return;

            var remaining = entries
                .Where(e => !e.IsDiscovered && e.Profile.Id != connectionId)
                .Select(e => e.Profile)
                .ToArray();
            await store.SaveAsync(remaining, cancellationToken);

            entries = entries.Where(e => e.Profile.Id != connectionId).ToList();
            lock (secretSync)
            {
                sessionSecrets.Remove((connectionId, OneCCredentialKind.ClusterAdmin));
                sessionSecrets.Remove((connectionId, OneCCredentialKind.InfobaseAdmin));
            }
            Exception? credentialError = null;
            try
            {
                credentialStore.DeleteAllForConnection(connectionId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                credentialError = ex;
            }
            finally
            {
                snapshotCache?.Invalidate(connectionId);
                NotifyInvalidated(existing.Profile);
            }

            await RefreshLocalConnectionsCoreAsync(cancellationToken);
            ConnectionsChanged?.Invoke(this, EventArgs.Empty);
            if (credentialError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(credentialError).Throw();
        }, cancellationToken);
    }

    private void ApplyCredential(Guid connectionId, OneCCredentialKind kind, string? password, bool remember)
    {
        var value = password ?? string.Empty;
        lock (secretSync)
        {
            sessionSecrets[(connectionId, kind)] = value;
        }

        if (remember && value.Length > 0)
            credentialStore.SaveSecret(connectionId, kind, value);
        else
            credentialStore.DeleteSecret(connectionId, kind);
    }

    private async Task RefreshLocalConnectionsCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            var saved = entries.Where(e => !e.IsDiscovered).Select(e => e.Profile).ToArray();
            var merged = await localServers.ReadAsync(saved, cancellationToken);
            entries = merged.ToList();
            DiscoveryError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            DiscoveryError = "Не удалось обновить локальные службы: " + ex.Message;
        }
    }

    private async Task RunOperationAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        try { await operationGate.WaitAsync(cancellationToken); }
        catch (ObjectDisposedException ex)
        {
            System.Diagnostics.Trace.TraceInformation($"ServerConnectionRegistry disposed before operation start: {ex.Message}");
            return;
        }
        IsBusy = true;
        try { await operation(); }
        finally
        {
            IsBusy = false;
            try { operationGate.Release(); }
            catch (ObjectDisposedException ex)
            {
                System.Diagnostics.Trace.TraceInformation($"ServerConnectionRegistry disposed during operation: {ex.Message}");
            }
        }
    }

    private void NotifyInvalidated(OneCServerConnectionProfile profile)
    {
        try { ConnectionInvalidated?.Invoke(this, profile); }
        catch (Exception) { }
    }

    private void OnPropertyChanged(string propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        operationGate.Dispose();
    }
}
