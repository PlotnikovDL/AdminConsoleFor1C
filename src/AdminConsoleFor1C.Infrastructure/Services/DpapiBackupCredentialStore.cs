using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class DpapiBackupCredentialStore(string filePath, Action<string>? onWarning = null) : IBackupCredentialStore
{
    private const string EntropyPrefix = "AdminConsoleFor1C.BackupCredential.v1:";
    private readonly Lock sync = new();
    private Dictionary<string, string>? cache;

    public bool HasPassword(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (sync)
        {
            return LoadMapLocked().TryGetValue(key, out var encoded) && !string.IsNullOrEmpty(encoded);
        }
    }

    public string? GetPassword(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        string? encoded;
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
            NotifyWarning($"Не удалось расшифровать сохранённый пароль СУБД: {ex.Message}");
            return null;
        }
    }

    public void SavePassword(string key, string password)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Ключ учётных данных СУБД не может быть пустым.", nameof(key));
        ArgumentNullException.ThrowIfNull(password);
        if (password.Length == 0)
        {
            DeletePassword(key);
            return;
        }

        var plainBytes = Encoding.UTF8.GetBytes(password);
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

    public void DeletePassword(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (sync)
        {
            var map = LoadMapLocked(throwOnIoError: true);
            if (!map.ContainsKey(key)) return;
            var next = new Dictionary<string, string>(map, StringComparer.Ordinal);
            next.Remove(key);
            PersistMapLocked(next);
            cache = next;
        }
    }

    private Dictionary<string, string> LoadMapLocked(bool throwOnIoError = false)
    {
        if (cache is not null) return cache;
        if (!File.Exists(filePath))
        {
            cache = new Dictionary<string, string>(StringComparer.Ordinal);
            return cache;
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
            NotifyWarning($"Не удалось прочитать хранилище паролей СУБД: {ex.Message}");
            cache = new Dictionary<string, string>(StringComparer.Ordinal);
            return cache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось прочитать хранилище паролей СУБД: {ex.Message}");
            if (throwOnIoError) throw;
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

    private static byte[] Entropy(string key) => Encoding.UTF8.GetBytes(EntropyPrefix + key);

    private void NotifyWarning(string msg)
    {
        try { onWarning?.Invoke(msg); }
        catch (Exception) { }
    }
}
