using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class RacServerConnectionTester(IOneCRasSessionFactory factory) : IOneCServerConnectionTester
{
    public async Task<OneCConnectionTestResult> TestAsync(
        OneCServerConnectionProfile profile,
        string? clusterPassword,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            profile.Validate();
            await using var session = await factory.OpenAsync(profile, cancellationToken);
            var versionCheck = await RacAgentVersionValidator.CheckAsync(
                session.RunAsync, profile, cancellationToken, allowPatchMismatch: true);
            var clustersOutput = await session.RunAsync(["cluster", "list"], cancellationToken);
            var clusters = OneCRacOutputParser.ParseObjects(clustersOutput)
                .Select(OneCClusterInfo.FromProperties)
                .Where(c => Guid.TryParse(c.Uuid, out _))
                .ToArray();

            string? authWarning = null;
            if (!string.IsNullOrWhiteSpace(profile.ClusterUser) && clusters.Length > 0)
            {
                try
                {
                    await session.RunAsync(
                        [
                            "infobase", "summary", "list",
                            $"--cluster={clusters[0].Uuid}",
                            $"--cluster-user={profile.ClusterUser}",
                            $"--cluster-pwd={clusterPassword ?? string.Empty}"
                        ],
                        cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var redacted = SecretRedactor.Redact(ex.Message, clusterPassword);
                    authWarning = $"Сервер доступен, но проверка администратора кластера «{profile.ClusterUser}» завершилась ошибкой: {redacted}";
                }
            }

            if (authWarning is not null)
            {
                return new(false, versionCheck.AgentVersion, clusters.Length, authWarning, versionCheck.Warning);
            }

            var message = $"Подключение успешно ({profile.EndpointLabel}). Версия агента: {versionCheck.AgentVersion}. Кластеров: {clusters.Length}.";
            return new(true, versionCheck.AgentVersion, clusters.Length, message, versionCheck.Warning);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var redacted = SecretRedactor.Redact(ex.Message, clusterPassword);
            return new(false, null, 0, redacted);
        }
    }
}
