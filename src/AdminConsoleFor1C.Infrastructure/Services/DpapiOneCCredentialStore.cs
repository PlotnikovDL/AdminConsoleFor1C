using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

// Stores optional connection secrets encrypted with Windows DPAPI (CurrentUser) separately from server-connections.json.
[SupportedOSPlatform("windows")]
public sealed class DpapiOneCCredentialStore(string filePath, Action<string>? onWarning = null) : IOneCCredentialStore
{
    private const string EntropyPrefix = "AdminConsoleFor1C.Credential.v1:";
    private readonly object sync = new();
    private Dictionary<string, string>? cache;

    public bool HasSecret(Guid connectionId, OneCCredentialKind kind)
    {
        if (connectionId == Guid.Empty) return false;
        lock (sync)
        {
            var map = LoadMapLocked();
            return map.TryGetValue(Key(connectionId, kind), out var encoded) && !string.IsNullOrEmpty(encoded);
        }
    }

    public string? GetSecret(Guid connectionId, OneCCredentialKind kind)
    {
        if (connectionId == Guid.Empty) return null;
        string? encoded;
        var key = Key(connectionId, kind);
        lock (sync)
        {
            if (!LoadMapLocked().TryGetValue(key, out encoded) || string.IsNullOrEmpty(encoded))
                return null;
        }

        try
        {
            var protectedBytes = Convert.FromBase64String(encoded);
            var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy(key), DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plainBytes); }
            finally { CryptographicOperations.ZeroMemory(plainBytes); }
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            NotifyWarning($"Не удалось расшифровать сохранённый секрет для {key}: {ex.Message}");
            return null;
        }
    }

    public void SaveSecret(Guid connectionId, OneCCredentialKind kind, string secret)
    {
        if (connectionId == Guid.Empty)
            throw new ArgumentException("Некорректный идентификатор подключения.", nameof(connectionId));
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length == 0)
        {
            DeleteSecret(connectionId, kind);
            return;
        }

        var key = Key(connectionId, kind);
        var plainBytes = Encoding.UTF8.GetBytes(secret);
        byte[] protectedBytes;
        try
        {
            protectedBytes = ProtectedData.Protect(plainBytes, Entropy(key), DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }

        lock (sync)
        {
            var next = new Dictionary<string, string>(LoadMapLocked(throwOnIoError: true), StringComparer.Ordinal)
            {
                [key] = Convert.ToBase64String(protectedBytes)
            };
            PersistMapLocked(next);
            cache = next;
        }
    }

    public void DeleteSecret(Guid connectionId, OneCCredentialKind kind)
    {
        if (connectionId == Guid.Empty) return;
        lock (sync)
        {
            var map = LoadMapLocked(throwOnIoError: true);
            if (!map.ContainsKey(Key(connectionId, kind))) return;
            var next = new Dictionary<string, string>(map, StringComparer.Ordinal);
            next.Remove(Key(connectionId, kind));
            PersistMapLocked(next);
            cache = next;
        }
    }

    public void DeleteAllForConnection(Guid connectionId)
    {
        if (connectionId == Guid.Empty) return;
        lock (sync)
        {
            var map = LoadMapLocked(throwOnIoError: true);
            var next = new Dictionary<string, string>(map, StringComparer.Ordinal);
            var removed = next.Remove(Key(connectionId, OneCCredentialKind.ClusterAdmin));
            removed |= next.Remove(Key(connectionId, OneCCredentialKind.InfobaseAdmin));
            if (!removed) return;
            PersistMapLocked(next);
            cache = next;
        }
    }

    private Dictionary<string, string> LoadMapLocked(bool throwOnIoError = false)
    {
        if (cache is not null) return cache;
        if (!File.Exists(filePath))
        {
            var empty = new Dictionary<string, string>(StringComparer.Ordinal);
            cache = empty;
            return empty;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            cache = parsed is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(parsed, StringComparer.Ordinal);
            return cache;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            NotifyWarning($"Не удалось прочитать хранилище секретов: {ex.Message}");
            cache = new Dictionary<string, string>(StringComparer.Ordinal);
            return cache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось прочитать хранилище секретов: {ex.Message}");
            if (throwOnIoError) throw;
            // Do not cache an empty map on transient I/O errors so a later write cannot wipe existing secrets.
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static readonly JsonSerializerOptions WriteIndentedOptions = new() { WriteIndented = true };

    private void PersistMapLocked(Dictionary<string, string> map)
    {
        if (map.Count == 0)
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            return;
        }

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(map, WriteIndentedOptions);
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (Exception) { }
        }
    }

    private static string Key(Guid connectionId, OneCCredentialKind kind) => $"{connectionId:D}:{kind}";
    private static byte[] Entropy(string key) => Encoding.UTF8.GetBytes(EntropyPrefix + key);

    private void NotifyWarning(string message)
    {
        try { onWarning?.Invoke(message); }
        catch (Exception) { }
    }
}
