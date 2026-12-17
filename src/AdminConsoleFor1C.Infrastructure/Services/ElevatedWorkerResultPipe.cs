using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text.Json;

namespace AdminConsoleFor1C.Infrastructure.Services;

// Results cross the elevation boundary through an authenticated local pipe instead of a user-writable file.
[SupportedOSPlatform("windows")]
public static class ElevatedWorkerResultPipe
{
    public const int MaximumPayloadLength = 128 * 1024;
    private static readonly TimeSpan DefaultSendTimeout = TimeSpan.FromSeconds(30);

    public static NamedPipeServerStream CreateServer(out string pipeName)
    {
        pipeName = $"AdminConsoleFor1C-Result-{Guid.NewGuid():N}";
        var security = ServiceRegistrationPipe.CreateRestrictedPipeSecurity();
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    public static async Task<ElevatedWorkerCommandResult> ReceiveAsync(
        NamedPipeServerStream pipe,
        int expectedWorkerId,
        CancellationToken cancellationToken)
    {
        await pipe.WaitForConnectionAsync(cancellationToken);
        ServiceRegistrationPipe.VerifyClientProcessId(
            pipe.SafePipeHandle,
            expectedWorkerId,
            "К каналу результата повышенного действия подключился неожиданный процесс.");

        var lengthBytes = new byte[sizeof(int)];
        await pipe.ReadExactlyAsync(lengthBytes, cancellationToken);
        var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
        if (length is <= 0 or > MaximumPayloadLength)
        {
            throw new InvalidOperationException("Некорректный размер результата повышенного действия.");
        }

        var payload = new byte[length];
        await pipe.ReadExactlyAsync(payload, cancellationToken);
        return JsonSerializer.Deserialize<ElevatedWorkerCommandResult>(payload)
            ?? throw new InvalidOperationException("Elevated worker вернул пустой результат действия.");
    }

    public static async Task SendAsync(
        string pipeName,
        int expectedParentId,
        ElevatedWorkerCommandResult result,
        CancellationToken cancellationToken = default)
    {
        ServiceRegistrationPipe.ValidatePipeName(pipeName);
        if (expectedParentId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedParentId), "Не указан идентификатор родительского процесса.");
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(result);
        if (payload.Length > MaximumPayloadLength)
        {
            throw new InvalidOperationException("Результат повышенного действия превышает допустимый размер.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DefaultSendTimeout);

        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out,
            PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(timeout.Token);
        ServiceRegistrationPipe.VerifyServerProcessId(
            pipe.SafePipeHandle,
            expectedParentId,
            "Получатель результата повышенного действия не совпадает с процессом приложения.");

        var length = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        await pipe.WriteAsync(length, timeout.Token);
        await pipe.WriteAsync(payload, timeout.Token);
        await pipe.FlushAsync(timeout.Token);
    }
}

public sealed record ElevatedWorkerCommandResult(
    bool Success,
    string? ErrorMessage);
