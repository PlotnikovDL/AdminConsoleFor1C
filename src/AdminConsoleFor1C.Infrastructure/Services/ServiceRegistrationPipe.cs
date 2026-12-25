using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Services;
using Microsoft.Win32.SafeHandles;

namespace AdminConsoleFor1C.Infrastructure.Services;

// Credentials exist only in the connected processes and an authenticated local pipe.
// Never put this payload in command-line arguments, result files, or log messages.
[SupportedOSPlatform("windows")]
public static class ServiceRegistrationPipe
{
    private const int MaximumPayloadLength = 128 * 1024;

    public static NamedPipeServerStream CreateServer(out string pipeName)
    {
        pipeName = $"AdminConsoleFor1C-Registration-{Guid.NewGuid():N}";
        var security = CreateRestrictedPipeSecurity();
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    internal static PipeSecurity CreateRestrictedPipeSecurity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return security;
    }

    internal static void ValidatePipeName(string pipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName)
            || pipeName.Any(static ch => char.IsControl(ch) || ch is '\\' or '/'))
        {
            throw new ArgumentException("Указано некорректное имя именованного канала.", nameof(pipeName));
        }
    }

    internal static void VerifyClientProcessId(SafePipeHandle handle, int expectedProcessId, string mismatchMessage)
    {
        if (!GetNamedPipeClientProcessId(handle, out var clientId))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (clientId != expectedProcessId)
            throw new InvalidOperationException(mismatchMessage);
    }

    internal static void VerifyServerProcessId(SafePipeHandle handle, int expectedProcessId, string mismatchMessage)
    {
        if (!GetNamedPipeServerProcessId(handle, out var serverId))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (serverId != expectedProcessId)
            throw new InvalidOperationException(mismatchMessage);
    }

    public static async Task SendAsync(NamedPipeServerStream pipe, int expectedWorkerId,
        OneCServiceRegistrationRequest request, string? password, CancellationToken cancellationToken)
        => await SendPayloadAsync(pipe, expectedWorkerId, new ServiceRegistrationPayload { Request = request, Password = password }, cancellationToken);

    public static async Task SendUpdateAsync(NamedPipeServerStream pipe, int expectedWorkerId,
        OneCServiceUpdateRequest request, string? password, CancellationToken cancellationToken)
        => await SendPayloadAsync(pipe, expectedWorkerId, new ServiceUpdatePayload { Request = request, Password = password }, cancellationToken);

    public static async Task SendTaskRegistrationAsync(NamedPipeServerStream pipe, int expectedWorkerId,
        BackupTaskRegistrationRequest request, string? password, CancellationToken cancellationToken)
        => await SendPayloadAsync(pipe, expectedWorkerId, new BackupTaskRegistrationPayload { Request = request, Password = password }, cancellationToken);

    private static async Task SendPayloadAsync<T>(NamedPipeServerStream pipe, int expectedWorkerId,
        T envelope, CancellationToken cancellationToken)
    {
        await pipe.WaitForConnectionAsync(cancellationToken);
        VerifyClientProcessId(pipe.SafePipeHandle, expectedWorkerId, "К каналу регистрации подключился неожиданный процесс.");

        var payload = JsonSerializer.SerializeToUtf8Bytes(envelope);
        try
        {
            if (payload.Length > MaximumPayloadLength)
                throw new InvalidOperationException("Параметры регистрации превышают допустимый размер.");
            var length = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
            await pipe.WriteAsync(length, cancellationToken);
            await pipe.WriteAsync(payload, cancellationToken);
            await pipe.FlushAsync(cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    public static Task<ServiceRegistrationPayload> ReceiveAsync(string pipeName, int expectedParentId,
        CancellationToken cancellationToken = default)
        => ReceivePayloadAsync<ServiceRegistrationPayload>(pipeName, expectedParentId, cancellationToken);

    public static Task<ServiceUpdatePayload> ReceiveUpdateAsync(string pipeName, int expectedParentId,
        CancellationToken cancellationToken = default)
        => ReceivePayloadAsync<ServiceUpdatePayload>(pipeName, expectedParentId, cancellationToken);

    public static Task<BackupTaskRegistrationPayload> ReceiveTaskRegistrationAsync(string pipeName, int expectedParentId,
        CancellationToken cancellationToken = default)
        => ReceivePayloadAsync<BackupTaskRegistrationPayload>(pipeName, expectedParentId, cancellationToken);

    private static async Task<T> ReceivePayloadAsync<T>(string pipeName, int expectedParentId,
        CancellationToken cancellationToken)
    {
        ValidatePipeName(pipeName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.In,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(timeout.Token);
        VerifyServerProcessId(pipe.SafePipeHandle, expectedParentId, "Источник параметров регистрации не совпадает с процессом приложения.");

        var lengthBytes = new byte[sizeof(int)];
        await pipe.ReadExactlyAsync(lengthBytes, timeout.Token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
        if (length is <= 0 or > MaximumPayloadLength)
            throw new InvalidOperationException("Некорректный размер параметров регистрации.");
        var payload = new byte[length];
        try
        {
            await pipe.ReadExactlyAsync(payload, timeout.Token);
            return JsonSerializer.Deserialize<T>(payload)
                ?? throw new InvalidOperationException("Не получены параметры регистрации.");
        }
        catch (JsonException)
        {
            // Avoid including fragments of a credential-bearing JSON payload in diagnostics.
            throw new InvalidOperationException("Не удалось прочитать параметры регистрации.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}

// A class deliberately avoids the credential-printing ToString generated for records.
public sealed class ServiceRegistrationPayload
{
    public required OneCServiceRegistrationRequest Request { get; init; }
    public string? Password { get; set; }
}

public sealed class ServiceUpdatePayload
{
    public required OneCServiceUpdateRequest Request { get; init; }
    public string? Password { get; set; }
}

public sealed class BackupTaskRegistrationPayload
{
    public required BackupTaskRegistrationRequest Request { get; init; }
    public string? Password { get; set; }
}
