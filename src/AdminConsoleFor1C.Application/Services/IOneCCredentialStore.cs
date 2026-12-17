namespace AdminConsoleFor1C.Application.Services;

public enum OneCCredentialKind
{
    ClusterAdmin = 0,
    InfobaseAdmin = 1
}

public interface IOneCCredentialStore
{
    bool HasSecret(Guid connectionId, OneCCredentialKind kind);
    string? GetSecret(Guid connectionId, OneCCredentialKind kind);
    void SaveSecret(Guid connectionId, OneCCredentialKind kind, string secret);
    void DeleteSecret(Guid connectionId, OneCCredentialKind kind);
    void DeleteAllForConnection(Guid connectionId);
}

public sealed class NullOneCCredentialStore : IOneCCredentialStore
{
    public static NullOneCCredentialStore Instance { get; } = new();
    public bool HasSecret(Guid connectionId, OneCCredentialKind kind) => false;
    public string? GetSecret(Guid connectionId, OneCCredentialKind kind) => null;
    public void SaveSecret(Guid connectionId, OneCCredentialKind kind, string secret) { }
    public void DeleteSecret(Guid connectionId, OneCCredentialKind kind) { }
    public void DeleteAllForConnection(Guid connectionId) { }
}
