using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class JsonBackupJobStore : IBackupJobStore
{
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
    private List<BackupJobProfile>? cache;
    private DateTime cachedLastWriteUtc;
    private long cachedFileLength = -1;

    public JsonBackupJobStore(string filePath, Action<string>? onWarning = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Путь к файлу профилей заданий не может быть пустым.", nameof(filePath));
        this.filePath = Path.GetFullPath(filePath);
        this.onWarning = onWarning;
        mutexName = JsonBackupHistoryStore.BuildMutexName("BackupJobs", this.filePath);
    }

    public string JobsFilePath => filePath;

    public IReadOnlyList<BackupJobProfile> Load()
        => WithCrossProcessLock(() => LoadLocked().ToArray());

    public BackupJobProfile? GetById(Guid jobId)
    {
        if (jobId == Guid.Empty)
            return null;
        return WithCrossProcessLock(() => LoadLocked().FirstOrDefault(j => j.Id == jobId));
    }

    public void Save(BackupJobProfile job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var normalized = job.Normalize() with { UpdatedAtUtc = DateTimeOffset.UtcNow };
        WithCrossProcessLock(() =>
        {
            var list = LoadLocked();
            var idx = list.FindIndex(j => j.Id == normalized.Id);
            if (idx >= 0)
                list[idx] = normalized with { CreatedAtUtc = list[idx].CreatedAtUtc };
            else
                list.Insert(0, normalized);
            PersistLocked(list);
            return 0;
        });
    }

    public void Delete(Guid jobId)
    {
        if (jobId == Guid.Empty)
            return;
        WithCrossProcessLock(() =>
        {
            var list = LoadLocked();
            if (list.RemoveAll(j => j.Id == jobId) > 0)
                PersistLocked(list);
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
                    NotifyWarning("Таймаут ожидания межпроцессной блокировки профилей заданий бэкапа.");

                return action();
            }
            finally
            {
                if (acquired)
                    mutex.ReleaseMutex();
            }
        }
    }

    private List<BackupJobProfile> LoadLocked()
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
            var parsed = JsonSerializer.Deserialize<List<BackupJobProfile>>(json, SerializerOptions);
            var normalized = new List<BackupJobProfile>();
            var seenIds = new HashSet<Guid>();
            if (parsed is not null)
            {
                foreach (var item in parsed)
                {
                    if (item?.Target is null)
                        continue;
                    var clean = item.Normalize();
                    if (seenIds.Add(clean.Id))
                        normalized.Add(clean);
                }
            }

            cache = normalized;
            cachedLastWriteUtc = fileInfo.LastWriteTimeUtc;
            cachedFileLength = fileInfo.Length;
            return cache;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            NotifyWarning($"Повреждён файл профилей заданий бэкапа: {ex.Message}");
            TryBackupCorruptFile();
            cache = [];
            cachedLastWriteUtc = default;
            cachedFileLength = -1;
            return cache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось прочитать профили заданий бэкапа: {ex.Message}");
            return cache is not null ? [.. cache] : [];
        }
    }

    private void PersistLocked(List<BackupJobProfile> jobs)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(jobs, SerializerOptions);
            File.WriteAllText(temp, json, Utf8WithoutBom);
            File.Move(temp, filePath, overwrite: true);
            var updated = new FileInfo(filePath);
            cachedLastWriteUtc = updated.Exists ? updated.LastWriteTimeUtc : default;
            cachedFileLength = updated.Exists ? updated.Length : -1;
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    NotifyWarning($"Не удалось удалить временный файл заданий: {ex.Message}");
                }
            }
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
            NotifyWarning($"Не удалось сохранить копию повреждённого файла заданий: {ex.Message}");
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
            Trace.WriteLine($"JsonBackupJobStore warning callback failed: {ex.Message}");
        }
    }
}
