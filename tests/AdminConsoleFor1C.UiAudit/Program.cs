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
        ["overview"] = "OverviewNavigationItem",
        ["agents"] = "AgentsNavigationItem",
        ["processes"] = "ProcessesNavigationItem",
        ["clusters"] = "ClustersNavigationItem",
        ["infobases"] = "InfobasesNavigationItem",
        ["backups"] = "BackupsNavigationItem",
        ["sessions"] = "SessionsNavigationItem",
        ["licenses"] = "LicensesNavigationItem",
        ["settings"] = "SettingsNavigationItem",
    };

    private static readonly Dictionary<string, string> SectionDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["overview"] = "Обзор",
        ["agents"] = "Службы",
        ["processes"] = "Процессы",
        ["clusters"] = "Кластеры",
        ["infobases"] = "Информационные базы",
        ["backups"] = "Резервные копии",
        ["sessions"] = "Сеансы",
        ["licenses"] = "Лицензии",
        ["settings"] = "Настройки",
    };

    private static readonly Dictionary<string, string> SubTabAutomationIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["backups:jobs"] = "BackupsJobsTab",
        ["backups:bases"] = "BackupsBasesTab",
        ["backups:history"] = "BackupsHistoryTab",
        ["backups:settings"] = "BackupsSettingsTab",
        ["licenses:available"] = "LicensesAvailableTab",
        ["licenses:occupied"] = "LicensesOccupiedTab",
    };

    private const int DefaultExeAuditWidthDip = 1440;
    private const int DefaultExeAuditHeightDip = 900;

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

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);

        if (!TryParseArgs(args, out var options, out var parseError))
        {
            Console.Error.WriteLine(parseError);
            Console.Error.WriteLine("Usage: AdminConsoleFor1C.UiAudit (--exe <path> | --pid <id>) --out <dir> [--sections agents,processes,...|current] [--settle-ms 900] [--width-dip 1440 --height-dip 900]");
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

            var hwnd = await WaitForMainWindowAsync(targetPid, launchedProcess, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            if (hwnd == IntPtr.Zero)
            {
                Console.Error.WriteLine($"Main window did not appear for PID {targetPid}.");
                return 3;
            }

            // Let initial WinUI layout and theme settle.
            await PauseForUiSettleAsync(Math.Max(options.SettleMs, 1200)).ConfigureAwait(false);

            var targetWidthDip = options.WidthDip ?? (!string.IsNullOrWhiteSpace(options.ExecutablePath) ? DefaultExeAuditWidthDip : 0);
            var targetHeightDip = options.HeightDip ?? (!string.IsNullOrWhiteSpace(options.ExecutablePath) ? DefaultExeAuditHeightDip : 0);
            if (targetWidthDip > 0 && targetHeightDip > 0)
            {
                await ResizeWindowToDipAsync(hwnd, targetWidthDip, targetHeightDip).ConfigureAwait(false);
            }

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
                    navigated = await TrySelectNavigationSectionAsync(hwnd, section, options.SettleMs).ConfigureAwait(false);
                    await PauseForUiSettleAsync(options.SettleMs).ConfigureAwait(false);
                }

                var rect = GetWindowPhysicalRect(hwnd);
                var safeFileName = SanitizeSectionFileName(section);
                var screenshotFile = Path.Combine(screenshotsDir, $"{safeFileName}.png");
                var screenshotSaved = CaptureWindowScreenshot(hwnd, screenshotFile);

                var axeErrors = RunAxeScan(scanner, safeFileName, hwnd, out var a11yTestPath);
                var (interactiveCount, uiaIssues) = RunUiaHeuristics(hwnd, rect);

                sectionReports.Add(new SectionAuditReport(
                    section,
                    navigated,
                    rect.Width,
                    rect.Height,
                    interactiveCount,
                    screenshotSaved ? $"screenshots/{safeFileName}.png" : null,
                    a11yTestPath,
                    axeErrors,
                    uiaIssues));

                Console.WriteLine($"[UI-AUDIT] {section}: navigated={navigated}, size={rect.Width}x{rect.Height}px, interactive={interactiveCount}, axeErrors={axeErrors.Count}, uiaNotes={uiaIssues.Count}");
            }

            var failedNavigations = sectionReports.Count(static s => !s.Navigated);
            var report = new UiAuditReport(
                DateTimeOffset.UtcNow.ToString("o"),
                targetPid,
                failedNavigations,
                sectionReports.Sum(static s => s.AxeErrors.Count),
                sectionReports.Sum(static s => s.UiaIssues.Count),
                sectionReports);

            var utf8NoBom = new UTF8Encoding(false);
            var jsonPath = Path.Combine(options.OutputDirectory, "ui-audit-report.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, JsonOptions), utf8NoBom);

            var mdPath = Path.Combine(options.OutputDirectory, "ui-audit-report.md");
            File.WriteAllText(mdPath, BuildMarkdownReport(report), utf8NoBom);

            Console.WriteLine($"Live UI audit report written to: {mdPath}");
            if (failedNavigations > 0)
            {
                Console.Error.WriteLine($"Navigation failed for {failedNavigations} section(s).");
                return 4;
            }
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

    private static async Task<bool> TrySelectNavigationSectionAsync(IntPtr hwnd, string sectionToken, int settleMs)
    {
        var colonIndex = sectionToken.IndexOf(':');
        var baseSection = colonIndex >= 0 ? sectionToken[..colonIndex] : sectionToken;
        var subTab = colonIndex >= 0 ? sectionToken[(colonIndex + 1)..] : null;

        if (!SectionAutomationIds.TryGetValue(baseSection, out var automationId))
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

            var target = FindNavigationItem(root, baseSection, automationId);
            if (target is null)
            {
                // In Minimal NavigationView mode (e.g. compact 800x600 DIP window), open the hamburger pane first.
                var togglePane = FindElementByAutomationId(root, "TogglePaneButton");
                if (togglePane is not null && TryInvokeOrToggle(togglePane))
                {
                    await PauseForUiSettleAsync(350).ConfigureAwait(false);
                    target = FindNavigationItem(root, baseSection, automationId);
                }
            }

            if (target is null || !TrySelectOrInvoke(target))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(subTab))
            {
                return true;
            }

            var subKey = $"{baseSection}:{subTab}";
            if (!SubTabAutomationIds.TryGetValue(subKey, out var subTabAutomationId))
            {
                return false;
            }

            await PauseForUiSettleAsync(Math.Max(350, settleMs / 2)).ConfigureAwait(false);
            var refreshedRoot = AutomationElement.FromHandle(hwnd);
            if (refreshedRoot is null)
            {
                return false;
            }

            var tabElement = FindElementByAutomationId(refreshedRoot, subTabAutomationId);
            if (tabElement is null)
            {
                await PauseForUiSettleAsync(350).ConfigureAwait(false);
                tabElement = FindElementByAutomationId(refreshedRoot, subTabAutomationId);
            }

            return tabElement is not null && TrySelectOrInvoke(tabElement);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[UI-AUDIT] Navigation error for '{sectionToken}': {ex.Message}");
            return false;
        }
    }

    private static AutomationElement? FindNavigationItem(AutomationElement root, string baseSection, string automationId)
    {
        var byId = FindElementByAutomationId(root, automationId);
        if (byId is not null)
        {
            return byId;
        }

        if (SectionDisplayNames.TryGetValue(baseSection, out var displayName))
        {
            return root.FindFirst(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, displayName),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)));
        }

        return null;
    }

    private static AutomationElement? FindElementByAutomationId(AutomationElement root, string automationId) =>
        root.FindFirst(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));

    private static bool TrySelectOrInvoke(AutomationElement target)
    {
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

        if (target.TryGetCurrentPattern(TogglePattern.Pattern, out var togObj) && togObj is TogglePattern tog)
        {
            tog.Toggle();
            return true;
        }

        return false;
    }

    private static bool TryInvokeOrToggle(AutomationElement target)
    {
        if (target.TryGetCurrentPattern(InvokePattern.Pattern, out var invObj) && invObj is InvokePattern inv)
        {
            inv.Invoke();
            return true;
        }

        if (target.TryGetCurrentPattern(TogglePattern.Pattern, out var togObj) && togObj is TogglePattern tog)
        {
            tog.Toggle();
            return true;
        }

        return false;
    }

    private static string SanitizeSectionFileName(string section) =>
        section.Replace(':', '-').Replace('/', '-').Replace('\\', '-');

    private static async Task ResizeWindowToDipAsync(IntPtr hwnd, int widthDip, int heightDip)
    {
        var wasMaximized = false;
        var oldContext = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            if (NativeMethods.IsZoomed(hwnd))
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
                wasMaximized = true;
            }
        }
        finally
        {
            if (oldContext != IntPtr.Zero)
            {
                NativeMethods.SetThreadDpiAwarenessContext(oldContext);
            }
        }

        if (wasMaximized)
        {
            await PauseForUiSettleAsync(200).ConfigureAwait(false);
        }

        oldContext = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            var dpi = NativeMethods.GetDpiForWindow(hwnd);
            var scale = dpi >= 48 ? dpi / 96.0 : 1.0;

            var workArea = NativeMethods.GetMonitorWorkArea(hwnd);
            var targetWidth = (int)Math.Round(widthDip * scale);
            var targetHeight = (int)Math.Round(heightDip * scale);
            if (workArea.Width > 0 && workArea.Height > 0)
            {
                targetWidth = Math.Min(targetWidth, workArea.Width);
                targetHeight = Math.Min(targetHeight, workArea.Height);
            }

            var x = workArea.Width > 0 ? workArea.Left + Math.Max(0, (workArea.Width - targetWidth) / 2) : 0;
            var y = workArea.Height > 0 ? workArea.Top + Math.Max(0, (workArea.Height - targetHeight) / 2) : 0;

            NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                x,
                y,
                targetWidth,
                targetHeight,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }
        finally
        {
            if (oldContext != IntPtr.Zero)
            {
                NativeMethods.SetThreadDpiAwarenessContext(oldContext);
            }
        }

        await PauseForUiSettleAsync(450).ConfigureAwait(false);
    }

    private static async Task PauseForUiSettleAsync(int milliseconds)
    {
        using var gate = new SemaphoreSlim(0, 1);
        await gate.WaitAsync(milliseconds).ConfigureAwait(false);
    }

    private static async Task<IntPtr> WaitForMainWindowAsync(int pid, Process? process, TimeSpan timeout)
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

            await PauseForUiSettleAsync(250).ConfigureAwait(false);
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
        sb.AppendLine($"- Navigation Failures: **{report.TotalNavigationFailures}**");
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
        int? widthDip = null;
        int? heightDip = null;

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
                case "--width-dip" when i + 1 < args.Length && int.TryParse(args[++i], out var parsedW):
                    widthDip = Math.Clamp(parsedW, 640, 3840);
                    break;
                case "--height-dip" when i + 1 < args.Length && int.TryParse(args[++i], out var parsedH):
                    heightDip = Math.Clamp(parsedH, 480, 2160);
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

        options = new AuditOptions(exe, pid, Path.GetFullPath(outDir), sections, settleMs, saveA11yTest, widthDip, heightDip);
        error = string.Empty;
        return true;
    }

    private sealed record AuditOptions(
        string? ExecutablePath,
        int ProcessId,
        string OutputDirectory,
        string[] Sections,
        int SettleMs,
        bool SaveA11yTest,
        int? WidthDip,
        int? HeightDip);

    private sealed record UiAuditReport(
        string GeneratedAtUtc,
        int ProcessId,
        int TotalNavigationFailures,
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
        public const uint SwpNoZOrder = 0x0004;
        public const uint SwpNoActivate = 0x0010;
        public const int SwRestore = 9;
        private const uint MonitorDefaultToNearest = 2;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr hwndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

        [DllImport("user32.dll")]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        [DllImport("user32.dll")]
        public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        public static Rect GetMonitorWorkArea(IntPtr hwnd)
        {
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    return info.Work;
                }
            }

            return default;
        }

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
