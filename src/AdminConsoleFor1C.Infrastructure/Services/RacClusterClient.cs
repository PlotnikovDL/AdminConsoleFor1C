using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class RacClusterClient(IOneCRasSessionFactory factory) : IOneCClusterClient
{
    public async Task<OneCServerClustersSnapshot> ReadClustersAsync(
        OneCServerConnectionProfile profile,
        string? password,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        try
        {
            await using var connection = await factory.OpenAsync(profile, cancellationToken);
            var versionCheck = await RacAgentVersionValidator.CheckAsync(
                (args, token) => RunAsync(connection, args, password, token),
                profile,
                cancellationToken,
                allowPatchMismatch: true);
            var output = await RunAsync(connection, ["cluster", "list"], password, cancellationToken);
            var clusters = OneCRacOutputParser.ParseObjects(output)
                .Select(OneCClusterInfo.FromProperties)
                .Where(static c => Guid.TryParse(c.Uuid, out var guid) && guid != Guid.Empty)
                .ToArray();
            return new(clusters, DateTimeOffset.Now, versionCheck.Warning);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, password));
        }
    }

    public async Task<OneCClusterTopology> ReadClusterTopologyAsync(
        OneCServerConnectionProfile profile,
        string clusterUuid,
        string? password,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        if (!Guid.TryParse(clusterUuid, out var parsedCluster) || parsedCluster == Guid.Empty)
            throw new ArgumentException("Некорректный идентификатор кластера.");

        var normalizedUuid = parsedCluster.ToString("D");
        try
        {
            await using var connection = await factory.OpenAsync(profile, cancellationToken);
            await RacAgentVersionValidator.CheckAsync(
                (args, token) => RunAsync(connection, args, password, token),
                profile,
                cancellationToken,
                allowPatchMismatch: true);

            OneCClusterInfo? clusterInfo = null;
            IReadOnlyList<OneCClusterServerInfo> servers = [];
            IReadOnlyList<OneCClusterManagerInfo> managers = [];
            IReadOnlyList<OneCWorkingProcessInfo> processes = [];
            var errors = new List<string>();

            // In 1C rac (8.3 and 8.5), "cluster info" accepts only --cluster=<uuid> (no --cluster-user/--cluster-pwd).
            try
            {
                var text = await RunAsync(connection, ["cluster", "info", $"--cluster={normalizedUuid}"], password, cancellationToken);
                clusterInfo = OneCRacOutputParser.ParseObjects(text)
                    .Select(OneCClusterInfo.FromProperties)
                    .FirstOrDefault(static c => Guid.TryParse(c.Uuid, out var guid) && guid != Guid.Empty);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add("Параметры кластера: " + ex.Message);
            }

            try
            {
                var text = await RunAsync(
                    connection,
                    WithAuthentication(profile, password, normalizedUuid, ["server", "list"]),
                    password,
                    cancellationToken);
                servers = OneCClusterServerInfo.ParseList(text);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add("Рабочие серверы: " + ex.Message);
            }

            try
            {
                var text = await RunAsync(
                    connection,
                    WithAuthentication(profile, password, normalizedUuid, ["manager", "list"]),
                    password,
                    cancellationToken);
                managers = OneCClusterManagerInfo.ParseList(text);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add("Менеджеры: " + ex.Message);
            }

            try
            {
                var text = await RunAsync(
                    connection,
                    WithAuthentication(profile, password, normalizedUuid, ["process", "list"]),
                    password,
                    cancellationToken);
                processes = OneCWorkingProcessInfo.ParseList(text);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add("Рабочие процессы: " + ex.Message);
            }

            var detailsMessage = errors.Count > 0 ? string.Join("\n", errors) : null;
            return new(normalizedUuid, clusterInfo, servers, managers, processes, DateTimeOffset.Now, detailsMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, password));
        }
    }

    internal static string[] WithAuthentication(
        OneCServerConnectionProfile profile,
        string? password,
        string clusterUuid,
        string[] command)
    {
        var arguments = command.Append($"--cluster={clusterUuid}");
        if (!string.IsNullOrWhiteSpace(profile.ClusterUser))
        {
            arguments = arguments.Concat(
                [$"--cluster-user={profile.ClusterUser}", $"--cluster-pwd={password ?? string.Empty}"]);
        }

        return arguments.ToArray();
    }

    internal static async Task<string> RunAsync(
        IOneCRasSession session,
        string[] arguments,
        string? password,
        CancellationToken token)
    {
        try
        {
            return await session.RunAsync(arguments, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, password));
        }
    }
}
