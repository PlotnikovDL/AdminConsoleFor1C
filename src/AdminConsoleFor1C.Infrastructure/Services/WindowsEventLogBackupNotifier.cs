using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Backups;
using Microsoft.Win32;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogBackupNotifier : IBackupEventLogService
{
    private const string EventSourceRegistrySubKey =
        @"SYSTEM\CurrentControlSet\Services\EventLog\Application\" + BackupEventLogFormatter.EventSourceName;
    private const string EventMessageFilePath = @"%SystemRoot%\System32\EventCreate.exe";
    private const int EventTypesSupported = 7; // Error (1) | Warning (2) | Information (4)

    private const ushort EventLogErrorType = 0x0001;
    private const ushort EventLogWarningType = 0x0002;
    private const ushort EventLogInformationType = 0x0004;

    private readonly Func<CancellationToken, Task>? elevatedRegisterAction;

    public WindowsEventLogBackupNotifier(Func<CancellationToken, Task>? elevatedRegisterAction = null)
    {
        this.elevatedRegisterAction = elevatedRegisterAction;
    }

    public bool IsSourceRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(EventSourceRegistrySubKey, writable: false);
            return key is not null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public async Task EnsureSourceRegisteredAsync(CancellationToken cancellationToken = default)
    {
        if (IsSourceRegistered())
            return;

        try
        {
            RegisterSourceDirect();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (elevatedRegisterAction is not null)
            {
                await elevatedRegisterAction(cancellationToken).ConfigureAwait(false);
                return;
            }
            throw new UnauthorizedAccessException(
                "Для регистрации источника «AdminConsoleFor1C» в Журнале событий Windows требуются права администратора.",
                ex);
        }
    }

    public static void RegisterSourceDirect()
    {
        using var key = Registry.LocalMachine.CreateSubKey(EventSourceRegistrySubKey, writable: true)
            ?? throw new UnauthorizedAccessException("Не удалось создать ключ источника в Журнале событий Windows.");
        key.SetValue("EventMessageFile", EventMessageFilePath, RegistryValueKind.ExpandString);
        key.SetValue("TypesSupported", EventTypesSupported, RegistryValueKind.DWord);
    }

    public BackupEventLogWriteResult WriteRunResult(BackupHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var (eventId, severity, message) = BackupEventLogFormatter.Format(entry);
        return WriteRaw(eventId, severity, message);
    }

    public BackupEventLogWriteResult WriteTestEntry()
    {
        var message = $"Тестовая запись из «Центра администрирования 1С» (AdminConsoleFor1C). Время: {DateTimeOffset.Now:dd.MM.yyyy HH:mm:ss}.";
        return WriteRaw(BackupEventLogFormatter.TestEventId, BackupEventLogSeverity.Information, message);
    }

    private BackupEventLogWriteResult WriteRaw(int eventId, BackupEventLogSeverity severity, string message)
    {
        var registered = IsSourceRegistered();
        var source = registered ? BackupEventLogFormatter.EventSourceName : BackupEventLogFormatter.FallbackEventSourceName;
        var payload = registered ? message : $"[{BackupEventLogFormatter.EventSourceName}] {message}";
        var warning = registered
            ? null
            : "Источник AdminConsoleFor1C не зарегистрирован в реестре - запись выполнена через общий источник Application.";

        var eventType = severity switch
        {
            BackupEventLogSeverity.Error => EventLogErrorType,
            BackupEventLogSeverity.Warning => EventLogWarningType,
            _ => EventLogInformationType
        };

        var handle = RegisterEventSourceW(null, source);
        if (handle == IntPtr.Zero)
        {
            var err = new Win32Exception(Marshal.GetLastWin32Error());
            return new BackupEventLogWriteResult(false, source, eventId, $"Не удалось открыть Журнал событий Windows: {err.Message}");
        }

        try
        {
            string[] strings = [payload];
            var ok = ReportEventW(
                handle,
                eventType,
                wCategory: 0,
                dwEventID: (uint)eventId,
                lpUserSid: IntPtr.Zero,
                wNumStrings: 1,
                dwDataSize: 0,
                lpStrings: strings,
                lpRawData: IntPtr.Zero);

            if (!ok)
            {
                var err = new Win32Exception(Marshal.GetLastWin32Error());
                return new BackupEventLogWriteResult(false, source, eventId, $"Не удалось записать событие в Журнал событий Windows: {err.Message}");
            }

            return new BackupEventLogWriteResult(true, source, eventId, warning);
        }
        finally
        {
            DeregisterEventSource(handle);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterEventSourceW(string? lpUNCServerName, string lpSourceName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeregisterEventSource(IntPtr hEventLog);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReportEventW(
        IntPtr hEventLog,
        ushort wType,
        ushort wCategory,
        uint dwEventID,
        IntPtr lpUserSid,
        ushort wNumStrings,
        uint dwDataSize,
        string[] lpStrings,
        IntPtr lpRawData);
}
