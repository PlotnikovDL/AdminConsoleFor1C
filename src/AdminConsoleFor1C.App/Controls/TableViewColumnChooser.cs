using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUI.TableView;

namespace AdminConsoleFor1C.App.Controls;

internal static class TableViewColumnChooser
{
    public static HashSet<string> CaptureDefaultVisibleKeys(TableView table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in table.Columns)
        {
            if (GetColumnKey(column) is { } key && column.Visibility == Visibility.Visible)
                keys.Add(key);
        }
        return keys;
    }

    public static void Apply(
        TableView table,
        AppSettings settings,
        string tableKey,
        IReadOnlySet<string> defaultVisibleKeys)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(defaultVisibleKeys);

        var taggedColumns = table.Columns
            .Select(static c => (Column: c, Key: GetColumnKey(c)))
            .Where(static x => x.Key is not null)
            .ToArray();
        if (taggedColumns.Length == 0)
            return;

        var knownKeys = new HashSet<string>(taggedColumns.Select(static x => x.Key!), StringComparer.OrdinalIgnoreCase);
        HashSet<string> visibleKeys;
        if (settings.TableVisibleColumns is not null
            && settings.TableVisibleColumns.TryGetValue(tableKey, out var saved)
            && saved is { Count: > 0 })
        {
            visibleKeys = new HashSet<string>(
                saved.Where(knownKeys.Contains),
                StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            visibleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        if (visibleKeys.Count == 0)
            visibleKeys = new HashSet<string>(defaultVisibleKeys.Where(knownKeys.Contains), StringComparer.OrdinalIgnoreCase);
        if (visibleKeys.Count == 0)
            visibleKeys.Add(taggedColumns[0].Key!);

        foreach (var (column, key) in taggedColumns)
        {
            var desired = visibleKeys.Contains(key!) ? Visibility.Visible : Visibility.Collapsed;
            if (column.Visibility != desired)
                column.Visibility = desired;
        }
    }

    public static void PopulateFlyout(
        MenuFlyout flyout,
        TableView table,
        IAppSettingsStore settingsStore,
        string tableKey,
        IReadOnlySet<string> defaultVisibleKeys)
    {
        ArgumentNullException.ThrowIfNull(flyout);
        PopulateItems(flyout.Items, table, settingsStore, tableKey, defaultVisibleKeys);
    }

    public static void PopulateItems(
        IList<MenuFlyoutItemBase> items,
        TableView table,
        IAppSettingsStore settingsStore,
        string tableKey,
        IReadOnlySet<string> defaultVisibleKeys)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(defaultVisibleKeys);

        items.Clear();

        var taggedColumns = table.Columns
            .Select(static c => (Column: c, Key: GetColumnKey(c)))
            .Where(static x => x.Key is not null)
            .ToArray();
        if (taggedColumns.Length == 0)
            return;

        var visibleKeys = new HashSet<string>(
            taggedColumns.Where(static x => x.Column.Visibility == Visibility.Visible).Select(static x => x.Key!),
            StringComparer.OrdinalIgnoreCase);
        var visibleCount = visibleKeys.Count;

        foreach (var (column, key) in taggedColumns)
        {
            var isVisible = column.Visibility == Visibility.Visible;
            var item = new ToggleMenuFlyoutItem
            {
                Text = column.Header?.ToString() is { Length: > 0 } header ? header : key!,
                IsChecked = isVisible,
                IsEnabled = !(isVisible && visibleCount <= 1)
            };
            var capturedColumn = column;
            item.Click += (_, _) =>
            {
                var currentVisible = taggedColumns.Count(static x => x.Column.Visibility == Visibility.Visible);
                var nextVisible = item.IsChecked;
                if (!nextVisible && currentVisible <= 1)
                {
                    item.IsChecked = true;
                    return;
                }
                capturedColumn.Visibility = nextVisible ? Visibility.Visible : Visibility.Collapsed;
                PersistCurrentVisibility(table, settingsStore, tableKey, defaultVisibleKeys);
            };
            items.Add(item);
        }

        items.Add(new MenuFlyoutSeparator());

        var isDefault = visibleKeys.SetEquals(defaultVisibleKeys)
            && !(settingsStore.Current.TableVisibleColumns?.ContainsKey(tableKey) == true);
        var resetItem = new MenuFlyoutItem
        {
            Text = "По умолчанию",
            IsEnabled = !isDefault
        };
        resetItem.Click += (_, _) =>
        {
            foreach (var (column, key) in taggedColumns)
            {
                var desired = defaultVisibleKeys.Contains(key!) ? Visibility.Visible : Visibility.Collapsed;
                if (column.Visibility != desired)
                    column.Visibility = desired;
            }
            PersistCurrentVisibility(table, settingsStore, tableKey, defaultVisibleKeys);
        };
        items.Add(resetItem);
    }

    private static void PersistCurrentVisibility(
        TableView table,
        IAppSettingsStore settingsStore,
        string tableKey,
        IReadOnlySet<string> defaultVisibleKeys)
    {
        var visibleKeys = table.Columns
            .Where(static c => c.Visibility == Visibility.Visible)
            .Select(GetColumnKey)
            .Where(static k => k is not null)
            .Select(static k => k!)
            .ToArray();
        if (visibleKeys.Length == 0)
            return;

        var visibleSet = new HashSet<string>(visibleKeys, StringComparer.OrdinalIgnoreCase);
        var matchesDefault = visibleSet.SetEquals(defaultVisibleKeys);

        try
        {
            settingsStore.Update(settings =>
            {
                var next = new Dictionary<string, IReadOnlyList<string>>(
                    settings.TableVisibleColumns ?? new Dictionary<string, IReadOnlyList<string>>(),
                    StringComparer.OrdinalIgnoreCase);
                if (matchesDefault)
                    next.Remove(tableKey);
                else
                    next[tableKey] = visibleKeys;
                return settings with { TableVisibleColumns = next };
            });
        }
        catch (Exception ex)
        {
            App.Logger.Warning("TableColumns", $"Failed to persist visible columns for '{tableKey}': {ex.Message}");
        }
    }

    private static string? GetColumnKey(TableViewColumn column)
        => column.Tag is string raw && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : null;
}
