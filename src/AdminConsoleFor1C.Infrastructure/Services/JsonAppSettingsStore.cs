using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Lock sync = new();
    private readonly string path;
    private readonly Action<string>? onWarning;
    private AppSettings current = new();
    private string? lastLoadWarning;
    private bool loaded;
    private bool needsBackupBeforeOverwrite;

    public JsonAppSettingsStore(string path, Action<string>? onWarning = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Settings file path must be specified.", nameof(path));
        this.path = path;
        this.onWarning = onWarning;
    }

    public string SettingsFilePath => path;

    public AppSettings Current
    {
        get
        {
            lock (sync)
            {
                return current;
            }
        }
    }

    public string? LastLoadWarning
    {
        get
        {
            lock (sync)
            {
                return lastLoadWarning;
            }
        }
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    public void ClearLoadWarning()
    {
        lock (sync)
        {
            lastLoadWarning = null;
        }
    }

    public AppSettings Load()
    {
        lock (sync)
        {
            lastLoadWarning = null;
            needsBackupBeforeOverwrite = false;

            if (!File.Exists(path))
            {
                current = new AppSettings();
                loaded = true;
                return current;
            }

            try
            {
                var json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    RecordLoadWarning("Файл настроек пуст. Применены значения по умолчанию.");
                    current = new AppSettings();
                    loaded = true;
                    return current;
                }

                using var document = JsonDocument.Parse(json, DocumentOptions);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    needsBackupBeforeOverwrite = true;
                    RecordLoadWarning("Файл настроек повреждён (ожидался JSON-объект). Применены значения по умолчанию.");
                    current = new AppSettings();
                    loaded = true;
                    return current;
                }

                var warnings = new List<string>();
                var parsed = ParseSettings(document.RootElement, warnings).Normalize();
                if (warnings.Count > 0)
                {
                    needsBackupBeforeOverwrite = true;
                    RecordLoadWarning("Часть параметров настроек была некорректна и сброшена по умолчанию: " + string.Join("; ", warnings));
                }

                current = parsed;
                loaded = true;
                return current;
            }
            catch (JsonException ex)
            {
                needsBackupBeforeOverwrite = true;
                RecordLoadWarning($"Не удалось разобрать файл настроек (повреждённый JSON): {ex.Message}. Применены значения по умолчанию.");
                current = new AppSettings();
                loaded = true;
                return current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                RecordLoadWarning($"Не удалось прочитать файл настроек: {ex.Message}. Применены значения по умолчанию.");
                current = new AppSettings();
                loaded = true;
                return current;
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppSettings normalized;
        var changed = false;

        lock (sync)
        {
            normalized = settings.Normalize();
            changed = !loaded || !current.ValueEquals(normalized);
            if (!changed && File.Exists(path) && !needsBackupBeforeOverwrite)
                return;

            WriteAtomicLocked(normalized);
            current = normalized;
            loaded = true;
        }

        if (changed)
            SettingsChanged?.Invoke(this, normalized);
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Save(settings);
        }, cancellationToken);
    }

    public AppSettings Update(Func<AppSettings, AppSettings> updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        AppSettings normalized;
        var changed = false;

        lock (sync)
        {
            if (!loaded)
                Load();

            var updated = updater(current) ?? new AppSettings();
            normalized = updated.Normalize();
            changed = !current.ValueEquals(normalized);
            if (!changed && File.Exists(path) && !needsBackupBeforeOverwrite)
                return current;

            WriteAtomicLocked(normalized);
            current = normalized;
        }

        if (changed)
            SettingsChanged?.Invoke(this, normalized);

        return normalized;
    }

    private void WriteAtomicLocked(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(settings, SerializerOptions);
            File.WriteAllText(temporary, json, Utf8WithoutBom);

            if (needsBackupBeforeOverwrite && File.Exists(path))
            {
                try
                {
                    File.Copy(path, path + ".corrupt.bak", overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    NotifyWarning($"Не удалось создать резервную копию повреждённого файла настроек: {ex.Message}");
                }
            }

            File.Move(temporary, path, overwrite: true);
            needsBackupBeforeOverwrite = false;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try { File.Delete(temporary); }
                catch (IOException ex) { Trace.WriteLine($"Settings temp cleanup IO error: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { Trace.WriteLine($"Settings temp cleanup access error: {ex.Message}"); }
            }
        }
    }

    private static AppSettings ParseSettings(JsonElement root, List<string> warnings)
    {
        var defaults = new AppSettings();
        return new AppSettings
        {
            Theme = ReadTheme(root, "theme", defaults.Theme, warnings),
            DataAutoRefreshIntervalSeconds = ReadInt(root, "dataAutoRefreshIntervalSeconds", defaults.DataAutoRefreshIntervalSeconds, warnings),
            ProcessesAutoRefreshIntervalSeconds = ReadInt(root, "processesAutoRefreshIntervalSeconds", defaults.ProcessesAutoRefreshIntervalSeconds, warnings),
            RasStartupTimeoutSeconds = ReadInt(root, "rasStartupTimeoutSeconds", defaults.RasStartupTimeoutSeconds, warnings),
            RacCommandTimeoutSeconds = ReadInt(root, "racCommandTimeoutSeconds", defaults.RacCommandTimeoutSeconds, warnings),
            RacCreateInfobaseTimeoutSeconds = ReadInt(root, "racCreateInfobaseTimeoutSeconds", defaults.RacCreateInfobaseTimeoutSeconds, warnings),
            RasPoolIdleTtlMinutes = ReadInt(root, "rasPoolIdleTtlMinutes", defaults.RasPoolIdleTtlMinutes, warnings),
            AdditionalPlatformDirectories = ReadStringList(root, "additionalPlatformDirectories", warnings),
            LastSectionTag = ReadOptionalString(root, "lastSectionTag", warnings),
            WindowPlacement = ReadWindowPlacement(root, "windowPlacement", warnings),
            AutoCheckUpdatesOnStartup = ReadBool(root, "autoCheckUpdatesOnStartup", defaults.AutoCheckUpdatesOnStartup, warnings),
            LastUpdateCheckUtc = ReadOptionalDateTimeOffset(root, "lastUpdateCheckUtc", warnings),
            BackupDefaultRootDirectory = ReadOptionalString(root, "backupDefaultRootDirectory", warnings),
            BackupDefaultSqlDirectory = ReadOptionalString(root, "backupDefaultSqlDirectory", warnings),
            PgDumpExecutablePath = ReadOptionalString(root, "pgDumpExecutablePath", warnings),
            BackupDefaultCopyOnly = ReadBool(root, "backupDefaultCopyOnly", defaults.BackupDefaultCopyOnly, warnings),
            BackupDefaultCompression = ReadBool(root, "backupDefaultCompression", defaults.BackupDefaultCompression, warnings),
            BackupDefaultChecksum = ReadBool(root, "backupDefaultChecksum", defaults.BackupDefaultChecksum, warnings),
            BackupDefaultVerifyAfter = ReadBool(root, "backupDefaultVerifyAfter", defaults.BackupDefaultVerifyAfter, warnings),
            BackupDefaultTrustServerCertificate = ReadBool(root, "backupDefaultTrustServerCertificate", defaults.BackupDefaultTrustServerCertificate, warnings),
            BackupDefaultUnlockInFinally = ReadBool(root, "backupDefaultUnlockInFinally", defaults.BackupDefaultUnlockInFinally, warnings),
            BackupCommandTimeoutMinutes = ReadInt(root, "backupCommandTimeoutMinutes", defaults.BackupCommandTimeoutMinutes, warnings),
            BackupEventLogEnabled = ReadBool(root, "backupEventLogEnabled", defaults.BackupEventLogEnabled, warnings),
            BackupDefaultSchedulerLogonMode = ReadEnum(root, "backupDefaultSchedulerLogonMode", defaults.BackupDefaultSchedulerLogonMode, warnings),
            BackupDefaultRetentionKind = ReadEnum(root, "backupDefaultRetentionKind", defaults.BackupDefaultRetentionKind, warnings),
            BackupDefaultRetentionCount = ReadInt(root, "backupDefaultRetentionCount", defaults.BackupDefaultRetentionCount, warnings),
            BackupDefaultRetentionDays = ReadInt(root, "backupDefaultRetentionDays", defaults.BackupDefaultRetentionDays, warnings),
            TableVisibleColumns = ReadTableVisibleColumns(root, "tableVisibleColumns", warnings)
        };
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static AppThemePreference ReadTheme(JsonElement root, string name, AppThemePreference fallback, List<string> warnings)
        => ReadEnum(root, name, fallback, warnings);

    private static TEnum ReadEnum<TEnum>(JsonElement root, string name, TEnum fallback, List<string> warnings)
        where TEnum : struct, Enum
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return fallback;
        if (el.ValueKind == JsonValueKind.String
            && Enum.TryParse<TEnum>(el.GetString(), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
            return parsed;
        if (el.ValueKind == JsonValueKind.Number
            && el.TryGetInt32(out var numeric))
        {
            var converted = (TEnum)Enum.ToObject(typeof(TEnum), numeric);
            if (Enum.IsDefined(converted))
                return converted;
        }

        warnings.Add(name);
        return fallback;
    }

    private static int ReadInt(JsonElement root, string name, int fallback, List<string> warnings)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var value))
            return value;

        warnings.Add(name);
        return fallback;
    }

    private static bool ReadBool(JsonElement root, string name, bool fallback, List<string> warnings)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return fallback;
        if (el.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return el.GetBoolean();

        warnings.Add(name);
        return fallback;
    }

    private static DateTimeOffset? ReadOptionalDateTimeOffset(JsonElement root, string name, List<string> warnings)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(el.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return parsed.ToUniversalTime();

        warnings.Add(name);
        return null;
    }

    private static string? ReadOptionalString(JsonElement root, string name, List<string> warnings)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind == JsonValueKind.String)
            return el.GetString();

        warnings.Add(name);
        return null;
    }

    private static IReadOnlyList<string> ReadStringList(JsonElement root, string name, List<string> warnings)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return [];
        if (el.ValueKind != JsonValueKind.Array)
        {
            warnings.Add(name);
            return [];
        }

        var items = new List<string>();
        var hadInvalidItem = false;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    items.Add(text);
            }
            else if (item.ValueKind != JsonValueKind.Null)
            {
                hadInvalidItem = true;
            }
        }

        if (hadInvalidItem) warnings.Add(name);
        return items;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadTableVisibleColumns(
        JsonElement root,
        string name,
        List<string> warnings)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return result;
        if (el.ValueKind != JsonValueKind.Object)
        {
            warnings.Add(name);
            return result;
        }

        var hadInvalidEntry = false;
        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Null)
                continue;
            if (prop.Value.ValueKind != JsonValueKind.Array)
            {
                hadInvalidEntry = true;
                continue;
            }

            var columns = new List<string>();
            foreach (var item in prop.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var text = item.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        columns.Add(text);
                }
                else if (item.ValueKind != JsonValueKind.Null)
                {
                    hadInvalidEntry = true;
                }
            }

            if (columns.Count > 0)
                result[prop.Name] = columns;
        }

        if (hadInvalidEntry)
            warnings.Add(name);
        return result;
    }

    private static WindowPlacementSettings? ReadWindowPlacement(JsonElement root, string name, List<string> warnings)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Object)
        {
            warnings.Add(name);
            return null;
        }

        int? ReadNullableInt(string field)
            => TryGetPropertyIgnoreCase(el, field, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
                ? n
                : null;

        var isMaximized = TryGetPropertyIgnoreCase(el, "isMaximized", out var maxEl)
            && maxEl.ValueKind is JsonValueKind.True or JsonValueKind.False
            && maxEl.GetBoolean();

        return new WindowPlacementSettings
        {
            X = ReadNullableInt("x"),
            Y = ReadNullableInt("y"),
            Width = ReadNullableInt("width"),
            Height = ReadNullableInt("height"),
            IsMaximized = isMaximized
        };
    }

    private void RecordLoadWarning(string message)
    {
        lastLoadWarning = message;
        NotifyWarning(message);
    }

    private void NotifyWarning(string message)
    {
        try { onWarning?.Invoke(message); }
        catch (Exception ex) { Trace.WriteLine($"Settings warning callback failed: {ex.Message}"); }
    }
}
