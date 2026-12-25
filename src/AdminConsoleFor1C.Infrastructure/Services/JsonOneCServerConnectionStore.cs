using System.Text.Json;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class JsonOneCServerConnectionStore(string path, Action<string>? onWarning = null) : IOneCServerConnectionStore
{
    private bool hadSkippedProfilesOnLoad;

    public IReadOnlyList<string> LastLoadWarnings { get; private set; } = [];

    public async Task<IReadOnlyList<OneCServerConnectionProfile>> LoadAsync(CancellationToken cancellationToken = default)
    {
        LastLoadWarnings = [];
        hadSkippedProfilesOnLoad = false;
        if (!File.Exists(path)) return [];

        var json = await File.ReadAllTextAsync(path, cancellationToken);
        var root = JsonSerializer.Deserialize<JsonElement>(json);
        if (root.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Не удалось прочитать сохранённые подключения.");

        var profiles = new List<OneCServerConnectionProfile>();
        var seenIds = new HashSet<Guid>();
        var warnings = new List<string>();
        var index = 0;

        foreach (var element in root.EnumerateArray())
        {
            index++;
            try
            {
                var profile = element.Deserialize<OneCServerConnectionProfile>();
                if (profile is null)
                {
                    AddWarning(warnings, $"Пропущена пустая запись подключения #{index}.");
                    continue;
                }

                profile.Validate();
                if (!seenIds.Add(profile.Id))
                {
                    AddWarning(warnings, $"Пропущено подключение #{index} («{profile.Name}»): повторяющийся идентификатор {profile.Id}.");
                    continue;
                }

                profiles.Add(profile);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or ArgumentException)
            {
                AddWarning(warnings, $"Пропущено некорректное подключение #{index}: {exception.Message}");
            }
        }

        LastLoadWarnings = warnings;
        hadSkippedProfilesOnLoad = warnings.Count > 0;
        return profiles;
    }

    private static readonly JsonSerializerOptions WriteIndentedOptions = new() { WriteIndented = true };

    public async Task SaveAsync(IReadOnlyList<OneCServerConnectionProfile> profiles, CancellationToken cancellationToken = default)
    {
        foreach (var profile in profiles) profile.Validate();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(profiles, WriteIndentedOptions), cancellationToken);
            if (hadSkippedProfilesOnLoad && File.Exists(path))
            {
                try { File.Copy(path, path + ".bak", overwrite: true); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    NotifyWarning($"Не удалось создать резервную копию файла подключений: {exception.Message}");
                }
            }

            File.Move(temporary, path, overwrite: true);
            hadSkippedProfilesOnLoad = false;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void AddWarning(List<string> warnings, string message)
    {
        warnings.Add(message);
        NotifyWarning(message);
    }

    private void NotifyWarning(string message)
    {
        try { onWarning?.Invoke(message); }
        catch (Exception) { }
    }
}
