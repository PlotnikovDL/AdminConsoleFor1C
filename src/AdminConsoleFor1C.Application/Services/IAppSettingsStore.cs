using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Application.Services;

public interface IAppSettingsStore
{
    AppSettings Current { get; }
    string SettingsFilePath { get; }
    string? LastLoadWarning { get; }

    event EventHandler<AppSettings>? SettingsChanged;

    AppSettings Load();
    void Save(AppSettings settings);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
    AppSettings Update(Func<AppSettings, AppSettings> updater);
    void ClearLoadWarning();
}
