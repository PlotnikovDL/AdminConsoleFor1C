using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Application.Services;

public interface IOneCServiceController
{
    Task RegisterAsync(OneCServiceRegistrationRequest request, string? password = null, CancellationToken cancellationToken = default);

    Task UpdateAsync(OneCServiceUpdateRequest request, string? password = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Изменение параметров службы не поддерживается.");

    Task StartAsync(string serviceName, CancellationToken cancellationToken = default);

    Task StopAsync(string serviceName, CancellationToken cancellationToken = default);

    Task RestartAsync(string serviceName, CancellationToken cancellationToken = default);

    Task DeleteAsync(OneCServiceDeletionRequest request, CancellationToken cancellationToken = default);

    Task TerminateProcessAsync(uint processId, string expectedProcessName, long? expectedStartTimeUtcTicks, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Завершение процессов 1С не поддерживается.");
}

public interface IElevatedSessionController
{
    bool IsProcessElevated { get; }

    bool IsSessionActive { get; }

    bool WillPromptForElevation => !IsProcessElevated && !IsSessionActive;

    event EventHandler? StateChanged;

    Task StartSessionAsync(CancellationToken cancellationToken = default);

    Task StopSessionAsync(CancellationToken cancellationToken = default);
}
