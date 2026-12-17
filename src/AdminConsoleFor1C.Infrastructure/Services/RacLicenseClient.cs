using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed class RacLicenseClient(IOneCRasSessionFactory factory) : IOneCLicenseClient
{
    public async Task<OneCServerLicensesSnapshot> ReadAsync(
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
                (args, token) => RacClusterClient.RunAsync(connection, args, password, token),
                profile,
                cancellationToken,
                allowPatchMismatch: true);

            var clustersOutput = await RacClusterClient.RunAsync(connection, ["cluster", "list"], password, cancellationToken);
            var clusters = OneCRacOutputParser.ParseObjects(clustersOutput)
                .Select(OneCClusterInfo.FromProperties)
                .Where(static c => Guid.TryParse(c.Uuid, out var guid) && guid != Guid.Empty)
                .ToArray();

            var result = new List<OneCClusterLicensesSnapshot>(clusters.Length);
            foreach (var cluster in clusters)
            {
                IReadOnlyList<OneCOccupiedLicenseInfo> processLicenses = [];
                IReadOnlyList<OneCOccupiedLicenseInfo> sessionLicenses = [];
                var errors = new List<string>();

                try
                {
                    var text = await RacClusterClient.RunAsync(
                        connection,
                        RacClusterClient.WithAuthentication(profile, password, cluster.Uuid, ["process", "list", "--licenses"]),
                        password,
                        cancellationToken);
                    processLicenses = OneCOccupiedLicenseInfo.ParseProcessLicenses(text);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add("Серверные лицензии: " + ex.Message);
                }

                try
                {
                    var text = await RacClusterClient.RunAsync(
                        connection,
                        RacClusterClient.WithAuthentication(profile, password, cluster.Uuid, ["session", "list", "--licenses"]),
                        password,
                        cancellationToken);
                    sessionLicenses = OneCOccupiedLicenseInfo.ParseSessionLicenses(text);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add("Клиентские лицензии: " + ex.Message);
                }

                // In 1C rac (8.3 and 8.5), "session list --licenses" omits session-id, infobase and client-ip.
                // Enrich only when at least one client license is occupied to avoid redundant rac calls on idle clusters.
                if (sessionLicenses.Count > 0)
                {
                    IReadOnlyList<OneCSessionInfo> sessions = [];
                    var infobaseNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    try
                    {
                        var text = await RacClusterClient.RunAsync(
                            connection,
                            RacClusterClient.WithAuthentication(profile, password, cluster.Uuid, ["session", "list"]),
                            password,
                            cancellationToken);
                        sessions = OneCSessionInfo.ParseSessions(text);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        errors.Add("Сеансы (уточнение владельца): " + ex.Message);
                    }

                    if (sessions.Any(static s => !string.IsNullOrWhiteSpace(s.InfobaseUuid))
                        || sessionLicenses.Any(static l => !string.IsNullOrWhiteSpace(l.InfobaseUuid)))
                    {
                        try
                        {
                            var text = await RacClusterClient.RunAsync(
                                connection,
                                RacClusterClient.WithAuthentication(profile, password, cluster.Uuid, ["infobase", "summary", "list"]),
                                password,
                                cancellationToken);
                            foreach (var ib in OneCRacOutputParser.ParseObjects(text).Select(OneCInfobaseSummaryInfo.FromProperties))
                            {
                                if (Guid.TryParse(ib.Uuid, out var ibGuid) && ibGuid != Guid.Empty)
                                    infobaseNames[ib.Uuid] = ib.NameText;
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            errors.Add("Базы (уточнение имени ИБ): " + ex.Message);
                        }
                    }

                    sessionLicenses = OneCOccupiedLicenseInfo.EnrichSessionLicenses(sessionLicenses, sessions, infobaseNames);
                }

                var detailsMessage = errors.Count > 0 ? string.Join("\n", errors) : null;
                result.Add(new(cluster, processLicenses, sessionLicenses, detailsMessage));
            }

            return new(result, DateTimeOffset.Now, versionCheck.Warning);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, password));
        }
    }
}
