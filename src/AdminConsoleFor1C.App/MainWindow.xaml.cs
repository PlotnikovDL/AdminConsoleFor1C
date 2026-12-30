using System.ComponentModel;
using System.Runtime.InteropServices;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.App.Views;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using WinRT.Interop;

namespace AdminConsoleFor1C.App;

/// <summary>
/// The application window that hosts the administration shell.
/// </summary>
public sealed partial class MainWindow : Window, IDisposable
{
    private readonly IAppSettingsStore settingsStore = App.Services.GetRequiredService<IAppSettingsStore>();
    private readonly AppNavigationService navigationService = App.Services.GetRequiredService<AppNavigationService>();
    private readonly OverviewPageViewModel overviewViewModel = App.Services.GetRequiredService<OverviewPageViewModel>();
    private readonly WindowStatusIconUpdater statusIconUpdater = new();
    private WindowBounds? lastRestoredBounds;
    private bool lastIsMaximized;
    private bool isRestoringPlacement;

    public MainWindow()
    {
        InitializeComponent();

        Title = ApplicationVersion.WindowTitle;
        AppTitleBar.Title = ApplicationVersion.WindowTitle;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        statusIconUpdater.Apply(this, AppTitleBar, overviewViewModel.HealthLevel);

        ApplyTheme(settingsStore.Current.Theme);
        RestoreWindowPlacement(settingsStore.Current.WindowPlacement);

        settingsStore.SettingsChanged += SettingsStore_SettingsChanged;
        overviewViewModel.PropertyChanged += OverviewViewModel_PropertyChanged;
        AppWindow.Changed += AppWindow_Changed;
        Closed += MainWindow_Closed;

        RootFrame.Navigate(typeof(ShellPage));
    }

    private void OverviewViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (null or "" or nameof(OverviewPageViewModel.HealthLevel)))
            return;

        if (DispatcherQueue is { } dispatcher && !dispatcher.HasThreadAccess)
            dispatcher.TryEnqueue(() => statusIconUpdater.Apply(this, AppTitleBar, overviewViewModel.HealthLevel));
        else
            statusIconUpdater.Apply(this, AppTitleBar, overviewViewModel.HealthLevel);
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (RootFrame.Content is ShellPage shell)
            shell.HandlePreviewKeyDown(e);
    }

    private void SettingsStore_SettingsChanged(object? sender, AppSettings settings)
    {
        DispatcherQueue?.TryEnqueue(() => ApplyTheme(settings.Theme));
    }

    private void ApplyTheme(AppThemePreference preference)
    {
        RootGrid.RequestedTheme = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        try
        {
            AppWindow.TitleBar.PreferredTheme = preference switch
            {
                AppThemePreference.Light => TitleBarTheme.Light,
                AppThemePreference.Dark => TitleBarTheme.Dark,
                _ => TitleBarTheme.UseDefaultAppMode
            };
        }
        catch (Exception ex) when (ex is NotImplementedException or COMException)
        {
            App.Logger.Warning("MainWindow", $"TitleBar theme customization unsupported: {ex.Message}");
        }
    }

    private void RestoreWindowPlacement(WindowPlacementSettings? saved)
    {
        var scale = GetRasterizationScale();
        var (workAreas, primary) = GetDisplayWorkAreas();
        var resolved = AppSettings.ResolveWindowPlacement(saved, workAreas, primary, scale);

        isRestoringPlacement = true;
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                var minWidth = Math.Min(primary.Width, (int)Math.Round(AppSettings.MinWindowWidthDip * scale));
                var minHeight = Math.Min(primary.Height, (int)Math.Round(AppSettings.MinWindowHeightDip * scale));
                if (minWidth > 0) presenter.PreferredMinimumWidth = minWidth;
                if (minHeight > 0) presenter.PreferredMinimumHeight = minHeight;
            }

            AppWindow.MoveAndResize(new RectInt32(resolved.X, resolved.Y, resolved.Width, resolved.Height));
            lastRestoredBounds = new WindowBounds(resolved.X, resolved.Y, resolved.Width, resolved.Height);
            lastIsMaximized = resolved.IsMaximized;

            if (resolved.IsMaximized && AppWindow.Presenter is OverlappedPresenter maxPresenter)
                maxPresenter.Maximize();
        }
        finally
        {
            isRestoringPlacement = false;
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (isRestoringPlacement || (!args.DidPositionChange && !args.DidSizeChange && !args.DidPresenterChange))
            return;

        if (sender.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Minimized) return;

        lastIsMaximized = presenter.State == OverlappedPresenterState.Maximized;
        if (presenter.State == OverlappedPresenterState.Restored
            && sender.Size.Width > 0
            && sender.Size.Height > 0)
        {
            lastRestoredBounds = new WindowBounds(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
        }
    }

    public void Dispose()
        => statusIconUpdater.Dispose();

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        settingsStore.SettingsChanged -= SettingsStore_SettingsChanged;
        overviewViewModel.PropertyChanged -= OverviewViewModel_PropertyChanged;
        AppWindow.Changed -= AppWindow_Changed;
        Dispose();

        try
        {
            var placement = lastRestoredBounds is { } bounds
                ? new WindowPlacementSettings
                {
                    X = bounds.X,
                    Y = bounds.Y,
                    Width = bounds.Width,
                    Height = bounds.Height,
                    IsMaximized = lastIsMaximized
                }
                : settingsStore.Current.WindowPlacement;

            var lastTag = AdminConsoleSections.IsAvailable(navigationService.CurrentSection)
                ? AdminConsoleSections.ToTag(navigationService.CurrentSection)
                : AdminConsoleSections.OverviewTag;

            settingsStore.Update(s => s with
            {
                WindowPlacement = placement,
                LastSectionTag = lastTag
            });
        }
        catch (Exception ex)
        {
            App.Logger.Warning("MainWindow", $"Failed to persist window placement: {ex.Message}");
        }
    }

    private double GetRasterizationScale()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd != IntPtr.Zero)
            {
                var dpi = GetDpiForWindow(hwnd);
                if (dpi >= 48) return dpi / 96.0;
            }
        }
        catch (Exception ex)
        {
            App.Logger.Warning("MainWindow", $"Failed to query window DPI: {ex.Message}");
        }
        return 1.0;
    }

    private (IReadOnlyList<WindowBounds> Areas, WindowBounds Primary) GetDisplayWorkAreas()
    {
        var areas = new List<WindowBounds>();
        try
        {
            foreach (var display in DisplayArea.FindAll())
            {
                if (display is null) continue;
                var w = display.WorkArea;
                if (w.Width > 0 && w.Height > 0)
                    areas.Add(new WindowBounds(w.X, w.Y, w.Width, w.Height));
            }
        }
        catch (Exception ex)
        {
            App.Logger.Warning("MainWindow", $"Failed to enumerate display areas: {ex.Message}");
        }

        WindowBounds primary;
        try
        {
            var primaryDisplay = DisplayArea.Primary ?? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var w = primaryDisplay.WorkArea;
            primary = new WindowBounds(w.X, w.Y, w.Width, w.Height);
        }
        catch (Exception)
        {
            primary = areas.Count > 0
                ? areas[0]
                : new WindowBounds(0, 0, AppSettings.DefaultWindowWidthDip, AppSettings.DefaultWindowHeightDip);
        }

        if (areas.Count == 0)
            areas.Add(primary);

        return (areas, primary);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
