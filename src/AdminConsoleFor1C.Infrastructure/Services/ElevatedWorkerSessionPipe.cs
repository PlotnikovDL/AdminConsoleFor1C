using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public static class ElevatedWorkerSessionPipe
{
    public const int MaximumPayloadLength = 128 * 1024;
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(15);

    public static NamedPipeServerStream CreateServer(out string pipeName)
    {
        pipeName = $"AdminConsoleFor1C-Session-{Guid.NewGuid():N}";
        var security = ServiceRegistrationPipe.CreateRestrictedPipeSecurity();
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    public static async Task<NamedPipeClientStream> ConnectClientAsync(
        string pipeName,
        int expectedParentPid,
        CancellationToken cancellationToken)
    {
        ServiceRegistrationPipe.ValidatePipeName(pipeName);
        if (expectedParentPid <= 0)
            throw new ArgumentOutOfRangeException(nameof(expectedParentPid), "Некорректный идентификатор родительского процесса.");

        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(cancellationToken);
            ServiceRegistrationPipe.VerifyServerProcessId(
                pipe.SafePipeHandle,
                expectedParentPid,
                "Источник сессии повышенного действия не совпадает с процессом приложения.");
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    public static async Task WriteMessageAsync<T>(Stream stream, T message, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message);
        try
        {
            if (payload.Length > MaximumPayloadLength)
                throw new InvalidOperationException("Размер сообщения сессии превышает допустимый лимит.");
            var length = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
            await stream.WriteAsync(length, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    public static async Task<T?> ReadMessageAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        var lengthBytes = new byte[sizeof(int)];
        var offset = 0;
        while (offset < sizeof(int))
        {
            var read = await stream.ReadAsync(lengthBytes.AsMemory(offset, sizeof(int) - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0) return default;
                throw new EndOfStreamException("Канал сессии закрыт до завершения заголовка сообщения.");
            }
            offset += read;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
        if (length is <= 0 or > MaximumPayloadLength)
            throw new InvalidOperationException("Некорректный размер сообщения сессии повышенного действия.");

        var payload = new byte[length];
        try
        {
            await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(payload)
                ?? throw new InvalidOperationException("Получено пустое сообщение сессии.");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("Не удалось разобрать сообщение сессии повышенного действия.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }
}

// Class (not record) so Password is never printed by synthesized ToString().
public sealed class ElevatedWorkerSessionRequest
{
    public required string Action { get; init; }
    public string? ServiceName { get; init; }
    public OneCServiceRegistrationRequest? Registration { get; init; }
    public OneCServiceUpdateRequest? Update { get; init; }
    public OneCServiceDeletionRequest? Deletion { get; init; }
    public string? Password { get; set; }
    public uint ProcessId { get; init; }
    public string? ExpectedProcessName { get; init; }
    public long? ExpectedStartTimeUtcTicks { get; init; }
    public BackupTaskRegistrationRequest? TaskRegistration { get; init; }
    public string? TaskName { get; init; }
    public bool TaskEnabled { get; init; }
}
