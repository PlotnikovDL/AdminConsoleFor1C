using System.Runtime.InteropServices;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WinRT.Interop;

namespace AdminConsoleFor1C.App;

// Keeps TitleBar icon, AppWindow icon and Windows 11 Taskbar overlay badge in sync with Overview health state.
internal sealed class WindowStatusIconUpdater : IDisposable
{
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;

    private OverviewHealthLevel? lastAppliedLevel;
    private ITaskbarList3? taskbarList;
    private bool taskbarInitAttempted;
    private IntPtr cachedWarningOverlay;
    private IntPtr cachedCriticalOverlay;
    private bool disposed;

    public void Apply(Window window, TitleBar titleBar, OverviewHealthLevel level)
    {
        if (disposed || lastAppliedLevel == level)
            return;

        lastAppliedLevel = level;

        var titleAsset = level switch
        {
            OverviewHealthLevel.Critical => "ms-appx:///Assets/StatusHero-Critical.png",
            OverviewHealthLevel.Warning => "ms-appx:///Assets/StatusHero-Warning.png",
            _ => "ms-appx:///Assets/StatusHero-Ok.png"
        };

        try
        {
            titleBar.IconSource = new ImageIconSource { ImageSource = new BitmapImage(new Uri(titleAsset)) };
        }
        catch (Exception ex)
        {
            App.Logger.Warning("WindowStatusIcon", $"Failed to update TitleBar icon: {ex.Message}");
        }

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icoPath))
        {
            try
            {
                window.AppWindow.SetIcon(icoPath);
            }
            catch (Exception ex)
            {
                App.Logger.Warning("WindowStatusIcon", $"Failed to update AppWindow icon: {ex.Message}");
            }
        }

        ApplyTaskbarOverlay(window, level);
    }

    private void ApplyTaskbarOverlay(Window window, OverviewHealthLevel level)
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(window);
            if (hwnd == IntPtr.Zero)
                return;

            var list = EnsureTaskbarList();
            if (list is null)
                return;

            if (level == OverviewHealthLevel.Healthy)
            {
                list.SetOverlayIcon(hwnd, IntPtr.Zero, string.Empty);
                return;
            }

            var dpi = GetDpiForWindow(hwnd);
            var scale = dpi >= 48 ? dpi / 96.0 : 1.0;
            var iconSize = Math.Clamp((int)Math.Round(16 * scale), 16, 48);

            IntPtr overlayHandle;
            string description;
            if (level == OverviewHealthLevel.Critical)
            {
                if (cachedCriticalOverlay == IntPtr.Zero)
                    cachedCriticalOverlay = LoadOverlayIcon("Overlay-Critical.ico", iconSize);
                overlayHandle = cachedCriticalOverlay;
                description = "Требуется внимание: обнаружены ошибки";
            }
            else
            {
                if (cachedWarningOverlay == IntPtr.Zero)
                    cachedWarningOverlay = LoadOverlayIcon("Overlay-Warning.ico", iconSize);
                overlayHandle = cachedWarningOverlay;
                description = "Есть предупреждения";
            }

            if (overlayHandle != IntPtr.Zero)
                list.SetOverlayIcon(hwnd, overlayHandle, description);
        }
        catch (Exception ex)
        {
            App.Logger.Warning("WindowStatusIcon", $"Failed to update taskbar overlay icon: {ex.Message}");
        }
    }

    private ITaskbarList3? EnsureTaskbarList()
    {
        if (taskbarInitAttempted)
            return taskbarList;

        taskbarInitAttempted = true;
        try
        {
            var clsid = new Guid("56FDF344-FD6D-11d0-958A-006097C9A090");
            var type = Type.GetTypeFromCLSID(clsid);
            if (type is not null && Activator.CreateInstance(type) is ITaskbarList3 instance)
            {
                instance.HrInit();
                taskbarList = instance;
            }
        }
        catch (Exception ex)
        {
            App.Logger.Warning("WindowStatusIcon", $"ITaskbarList3 unavailable: {ex.Message}");
        }

        return taskbarList;
    }

    private static IntPtr LoadOverlayIcon(string fileName, int size)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
        if (!File.Exists(path))
            return IntPtr.Zero;

        return LoadImageW(IntPtr.Zero, path, ImageIcon, size, size, LrLoadFromFile);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        if (cachedWarningOverlay != IntPtr.Zero)
        {
            _ = DestroyIcon(cachedWarningOverlay);
            cachedWarningOverlay = IntPtr.Zero;
        }
        if (cachedCriticalOverlay != IntPtr.Zero)
        {
            _ = DestroyIcon(cachedCriticalOverlay);
            cachedCriticalOverlay = IntPtr.Zero;
        }
        if (taskbarList is not null)
        {
            try
            {
                Marshal.FinalReleaseComObject(taskbarList);
            }
            catch (Exception ex)
            {
                App.Logger.Warning("WindowStatusIcon", $"COM release note: {ex.Message}");
            }
            taskbarList = null;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [ComImport]
    [Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
        void SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
        void SetProgressState(IntPtr hwnd, int tbpFlags);
        void RegisterTab(IntPtr hwndTab, IntPtr hwndMDI);
        void UnregisterTab(IntPtr hwndTab);
        void SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);
        void SetTabActive(IntPtr hwndTab, IntPtr hwndMDI, uint dwReserved);
        void ThumbBarAddButtons(IntPtr hwnd, uint cButtons, IntPtr pButtons);
        void ThumbBarUpdateButtons(IntPtr hwnd, uint cButtons, IntPtr pButtons);
        void ThumbBarSetImageList(IntPtr hwnd, IntPtr himl);
        void SetOverlayIcon(IntPtr hwnd, IntPtr hIcon, [MarshalAs(UnmanagedType.LPWStr)] string pszDescription);
        void SetThumbnailTooltip(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string pszTip);
        void SetThumbnailClip(IntPtr hwnd, IntPtr prcClip);
    }
}
