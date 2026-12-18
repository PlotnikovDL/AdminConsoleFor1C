using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Application.Services;

public sealed record OneCInfobaseReadResult(IReadOnlyList<OneCClusterInfo> Clusters, string? Warning = null);

public interface IOneCInfobaseClient
{
    Task<IReadOnlyList<OneCClusterInfo>> ReadAsync(OneCServerConnectionProfile profile, string? password,
        CancellationToken cancellationToken = default);
    async Task<OneCInfobaseReadResult> ReadDetailedAsync(OneCServerConnectionProfile profile, string? password,
        CancellationToken cancellationToken = default)
        => new(await ReadAsync(profile, password, cancellationToken), null);
    Task<string> CreateAsync(OneCServerConnectionProfile profile, OneCInfobaseCreationTarget target,
        OneCEmptyInfobaseOptions options, string? clusterPassword, string? databasePassword,
        CancellationToken cancellationToken = default);
    Task<OneCInfobaseSummaryInfo> ReadInfoAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target,
        string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Чтение полных сведений об информационной базе не поддерживается.");
    Task UpdateAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target,
        OneCInfobaseUpdateOptions options, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null,
        string? databasePassword = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Изменение параметров информационной базы не поддерживается.");
    Task DropAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target,
        OneCInfobaseDropOptions options, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Удаление информационной базы не поддерживается.");
}

// Once the command was sent, a transport error cannot prove that creation failed.
public sealed class OneCInfobaseCreationUncertainException(string message) : Exception(message);
