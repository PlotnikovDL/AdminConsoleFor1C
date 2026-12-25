using System.Text.Json.Serialization;
using AdminConsoleFor1C.Core.Backups;

namespace AdminConsoleFor1C.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

public sealed record WindowPlacementSettings
{
    public int? X { get; init; }
    public int? Y { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public bool IsMaximized { get; init; }
}

public readonly record struct WindowBounds(int X, int Y, int Width, int Height);

public readonly record struct ResolvedWindowPlacement(int X, int Y, int Width, int Height, bool IsMaximized);

// User preferences and UI layout persisted to %AppData%\AdminConsoleFor1C\settings.json.
// Passwords and credentials must never be stored here.
public sealed record AppSettings
{
    public const int DefaultDataAutoRefreshSeconds = 15;
    public const int MinDataAutoRefreshSeconds = 5;
    public const int MaxAutoRefreshSeconds = 3600;

    public const int DefaultProcessesAutoRefreshSeconds = 5;
    public const int MinProcessesAutoRefreshSeconds = 1;

    public const int DefaultRasStartupTimeoutSeconds = 8;
    public const int MinRasStartupTimeoutSeconds = 2;
    public const int MaxRasStartupTimeoutSeconds = 120;

    public const int DefaultRacCommandTimeoutSeconds = 20;
    public const int MinRacCommandTimeoutSeconds = 5;
    public const int MaxRacCommandTimeoutSeconds = 600;

    public const int DefaultRacCreateInfobaseTimeoutSeconds = 120;
    public const int MinRacCreateInfobaseTimeoutSeconds = 15;
    public const int MaxRacCreateInfobaseTimeoutSeconds = 1800;

    public const int DefaultRasPoolIdleTtlMinutes = 3;
    public const int MinRasPoolIdleTtlMinutes = 1;
    public const int MaxRasPoolIdleTtlMinutes = 60;

    public const int DefaultBackupCommandTimeoutMinutes = 60;
    public const int MinBackupCommandTimeoutMinutes = 1;
    public const int MaxBackupCommandTimeoutMinutes = 1440;

    public const int DefaultWindowWidthDip = 1360;
    public const int DefaultWindowHeightDip = 860;
    public const int MinWindowWidthDip = 800;
    public const int MinWindowHeightDip = 600;

