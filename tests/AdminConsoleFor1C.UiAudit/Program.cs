using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using Axe.Windows.Automation;
using Axe.Windows.Automation.Data;

namespace AdminConsoleFor1C.UiAudit;

internal static class Program
{
    private static readonly Dictionary<string, string> SectionAutomationIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["agents"] = "AgentsNavigationItem",
        ["processes"] = "ProcessesNavigationItem",
        ["clusters"] = "ClustersNavigationItem",
        ["infobases"] = "InfobasesNavigationItem",
        ["backups"] = "BackupsNavigationItem",
        ["sessions"] = "SessionsNavigationItem",
        ["licenses"] = "LicensesNavigationItem",
        ["settings"] = "SettingsNavigationItem",
    };

    private static readonly HashSet<ControlType> InteractiveControlTypes =
    [
        ControlType.Button,
        ControlType.CheckBox,
        ControlType.ComboBox,
        ControlType.Edit,
        ControlType.Hyperlink,
        ControlType.MenuItem,
        ControlType.RadioButton,
        ControlType.TabItem,
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);

        if (!TryParseArgs(args, out var options, out var parseError))
        {
            Console.Error.WriteLine(parseError);
            Console.Error.WriteLine("Usage: AdminConsoleFor1C.UiAudit (--exe <path> | --pid <id>) --out <dir> [--sections agents,processes,...|current] [--settle-ms 900]");
            return 2;
        }

        Directory.CreateDirectory(options.OutputDirectory);
        var screenshotsDir = Path.Combine(options.OutputDirectory, "screenshots");
        var axeDir = Path.Combine(options.OutputDirectory, "axe");
        Directory.CreateDirectory(screenshotsDir);
        Directory.CreateDirectory(axeDir);

        var settingsBackup = !string.IsNullOrWhiteSpace(options.ExecutablePath)
            ? SettingsSnapshot.Capture()
            : null;

        Process? launchedProcess = null;
        try
        {
            int targetPid;
            if (options.ProcessId > 0)
            {
                targetPid = options.ProcessId;
            }
            else
            {
                var exeFullPath = Path.GetFullPath(options.ExecutablePath!);
                if (!File.Exists(exeFullPath))
                {
                    Console.Error.WriteLine($"Executable not found: {exeFullPath}");
                    return 2;
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = exeFullPath,
                    WorkingDirectory = Path.GetDirectoryName(exeFullPath)!,
                    UseShellExecute = false,
                };
                launchedProcess = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("Failed to start application process.");
                targetPid = launchedProcess.Id;
            }

            var hwnd = WaitForMainWindow(targetPid, launchedProcess, TimeSpan.FromSeconds(30));
            if (hwnd == IntPtr.Zero)
            {
                Console.Error.WriteLine($"Main window did not appear for PID {targetPid}.");
                return 3;
            }

            // Let initial WinUI layout and theme settle.
            Thread.Sleep(Math.Max(options.SettleMs, 1200));

            var axeConfigBuilder = Config.Builder
                .ForProcessId(targetPid)
                .WithOutputDirectory(axeDir)
                .WithOutputFileFormat(options.SaveA11yTest ? OutputFileFormat.A11yTest : OutputFileFormat.None);
            var scanner = ScannerFactory.CreateScanner(axeConfigBuilder.Build());

            var sectionReports = new List<SectionAuditReport>();
            foreach (var section in options.Sections)
            {
                var navigated = true;
                if (!string.Equals(section, "current", StringComparison.OrdinalIgnoreCase))
                {
                    navigated = TrySelectNavigationSection(hwnd, section);
                    Thread.Sleep(options.SettleMs);
                }

                var rect = GetWindowPhysicalRect(hwnd);
                var screenshotFile = Path.Combine(screenshotsDir, $"{section}.png");
                var screenshotSaved = CaptureWindowScreenshot(hwnd, screenshotFile);

                var axeErrors = RunAxeScan(scanner, section, hwnd, out var a11yTestPath);
                var (interactiveCount, uiaIssues) = RunUiaHeuristics(hwnd, rect);

                sectionReports.Add(new SectionAuditReport(
                    section,
                    navigated,
                    rect.Width,
                    rect.Height,
                    interactiveCount,
                    screenshotSaved ? $"screenshots/{section}.png" : null,
                    a11yTestPath,
                    axeErrors,
                    uiaIssues));

                Console.WriteLine($"[UI-AUDIT] {section}: navigated={navigated}, size={rect.Width}x{rect.Height}px, interactive={interactiveCount}, axeErrors={axeErrors.Count}, uiaNotes={uiaIssues.Count}");
            }

            var report = new UiAuditReport(
                DateTimeOffset.UtcNow.ToString("o"),
                targetPid,
                sectionReports.Sum(static s => s.AxeErrors.Count),
                sectionReports.Sum(static s => s.UiaIssues.Count),
                sectionReports);

            var utf8NoBom = new UTF8Encoding(false);
            var jsonPath = Path.Combine(options.OutputDirectory, "ui-audit-report.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, JsonOptions), utf8NoBom);

            var mdPath = Path.Combine(options.OutputDirectory, "ui-audit-report.md");
            File.WriteAllText(mdPath, BuildMarkdownReport(report), utf8NoBom);

            Console.WriteLine($"Live UI audit report written to: {mdPath}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Live UI audit failed: {ex}");
            return 1;
        }
        finally
        {
            if (launchedProcess is not null)
            {
                try
                {
                    if (!launchedProcess.HasExited)
                    {
                        launchedProcess.CloseMainWindow();
                        if (!launchedProcess.WaitForExit(5000))
                        {
                            launchedProcess.Kill(entireProcessTree: true);
                            launchedProcess.WaitForExit(3000);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[UI-AUDIT] Process cleanup note: {ex.Message}");
                }
                finally
                {
                    launchedProcess.Dispose();
                }
            }

            settingsBackup?.Restore();
        }
    }

    private static List<AxeErrorItem> RunAxeScan(IScanner scanner, string section, IntPtr hwnd, out string? a11yTestPath)
    {
        var items = new List<AxeErrorItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        a11yTestPath = null;

        var scanOutput = scanner.Scan(new ScanOptions(section, hwnd));
        foreach (var windowOutput in scanOutput.WindowScanOutputs)
        {
            if (!string.IsNullOrWhiteSpace(windowOutput.OutputFile.A11yTest))
            {
                a11yTestPath = windowOutput.OutputFile.A11yTest;
            }

            foreach (var err in windowOutput.Errors)
            {
                err.Element.Properties.TryGetValue("ControlType", out var controlType);
                err.Element.Properties.TryGetValue("Name", out var name);
                err.Element.Properties.TryGetValue("AutomationId", out var automationId);
                err.Element.Properties.TryGetValue("BoundingRectangle", out var bounds);

                var ruleId = err.Rule.ID.ToString();
                var key = $"{ruleId}|{controlType}|{automationId}|{bounds}|{name}";
                if (!seen.Add(key))
                {
                    continue;
                }

                items.Add(new AxeErrorItem(
                    ruleId,
                    err.Rule.Standard.ToString(),
                    err.Rule.Description ?? string.Empty,
                    err.Rule.HowToFix ?? string.Empty,
                    controlType ?? string.Empty,
                    name ?? string.Empty,
                    automationId ?? string.Empty,
                    bounds ?? string.Empty));
            }
        }

        return items;
    }

    private static (int InteractiveCount, List<UiaIssueItem> Issues) RunUiaHeuristics(IntPtr hwnd, NativeMethods.Rect windowRect)
    {
        var issues = new List<UiaIssueItem>();
        var interactiveCount = 0;

        AutomationElement? root;
        try
        {
            root = AutomationElement.FromHandle(hwnd);
        }
        catch
        {
            return (0, issues);
        }

        if (root is null)
        {
            return (0, issues);
        }

        var winLeft = windowRect.Left - 4;
        var winTop = windowRect.Top - 4;
        var winRight = windowRect.Right + 4;
        var winBottom = windowRect.Bottom + 4;

        var elements = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        foreach (AutomationElement el in elements)
        {
            try
            {
                var current = el.Current;
                if (!InteractiveControlTypes.Contains(current.ControlType))
                {
                    continue;
                }

                if (current.IsOffscreen || !current.IsEnabled)
                {
                    continue;
                }

                // Skip standard WinUI internal scrollbar/window chrome controls.
                var aid = current.AutomationId ?? string.Empty;
                var cls = current.ClassName ?? string.Empty;
                if (aid is "VerticalSmallDecrease" or "VerticalSmallIncrease" or "VerticalLargeDecrease" or "VerticalLargeIncrease"
                    or "HorizontalSmallDecrease" or "HorizontalSmallIncrease" or "HorizontalLargeDecrease" or "HorizontalLargeIncrease"
                    or "Minimize" or "Maximize" or "Close" or "DeleteButton" or "TogglePaneButton")
                {
                    continue;
                }

                interactiveCount++;
                var name = current.Name ?? string.Empty;
                var bounds = current.BoundingRectangle;

                if (string.IsNullOrWhiteSpace(name))
                {
                    issues.Add(new UiaIssueItem(
                        "UIA001",
                        current.ControlType.ProgrammaticName,
                        aid,
                        $"Visible enabled interactive control ({current.ControlType.ProgrammaticName}, AutomationId='{aid}', Class='{cls}') has no accessible Name."));
                }

                if (!bounds.IsEmpty && !double.IsInfinity(bounds.Width) && !double.IsInfinity(bounds.Height))
                {
                    if (bounds.Width > 0 && bounds.Height > 0 && (bounds.Width < 16 || bounds.Height < 16))
                    {
                        issues.Add(new UiaIssueItem(
                            "UIA002",
                            current.ControlType.ProgrammaticName,
                            aid,
                            $"Interactive control '{name}' (AutomationId='{aid}') has tiny bounding box {bounds.Width:0}x{bounds.Height:0}px."));
                    }

                    if (bounds.Right < winLeft || bounds.Left > winRight || bounds.Bottom < winTop || bounds.Top > winBottom)
                    {
                        issues.Add(new UiaIssueItem(
                            "UIA003",
                            current.ControlType.ProgrammaticName,
                            aid,
                            $"Interactive control '{name}' (AutomationId='{aid}') reports IsOffscreen=false but lies outside window bounds."));
                    }
                }
            }
            catch (ElementNotAvailableException ex)
            {
                Trace.WriteLine($"[UI-AUDIT] Transient UIA element skipped: {ex.Message}");
            }
        }

        return (interactiveCount, issues);
    }

    private static bool TrySelectNavigationSection(IntPtr hwnd, string section)
    {
        if (!SectionAutomationIds.TryGetValue(section, out var automationId))
        {
            return false;
        }

        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is null)
            {
                return false;
            }

            var target = root.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
            if (target is null)
            {
                return false;
            }

            if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selObj) && selObj is SelectionItemPattern sel)
            {
                sel.Select();
                return true;
            }

            if (target.TryGetCurrentPattern(InvokePattern.Pattern, out var invObj) && invObj is InvokePattern inv)
            {
                inv.Invoke();
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static IntPtr WaitForMainWindow(int pid, Process? process, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (process is not null)
            {
                process.Refresh();
                if (process.HasExited)
                {
                    throw new InvalidOperationException($"Application exited prematurely with code {process.ExitCode}.");
                }
            }

            var hwnd = NativeMethods.FindMainWindow((uint)pid);
            if (hwnd != IntPtr.Zero)
            {
                return hwnd;
            }

            Thread.Sleep(250);
        }

        return IntPtr.Zero;
    }

    private static NativeMethods.Rect GetWindowPhysicalRect(IntPtr hwnd)
    {
        var oldContext = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            NativeMethods.GetWindowRect(hwnd, out var rect);
            return rect;
        }
        finally
        {
            if (oldContext != IntPtr.Zero)
            {
                NativeMethods.SetThreadDpiAwarenessContext(oldContext);
            }
        }
    }

    private static bool CaptureWindowScreenshot(IntPtr hwnd, string outputPath)
    {
        var oldContext = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            if (!NativeMethods.GetWindowRect(hwnd, out var rect))
            {
                return false;
            }

            var width = rect.Width;
            var height = rect.Height;
            if (width <= 0 || height <= 0)
            {
                return false;
            }

            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            var hdc = graphics.GetHdc();
            bool captured;
            try
            {
                captured = NativeMethods.PrintWindow(hwnd, hdc, NativeMethods.PrintWindowRenderFullContent);
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }

            if (!captured)
            {
                return false;
            }

            bitmap.Save(outputPath, ImageFormat.Png);
            return true;
        }
        finally
        {
            if (oldContext != IntPtr.Zero)
            {
                NativeMethods.SetThreadDpiAwarenessContext(oldContext);
            }
        }
    }

    private static string BuildMarkdownReport(UiAuditReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Live UI & Accessibility Audit Report (Axe.Windows + UIA)");
        sb.AppendLine();
        sb.AppendLine($"- Generated (UTC): {report.GeneratedAtUtc}");
        sb.AppendLine($"- Process ID: `{report.ProcessId}`");
        sb.AppendLine($"- Total Axe.Windows Errors: **{report.TotalAxeErrors}**");
        sb.AppendLine($"- Total UIA Heuristic Notes: **{report.TotalUiaIssues}**");
        sb.AppendLine();
        sb.AppendLine("## Sections");
        sb.AppendLine();
        sb.AppendLine("| Section | Navigated | Window (px) | Interactive Controls | Axe.Windows Errors | UIA Notes | Screenshot |");
        sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | --- |");

        foreach (var s in report.Sections)
        {
            var shot = string.IsNullOrWhiteSpace(s.ScreenshotRelativePath) ? "-" : $"`{s.ScreenshotRelativePath}`";
            sb.AppendLine($"| `{s.Section}` | {(s.Navigated ? "Yes" : "No")} | {s.WindowWidthPx}x{s.WindowHeightPx} | {s.InteractiveControlCount} | {s.AxeErrors.Count} | {s.UiaIssues.Count} | {shot} |");
        }

        if (report.TotalAxeErrors > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Axe.Windows Findings");
            sb.AppendLine();
            sb.AppendLine("| Section | Rule | ControlType | Name / AutomationId | Description |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");

            foreach (var s in report.Sections)
            {
                foreach (var e in s.AxeErrors)
                {
                    var label = string.IsNullOrWhiteSpace(e.Name)
                        ? $"aid={e.AutomationId}"
                        : Truncate(e.Name, 90);
                    sb.AppendLine($"| `{s.Section}` | `{e.RuleId}` | `{e.ControlType}` | {EscapeMd(label)} | {EscapeMd(e.Description)} |");
                }
            }
        }

        if (report.TotalUiaIssues > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## UIA Heuristic Notes");
            sb.AppendLine();
            sb.AppendLine("| Section | Rule | ControlType | Details |");
            sb.AppendLine("| --- | --- | --- | --- |");

            foreach (var s in report.Sections)
            {
                foreach (var u in s.UiaIssues)
                {
                    sb.AppendLine($"| `{s.Section}` | `{u.RuleId}` | `{u.ControlType}` | {EscapeMd(u.Message)} |");
                }
            }
        }

        return sb.ToString();
    }

    private static string EscapeMd(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..maxLength]}... (len={value.Length})";

    private static bool TryParseArgs(string[] args, out AuditOptions options, out string error)
    {
        string? exe = null;
        var pid = 0;
        string? outDir = null;
        string? sectionsCsv = null;
        var settleMs = 900;
        var saveA11yTest = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--exe" when i + 1 < args.Length:
                    exe = args[++i];
                    break;
                case "--pid" when i + 1 < args.Length && int.TryParse(args[++i], out var parsedPid):
                    pid = parsedPid;
                    break;
                case "--out" when i + 1 < args.Length:
                    outDir = args[++i];
                    break;
                case "--sections" when i + 1 < args.Length:
                    sectionsCsv = args[++i];
                    break;
                case "--settle-ms" when i + 1 < args.Length && int.TryParse(args[++i], out var parsedMs):
                    settleMs = Math.Clamp(parsedMs, 200, 15000);
                    break;
                case "--save-a11ytest":
                    saveA11yTest = true;
                    break;
                default:
                    options = default!;
                    error = $"Unknown or incomplete argument: {args[i]}";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(exe) && pid <= 0)
        {
            options = default!;
            error = "Either --exe or --pid must be specified.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(outDir))
        {
            options = default!;
            error = "--out <directory> is required.";
            return false;
        }

        var sections = string.IsNullOrWhiteSpace(sectionsCsv)
            ? SectionAutomationIds.Keys.ToArray()
            : sectionsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        options = new AuditOptions(exe, pid, Path.GetFullPath(outDir), sections, settleMs, saveA11yTest);
        error = string.Empty;
        return true;
    }

    private sealed record AuditOptions(
        string? ExecutablePath,
        int ProcessId,
        string OutputDirectory,
        string[] Sections,
        int SettleMs,
        bool SaveA11yTest);

    private sealed record UiAuditReport(
        string GeneratedAtUtc,
        int ProcessId,
        int TotalAxeErrors,
        int TotalUiaIssues,
        List<SectionAuditReport> Sections);

    private sealed record SectionAuditReport(
        string Section,
        bool Navigated,
        int WindowWidthPx,
        int WindowHeightPx,
        int InteractiveControlCount,
        string? ScreenshotRelativePath,
        string? A11yTestPath,
        List<AxeErrorItem> AxeErrors,
        List<UiaIssueItem> UiaIssues);

    private sealed record AxeErrorItem(
        string RuleId,
        string Standard,
        string Description,
        string HowToFix,
        string ControlType,
        string Name,
        string AutomationId,
        string BoundingRectangle);

    private sealed record UiaIssueItem(
        string RuleId,
        string ControlType,
        string AutomationId,
        string Message);

    private sealed class SettingsSnapshot
    {
        private readonly string path;
        private readonly bool existed;
        private readonly byte[]? content;

        private SettingsSnapshot(string path, bool existed, byte[]? content)
        {
            this.path = path;
            this.existed = existed;
            this.content = content;
        }

        public static SettingsSnapshot Capture()
        {
            var settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AdminConsoleFor1C",
                "settings.json");

            if (File.Exists(settingsPath))
            {
                return new SettingsSnapshot(settingsPath, true, File.ReadAllBytes(settingsPath));
            }

            return new SettingsSnapshot(settingsPath, false, null);
        }

        public void Restore()
        {
            try
            {
                if (existed && content is not null)
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    File.WriteAllBytes(path, content);
                }
                else if (!existed && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[UI-AUDIT] Failed to restore settings snapshot: {ex.Message}");
            }
        }
    }

    private static class NativeMethods
    {
        public const uint PrintWindowRenderFullContent = 2;
        public static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

        [DllImport("user32.dll")]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        [DllImport("user32.dll")]
        public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        public static IntPtr FindMainWindow(uint targetProcessId)
        {
            var found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == targetProcessId && IsWindowVisible(hwnd) && GetWindowRect(hwnd, out var rect) && rect.Width > 400 && rect.Height > 200)
                {
                    found = hwnd;
                    return false;
                }

                return true;
            }, IntPtr.Zero);
            return found;
        }
    }
}
