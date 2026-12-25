using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class JsonBackupHistoryStore : IBackupHistoryStore
{
    private const int MaxEntries = 500;
    private static readonly TimeSpan MutexTimeout = TimeSpan.FromSeconds(15);
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Lock sync = new();
    private readonly string filePath;
    private readonly string mutexName;
    private readonly Action<string>? onWarning;
    private List<BackupHistoryEntry>? cache;
    private DateTime cachedLastWriteUtc;
    private long cachedFileLength = -1;

    public JsonBackupHistoryStore(string filePath, Action<string>? onWarning = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Путь к файлу журнала бэкапов не может быть пустым.", nameof(filePath));
        this.filePath = Path.GetFullPath(filePath);
        this.onWarning = onWarning;
        mutexName = BuildMutexName("BackupHistory", this.filePath);
    }

    public string HistoryFilePath => filePath;

    public IReadOnlyList<BackupHistoryEntry> Load()
    {
        return WithCrossProcessLock(() => LoadLocked().ToArray());
    }

    public void Append(BackupHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        WithCrossProcessLock(() =>
        {
            var list = LoadLocked();
            list.Insert(0, entry);
            if (list.Count > MaxEntries)
                list.RemoveRange(MaxEntries, list.Count - MaxEntries);
            PersistLocked(list);
            return 0;
        });
    }

    public void Update(BackupHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        WithCrossProcessLock(() =>
        {
            var list = LoadLocked();
            var idx = list.FindIndex(e => e.Id == entry.Id);
            if (idx >= 0)
                list[idx] = entry;
            else
                list.Insert(0, entry);
            PersistLocked(list);
            return 0;
        });
    }

    public void Delete(Guid entryId)
    {
        WithCrossProcessLock(() =>
        {
            var list = LoadLocked();
            if (list.RemoveAll(e => e.Id == entryId) > 0)
                PersistLocked(list);
            return 0;
        });
    }

    public void Clear()
    {
        WithCrossProcessLock(() =>
        {
            cache = [];
            PersistLocked(cache);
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
                    NotifyWarning("Таймаут ожидания межпроцессной блокировки журнала бэкапов.");

                return action();
            }
            finally
            {
                if (acquired)
                    mutex.ReleaseMutex();
            }
        }
    }

    private List<BackupHistoryEntry> LoadLocked()
    {
        var fileInfo = new FileInfo(filePath);
        if (!fileInfo.Exists)
        {
            cache = [];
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
            var parsed = JsonSerializer.Deserialize<List<BackupHistoryEntry>>(json, SerializerOptions);
            cache = parsed is null
                ? []
                : parsed.OrderByDescending(static e => e.StartedAtUtc).Take(MaxEntries).ToList();
            cachedLastWriteUtc = fileInfo.LastWriteTimeUtc;
            cachedFileLength = fileInfo.Length;
            return cache;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            NotifyWarning($"Повреждён журнал резервного копирования: {ex.Message}");
            TryBackupCorruptFile();
            cache = [];
            cachedLastWriteUtc = default;
            cachedFileLength = -1;
            return cache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось прочитать журнал резервного копирования: {ex.Message}");
            return cache is not null ? [.. cache] : [];
        }
    }

    private void PersistLocked(List<BackupHistoryEntry> entries)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(entries, SerializerOptions);
            File.WriteAllText(temp, json, Utf8WithoutBom);
            File.Move(temp, filePath, overwrite: true);
            var updated = new FileInfo(filePath);
            cachedLastWriteUtc = updated.Exists ? updated.LastWriteTimeUtc : default;
            cachedFileLength = updated.Exists ? updated.Length : -1;
        }
        finally
        {
            TryDeleteTempFile(temp);
        }
    }

    private void TryDeleteTempFile(string tempPath)
    {
        if (!File.Exists(tempPath))
            return;
        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось удалить временный файл журнала: {ex.Message}");
        }
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            if (File.Exists(filePath))
                File.Copy(filePath, filePath + ".corrupt.bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось сохранить копию повреждённого журнала: {ex.Message}");
        }
    }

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
            Trace.WriteLine($"JsonBackupHistoryStore warning callback failed: {ex.Message}");
        }
    }

    internal static string BuildMutexName(string scope, string normalizedPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Utf8WithoutBom.GetBytes(normalizedPath.ToUpperInvariant())))[..16];
        return $"Local\\AdminConsoleFor1C.{scope}.{hash}";
    }
}