    public AppThemePreference Theme { get; init; } = AppThemePreference.System;
    public int DataAutoRefreshIntervalSeconds { get; init; } = DefaultDataAutoRefreshSeconds;
    public int ProcessesAutoRefreshIntervalSeconds { get; init; } = DefaultProcessesAutoRefreshSeconds;
    public int RasStartupTimeoutSeconds { get; init; } = DefaultRasStartupTimeoutSeconds;
    public int RacCommandTimeoutSeconds { get; init; } = DefaultRacCommandTimeoutSeconds;
    public int RacCreateInfobaseTimeoutSeconds { get; init; } = DefaultRacCreateInfobaseTimeoutSeconds;
    public int RasPoolIdleTtlMinutes { get; init; } = DefaultRasPoolIdleTtlMinutes;
    public IReadOnlyList<string> AdditionalPlatformDirectories { get; init; } = [];
    public string? LastSectionTag { get; init; }
    public WindowPlacementSettings? WindowPlacement { get; init; }
    public bool AutoCheckUpdatesOnStartup { get; init; } = true;
    public DateTimeOffset? LastUpdateCheckUtc { get; init; }
    public string? BackupDefaultRootDirectory { get; init; }
    public string? BackupDefaultSqlDirectory { get; init; }
    public string? PgDumpExecutablePath { get; init; }
    public bool BackupDefaultCopyOnly { get; init; } = true;
    public bool BackupDefaultCompression { get; init; } = true;
    public bool BackupDefaultChecksum { get; init; } = true;
    public bool BackupDefaultVerifyAfter { get; init; } = true;
    public bool BackupDefaultTrustServerCertificate { get; init; } = true;
    public bool BackupDefaultUnlockInFinally { get; init; } = true;
    public int BackupCommandTimeoutMinutes { get; init; } = DefaultBackupCommandTimeoutMinutes;
    public bool BackupEventLogEnabled { get; init; }
    public BackupSchedulerLogonMode BackupDefaultSchedulerLogonMode { get; init; } = BackupSchedulerLogonMode.StoredPassword;
    public BackupRetentionKind BackupDefaultRetentionKind { get; init; } = BackupRetentionKind.KeepLastCount;
    public int BackupDefaultRetentionCount { get; init; } = BackupRetentionPolicy.DefaultKeepCount;
    public int BackupDefaultRetentionDays { get; init; } = BackupRetentionPolicy.DefaultKeepDays;
    public IReadOnlyDictionary<string, IReadOnlyList<string>> TableVisibleColumns { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    public AppSettings Normalize()
    {
        var normalizedDirectories = NormalizeDirectories(AdditionalPlatformDirectories);
        var normalizedTag = string.IsNullOrWhiteSpace(LastSectionTag) ? null : LastSectionTag.Trim().ToLowerInvariant();
        var normalizedPlacement = NormalizePlacement(WindowPlacement);
        var normalizedColumns = NormalizeTableVisibleColumns(TableVisibleColumns);
        DateTimeOffset? normalizedLastCheck = LastUpdateCheckUtc is { } checkedAt
            ? checkedAt.ToUniversalTime()
            : null;

        return new AppSettings
        {
            Theme = Enum.IsDefined(Theme) ? Theme : AppThemePreference.System,
            DataAutoRefreshIntervalSeconds = ClampOrDefault(
                DataAutoRefreshIntervalSeconds, MinDataAutoRefreshSeconds, MaxAutoRefreshSeconds, DefaultDataAutoRefreshSeconds),
            ProcessesAutoRefreshIntervalSeconds = ClampOrDefault(
                ProcessesAutoRefreshIntervalSeconds, MinProcessesAutoRefreshSeconds, MaxAutoRefreshSeconds, DefaultProcessesAutoRefreshSeconds),
            RasStartupTimeoutSeconds = ClampOrDefault(
                RasStartupTimeoutSeconds, MinRasStartupTimeoutSeconds, MaxRasStartupTimeoutSeconds, DefaultRasStartupTimeoutSeconds),
            RacCommandTimeoutSeconds = ClampOrDefault(
                RacCommandTimeoutSeconds, MinRacCommandTimeoutSeconds, MaxRacCommandTimeoutSeconds, DefaultRacCommandTimeoutSeconds),
            RacCreateInfobaseTimeoutSeconds = ClampOrDefault(
                RacCreateInfobaseTimeoutSeconds, MinRacCreateInfobaseTimeoutSeconds, MaxRacCreateInfobaseTimeoutSeconds, DefaultRacCreateInfobaseTimeoutSeconds),
            RasPoolIdleTtlMinutes = ClampOrDefault(
                RasPoolIdleTtlMinutes, MinRasPoolIdleTtlMinutes, MaxRasPoolIdleTtlMinutes, DefaultRasPoolIdleTtlMinutes),
            AdditionalPlatformDirectories = normalizedDirectories,
            LastSectionTag = normalizedTag,
            WindowPlacement = normalizedPlacement,
            AutoCheckUpdatesOnStartup = AutoCheckUpdatesOnStartup,
            LastUpdateCheckUtc = normalizedLastCheck,
            BackupDefaultRootDirectory = NormalizeOptionalPath(BackupDefaultRootDirectory),
            BackupDefaultSqlDirectory = NormalizeOptionalPath(BackupDefaultSqlDirectory),
            PgDumpExecutablePath = NormalizeOptionalPath(PgDumpExecutablePath),
            BackupDefaultCopyOnly = BackupDefaultCopyOnly,
            BackupDefaultCompression = BackupDefaultCompression,
            BackupDefaultChecksum = BackupDefaultChecksum,
            BackupDefaultVerifyAfter = BackupDefaultVerifyAfter,
            BackupDefaultTrustServerCertificate = BackupDefaultTrustServerCertificate,
            BackupDefaultUnlockInFinally = BackupDefaultUnlockInFinally,
            BackupCommandTimeoutMinutes = ClampOrDefault(
                BackupCommandTimeoutMinutes, MinBackupCommandTimeoutMinutes, MaxBackupCommandTimeoutMinutes, DefaultBackupCommandTimeoutMinutes),
            BackupEventLogEnabled = BackupEventLogEnabled,
            BackupDefaultSchedulerLogonMode = Enum.IsDefined(BackupDefaultSchedulerLogonMode)
                ? BackupDefaultSchedulerLogonMode
                : BackupSchedulerLogonMode.StoredPassword,
            BackupDefaultRetentionKind = Enum.IsDefined(BackupDefaultRetentionKind)
                ? BackupDefaultRetentionKind
                : BackupRetentionKind.KeepLastCount,
            BackupDefaultRetentionCount = ClampOrDefault(
                BackupDefaultRetentionCount, BackupRetentionPolicy.MinKeepCount, BackupRetentionPolicy.MaxKeepCount, BackupRetentionPolicy.DefaultKeepCount),
            BackupDefaultRetentionDays = ClampOrDefault(
                BackupDefaultRetentionDays, BackupRetentionPolicy.MinKeepDays, BackupRetentionPolicy.MaxKeepDays, BackupRetentionPolicy.DefaultKeepDays),
            TableVisibleColumns = normalizedColumns
        };
    }

    public bool ValueEquals(AppSettings? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        return Theme == other.Theme
            && DataAutoRefreshIntervalSeconds == other.DataAutoRefreshIntervalSeconds
            && ProcessesAutoRefreshIntervalSeconds == other.ProcessesAutoRefreshIntervalSeconds
            && RasStartupTimeoutSeconds == other.RasStartupTimeoutSeconds
            && RacCommandTimeoutSeconds == other.RacCommandTimeoutSeconds
            && RacCreateInfobaseTimeoutSeconds == other.RacCreateInfobaseTimeoutSeconds
            && RasPoolIdleTtlMinutes == other.RasPoolIdleTtlMinutes
            && AutoCheckUpdatesOnStartup == other.AutoCheckUpdatesOnStartup
            && LastUpdateCheckUtc == other.LastUpdateCheckUtc
            && string.Equals(BackupDefaultRootDirectory, other.BackupDefaultRootDirectory, StringComparison.OrdinalIgnoreCase)
            && string.Equals(BackupDefaultSqlDirectory, other.BackupDefaultSqlDirectory, StringComparison.OrdinalIgnoreCase)
            && string.Equals(PgDumpExecutablePath, other.PgDumpExecutablePath, StringComparison.OrdinalIgnoreCase)
            && BackupDefaultCopyOnly == other.BackupDefaultCopyOnly
            && BackupDefaultCompression == other.BackupDefaultCompression
            && BackupDefaultChecksum == other.BackupDefaultChecksum
            && BackupDefaultVerifyAfter == other.BackupDefaultVerifyAfter
            && BackupDefaultTrustServerCertificate == other.BackupDefaultTrustServerCertificate
            && BackupDefaultUnlockInFinally == other.BackupDefaultUnlockInFinally
            && BackupCommandTimeoutMinutes == other.BackupCommandTimeoutMinutes
            && BackupEventLogEnabled == other.BackupEventLogEnabled
            && BackupDefaultSchedulerLogonMode == other.BackupDefaultSchedulerLogonMode
            && BackupDefaultRetentionKind == other.BackupDefaultRetentionKind
            && BackupDefaultRetentionCount == other.BackupDefaultRetentionCount
            && BackupDefaultRetentionDays == other.BackupDefaultRetentionDays
            && string.Equals(LastSectionTag, other.LastSectionTag, StringComparison.OrdinalIgnoreCase)
            && Equals(WindowPlacement, other.WindowPlacement)
            && AdditionalPlatformDirectories.SequenceEqual(other.AdditionalPlatformDirectories, StringComparer.OrdinalIgnoreCase)
            && TableVisibleColumnsEquals(TableVisibleColumns, other.TableVisibleColumns);
    }

    public static IReadOnlyList<string> NormalizeDirectories(IEnumerable<string>? directories)
    {
        if (directories is null) return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in directories)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim().Trim('"').Trim();
            if (trimmed.Length == 0 || trimmed.Any(char.IsControl)) continue;
            if (trimmed.EndsWith('\\') || trimmed.EndsWith('/'))
            {
                var withoutTrailing = trimmed.TrimEnd('\\', '/');
                if (withoutTrailing.Length == 0) continue;
                trimmed = withoutTrailing.Length == 2 && withoutTrailing[1] == ':'
                    ? withoutTrailing + trimmed[2]
                    : withoutTrailing;
            }
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }

