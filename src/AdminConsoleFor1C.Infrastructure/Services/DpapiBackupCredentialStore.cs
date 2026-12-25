using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdminConsoleFor1C.Application.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class DpapiBackupCredentialStore : IBackupCredentialStore
{
    private const string EntropyPrefix = "AdminConsoleFor1C.BackupCredential.v1:";
    private static readonly TimeSpan MutexTimeout = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions WriteIndentedOptions = new() { WriteIndented = true };

    private readonly Lock sync = new();
    private readonly string filePath;
    private readonly string mutexName;
    private readonly Action<string>? onWarning;
    private Dictionary<string, string>? cache;
    private DateTime cachedLastWriteUtc;
    private long cachedFileLength = -1;

    public DpapiBackupCredentialStore(string filePath, Action<string>? onWarning = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Путь к хранилищу учётных данных СУБД не может быть пустым.", nameof(filePath));
        this.filePath = Path.GetFullPath(filePath);
        this.onWarning = onWarning;
        mutexName = JsonBackupHistoryStore.BuildMutexName("BackupCreds", this.filePath);
    }

    public bool HasPassword(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        return WithCrossProcessLock(() =>
            LoadMapLocked().TryGetValue(key, out var encoded) && !string.IsNullOrEmpty(encoded));
    }

    public string? GetPassword(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var encoded = WithCrossProcessLock(() =>
            LoadMapLocked().TryGetValue(key, out var value) ? value : null);
        if (string.IsNullOrEmpty(encoded))
            return null;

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

        WithCrossProcessLock(() =>
        {
            var next = new Dictionary<string, string>(LoadMapLocked(throwOnIoError: true), StringComparer.Ordinal)
            {
                [key] = Convert.ToBase64String(protectedBytes)
            };
            PersistMapLocked(next);
            cache = next;
            return 0;
        });
    }

    public void DeletePassword(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        WithCrossProcessLock(() =>
        {
            var map = LoadMapLocked(throwOnIoError: true);
            if (!map.ContainsKey(key)) return 0;
            var next = new Dictionary<string, string>(map, StringComparer.Ordinal);
            next.Remove(key);
            PersistMapLocked(next);
            cache = next;
            return 0;
        });
    }

    private T WithCrossProcessLock<T>(Func<T> action)
    {
        lock (sync)
        {
            using var mutex = new Mutex(initiallyOwned: false, mutexName);
            var acquired = false;
            try
            {
                try
                {
                    acquired = mutex.WaitOne(MutexTimeout);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                    NotifyWarning("Таймаут ожидания блокировки хранилища паролей СУБД.");

                return action();
            }
            finally
            {
                if (acquired)
                    mutex.ReleaseMutex();
            }
        }
    }

    private Dictionary<string, string> LoadMapLocked(bool throwOnIoError = false)
    {
        var fileInfo = new FileInfo(filePath);
        if (!fileInfo.Exists)
        {
            cache = new Dictionary<string, string>(StringComparer.Ordinal);
            cachedLastWriteUtc = default;
            cachedFileLength = -1;
            return cache;
        }

        if (cache is not null
            && fileInfo.LastWriteTimeUtc == cachedLastWriteUtc
            && fileInfo.Length == cachedFileLength)
        {
            return cache;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            cache = parsed is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(parsed, StringComparer.Ordinal);
            cachedLastWriteUtc = fileInfo.LastWriteTimeUtc;
            cachedFileLength = fileInfo.Length;
            return cache;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            NotifyWarning($"Не удалось прочитать хранилище паролей СУБД: {ex.Message}");
            cache = new Dictionary<string, string>(StringComparer.Ordinal);
            cachedLastWriteUtc = default;
            cachedFileLength = -1;
            return cache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось прочитать хранилище паролей СУБД: {ex.Message}");
            if (throwOnIoError) throw;
            return cache is not null
                ? new Dictionary<string, string>(cache, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private void PersistMapLocked(Dictionary<string, string> map)
    {
        if (map.Count == 0)
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            cachedLastWriteUtc = default;
            cachedFileLength = -1;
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
            var updated = new FileInfo(filePath);
            cachedLastWriteUtc = updated.Exists ? updated.LastWriteTimeUtc : default;
            cachedFileLength = updated.Exists ? updated.Length : -1;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    NotifyWarning($"Не удалось удалить временный файл паролей СУБД: {ex.Message}");
                }
            }
        }
    }

    private static byte[] Entropy(string key) => Encoding.UTF8.GetBytes(EntropyPrefix + key);

    private void NotifyWarning(string msg)
    {
        if (onWarning is null)
            return;
        try
        {
            onWarning(msg);
        }
        catch (InvalidOperationException ex)
        {
            Trace.WriteLine($"DpapiBackupCredentialStore warning callback failed: {ex.Message}");
        }
    }
}
