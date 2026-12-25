using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class JsonBackupHistoryStore : IBackupHistoryStore
{
    private const int MaxEntries = 500;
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
    private readonly Action<string>? onWarning;
    private List<BackupHistoryEntry>? cache;

    public JsonBackupHistoryStore(string filePath, Action<string>? onWarning = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Путь к файлу журнала бэкапов не может быть пустым.", nameof(filePath));
        this.filePath = filePath;
        this.onWarning = onWarning;
    }

    public string HistoryFilePath => filePath;

    public IReadOnlyList<BackupHistoryEntry> Load()
    {
        lock (sync)
        {
            return LoadLocked().ToArray();
        }
    }

    public void Append(BackupHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (sync)
        {
            var list = LoadLocked();
            list.Insert(0, entry);
            if (list.Count > MaxEntries)
                list.RemoveRange(MaxEntries, list.Count - MaxEntries);
            PersistLocked(list);
        }
    }

    public void Update(BackupHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (sync)
        {
            var list = LoadLocked();
            var idx = list.FindIndex(e => e.Id == entry.Id);
            if (idx >= 0)
                list[idx] = entry;
            else
                list.Insert(0, entry);
            PersistLocked(list);
        }
    }

    public void Delete(Guid entryId)
    {
        lock (sync)
        {
            var list = LoadLocked();
            if (list.RemoveAll(e => e.Id == entryId) > 0)
                PersistLocked(list);
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            cache = [];
            PersistLocked(cache);
        }
    }

    private List<BackupHistoryEntry> LoadLocked()
    {
        if (cache is not null) return cache;
        if (!File.Exists(filePath))
        {
            cache = [];
            return cache;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<List<BackupHistoryEntry>>(json, SerializerOptions);
            cache = parsed is null
                ? []
                : parsed.OrderByDescending(static e => e.StartedAtUtc).Take(MaxEntries).ToList();
            return cache;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            NotifyWarning($"Повреждён журнал резервного копирования: {ex.Message}");
            TryBackupCorruptFile();
            cache = [];
            return cache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NotifyWarning($"Не удалось прочитать журнал резервного копирования: {ex.Message}");
            return [];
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
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception) { }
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
        catch (Exception) { }
    }

    private void NotifyWarning(string msg)
    {
        try { onWarning?.Invoke(msg); }
        catch (Exception) { }
    }
}