        return result;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> NormalizeTableVisibleColumns(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? raw)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (raw is null || raw.Count == 0)
            return result;

        foreach (var (rawKey, rawColumns) in raw.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(rawKey)) continue;
            var key = rawKey.Trim().ToLowerInvariant();
            if (key.Length == 0 || key.Any(char.IsControl)) continue;
            if (rawColumns is null) continue;

            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawColumn in rawColumns)
            {
                if (string.IsNullOrWhiteSpace(rawColumn)) continue;
                var column = rawColumn.Trim();
                if (column.Length == 0 || column.Any(char.IsControl)) continue;
                columns.Add(column);
            }

            // Omit empty column lists so absence always means table default and at least 1 column stays visible.
            if (columns.Count > 0)
                result[key] = columns.OrderBy(static c => c, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        return result;
    }

    private static bool TableVisibleColumnsEquals(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? left,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? right)
    {
        var normalizedLeft = NormalizeTableVisibleColumns(left);
        var normalizedRight = NormalizeTableVisibleColumns(right);
        if (normalizedLeft.Count != normalizedRight.Count)
            return false;

        foreach (var (key, leftColumns) in normalizedLeft)
        {
            if (!normalizedRight.TryGetValue(key, out var rightColumns))
                return false;
            if (!leftColumns.SequenceEqual(rightColumns, StringComparer.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static WindowPlacementSettings? NormalizePlacement(WindowPlacementSettings? placement)
    {
        if (placement is null) return null;
        var hasValidSize = placement.Width is > 0 and <= 32768 && placement.Height is > 0 and <= 32768;
        if (!hasValidSize && !placement.IsMaximized) return null;

        return new WindowPlacementSettings
        {
            X = placement.X,
            Y = placement.Y,
            Width = hasValidSize ? placement.Width : null,
            Height = hasValidSize ? placement.Height : null,
            IsMaximized = placement.IsMaximized
        };
    }

    private static int ClampOrDefault(int value, int min, int max, int fallback)
        => value <= 0 ? fallback : Math.Clamp(value, min, max);

    public static string? NormalizeOptionalPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim().Trim('"').Trim();
        if (trimmed.Length == 0 || trimmed.Any(char.IsControl)) return null;
        if (trimmed.EndsWith('\\') || trimmed.EndsWith('/'))
        {
            var withoutTrailing = trimmed.TrimEnd('\\', '/');
            if (withoutTrailing.Length == 0) return null;
            trimmed = withoutTrailing.Length == 2 && withoutTrailing[1] == ':'
                ? withoutTrailing + trimmed[2]
                : withoutTrailing;
        }
        return trimmed;
    }

    public static ResolvedWindowPlacement ResolveWindowPlacement(
        WindowPlacementSettings? saved,
        IReadOnlyList<WindowBounds> workAreas,
        WindowBounds primaryWorkArea,
        double rasterizationScale = 1.0)
    {
        var scale = double.IsFinite(rasterizationScale) && rasterizationScale > 0 ? rasterizationScale : 1.0;
        var primary = SanitizeWorkArea(primaryWorkArea, scale);
        var defaultWidth = ClampSize((int)Math.Round(DefaultWindowWidthDip * scale), (int)Math.Round(MinWindowWidthDip * scale), primary.Width);
        var defaultHeight = ClampSize((int)Math.Round(DefaultWindowHeightDip * scale), (int)Math.Round(MinWindowHeightDip * scale), primary.Height);

        if (saved is null)
            return CenterIn(primary, defaultWidth, defaultHeight, isMaximized: false);

        var requestedWidth = saved.Width is > 0 ? saved.Width.Value : defaultWidth;
        var requestedHeight = saved.Height is > 0 ? saved.Height.Value : defaultHeight;
        var minWidth = (int)Math.Round(MinWindowWidthDip * scale);
        var minHeight = (int)Math.Round(MinWindowHeightDip * scale);

        if (saved.X is not { } savedX || saved.Y is not { } savedY)
        {
            var w = ClampSize(requestedWidth, minWidth, primary.Width);
            var h = ClampSize(requestedHeight, minHeight, primary.Height);
            return CenterIn(primary, w, h, saved.IsMaximized);
        }

        var candidates = workAreas is { Count: > 0 }
            ? workAreas.Where(static a => a.Width > 0 && a.Height > 0).ToArray()
            : [primary];
        if (candidates.Length == 0)
            candidates = [primary];

        WindowBounds? bestArea = null;
        long bestIntersectionArea = 0;
        var bestIntersectionWidth = 0;
        var bestIntersectionHeight = 0;

        foreach (var area in candidates)
        {
            var left = Math.Max(savedX, area.X);
            var top = Math.Max(savedY, area.Y);
            var right = Math.Min((long)savedX + requestedWidth, (long)area.X + area.Width);
            var bottom = Math.Min((long)savedY + requestedHeight, (long)area.Y + area.Height);
            var interW = right - left;
            var interH = bottom - top;
            if (interW <= 0 || interH <= 0) continue;

            var intersection = interW * interH;
            if (intersection > bestIntersectionArea)
            {
                bestIntersectionArea = intersection;
                bestIntersectionWidth = (int)Math.Min(int.MaxValue, interW);
                bestIntersectionHeight = (int)Math.Min(int.MaxValue, interH);
                bestArea = area;
            }
        }

        var requiredVisibleWidth = Math.Min(requestedWidth, Math.Max(80, (int)Math.Round(120 * scale)));
        var requiredVisibleHeight = Math.Min(requestedHeight, Math.Max(40, (int)Math.Round(60 * scale)));

        if (bestArea is { } target
            && bestIntersectionWidth >= requiredVisibleWidth
            && bestIntersectionHeight >= requiredVisibleHeight)
        {
            var width = ClampSize(requestedWidth, minWidth, target.Width);
            var height = ClampSize(requestedHeight, minHeight, target.Height);
            var maxX = target.X + Math.Max(0, target.Width - width);
            var maxY = target.Y + Math.Max(0, target.Height - height);
            var x = Math.Clamp(savedX, target.X, maxX);
            var y = Math.Clamp(savedY, target.Y, maxY);
            return new ResolvedWindowPlacement(x, y, width, height, saved.IsMaximized);
        }

        var fallbackWidth = ClampSize(requestedWidth, minWidth, primary.Width);
        var fallbackHeight = ClampSize(requestedHeight, minHeight, primary.Height);
        return CenterIn(primary, fallbackWidth, fallbackHeight, saved.IsMaximized);
    }

    private static WindowBounds SanitizeWorkArea(WindowBounds area, double scale)
    {
        if (area.Width > 0 && area.Height > 0) return area;
        return new WindowBounds(0, 0, (int)Math.Round(DefaultWindowWidthDip * scale), (int)Math.Round(DefaultWindowHeightDip * scale));
    }

    private static int ClampSize(int requested, int min, int max)
    {
        if (max <= 0) return Math.Max(1, requested);
        var effectiveMin = Math.Min(min, max);
        return Math.Clamp(requested, effectiveMin, max);
    }

    private static ResolvedWindowPlacement CenterIn(WindowBounds area, int width, int height, bool isMaximized)
    {
        var x = area.X + Math.Max(0, (area.Width - width) / 2);
        var y = area.Y + Math.Max(0, (area.Height - height) / 2);
        return new ResolvedWindowPlacement(x, y, width, height, isMaximized);
    }
}
