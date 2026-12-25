using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Infrastructure.Services;

public interface IOneCRasSession : IAsyncDisposable
{
    Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

public interface IOneCRasSessionFactory
{
    Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken);
}

public sealed class RacServerSessionClient(IOneCRasSessionFactory factory) : IOneCServerSessionClient
{
    public async Task<OneCServerSessionSnapshot> ReadAsync(OneCServerConnectionProfile profile, string? password,
        CancellationToken cancellationToken = default)
    {
        profile.Validate();
        await using var connection = await factory.OpenAsync(profile, cancellationToken);
        var versionCheck = await RacAgentVersionValidator.CheckAsync((args, token) => RunAsync(connection, args, password, token),
            profile, cancellationToken, allowPatchMismatch: true);
        var output = await RunAsync(connection, ["cluster", "list"], password, cancellationToken);
        var clusters = OneCRacOutputParser.ParseObjects(output).Select(OneCClusterInfo.FromProperties)
            .Where(c => Guid.TryParse(c.Uuid, out _)).ToList();
        var result = new List<OneCClusterInfo>();
        foreach (var cluster in clusters)
        {
            IReadOnlyList<OneCInfobaseSummaryInfo> infobases = [];
            IReadOnlyList<OneCSessionInfo> sessions = [];
            var errors = new List<string>();
            try
            {
                var text = await RunAsync(connection, WithAuthentication(profile, password, cluster.Uuid,
                    ["infobase", "summary", "list"]), password, cancellationToken);
                infobases = OneCRacOutputParser.ParseObjects(text).Select(OneCInfobaseSummaryInfo.FromProperties).ToArray();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add("Базы: " + ex.Message); }
            try
            {
                sessions = await ReadClusterSessionsAsync(
                    connection, profile, password, cluster.Uuid, infobaseUuid: null, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add("Сеансы: " + ex.Message); }
            result.Add(cluster with { Infobases = infobases, Sessions = sessions, DetailsMessage = string.Join("\n", errors) });
        }
        return new(result, DateTimeOffset.Now, versionCheck.Warning);
    }

    public async Task<IReadOnlyList<OneCSessionInfo>> ReadInfobaseSessionsAsync(OneCServerConnectionProfile profile,
        string clusterUuid, string infobaseUuid, string? password, CancellationToken cancellationToken = default)
    {
        profile.Validate();
        if (!Guid.TryParse(clusterUuid, out _)) throw new ArgumentException("Некорректный идентификатор кластера.");
        if (!Guid.TryParse(infobaseUuid, out _)) throw new ArgumentException("Некорректный идентификатор информационной базы.");

        await using var connection = await factory.OpenAsync(profile, cancellationToken);
        await RacAgentVersionValidator.CheckAsync((args, token) => RunAsync(connection, args, password, token),
            profile, cancellationToken, allowPatchMismatch: true);
        return await ReadClusterSessionsAsync(
            connection, profile, password, clusterUuid, infobaseUuid, cancellationToken);
    }

    public async Task<IReadOnlyList<OneCSessionTerminationResult>> TerminateAsync(OneCServerConnectionProfile profile,
        string? password, IReadOnlyList<OneCSessionTarget> targets, string message, CancellationToken cancellationToken = default)
    {
        profile.Validate();
        if (targets.Count == 0) return [];
        if (targets.Any(t => t.ConnectionId != profile.Id))
            throw new ArgumentException("Сеанс не относится к выбранному подключению.");

        var deduplicated = targets
            .DistinctBy(t => (t.ClusterUuid?.Trim().ToUpperInvariant(), t.Session.Uuid?.Trim().ToUpperInvariant()))
            .ToArray();
        var invalidResults = new Dictionary<int, OneCSessionTerminationResult>();
        var validCount = 0;
        for (var index = 0; index < deduplicated.Length; index++)
        {
            var target = deduplicated[index];
            try
            {
                target.Validate(profile);
                validCount++;
            }
            catch (ArgumentException ex)
            {
                invalidResults[index] = new(target.Session.Uuid, false, ex.Message);
            }
        }

        if (validCount == 0)
        {
            return deduplicated.Select((_, index) => invalidResults[index]).ToArray();
        }

        await using var connection = await factory.OpenAsync(profile, cancellationToken);
        await RacAgentVersionValidator.CheckAsync((args, token) => RunAsync(connection, args, password, token),
            profile, cancellationToken, allowPatchMismatch: false);
        var results = new List<OneCSessionTerminationResult>(deduplicated.Length);
        for (var index = 0; index < deduplicated.Length; index++)
        {
            if (invalidResults.TryGetValue(index, out var invalidResult))
            {
                results.Add(invalidResult);
                continue;
            }

            var target = deduplicated[index];
            try
            {
                // Re-read the exact session before mutation. Never turn a filtered list into "terminate all".
                var text = await RunAsync(connection, WithAuthentication(profile, password, target.ClusterUuid,
                    ["session", "info", $"--session={target.Session.Uuid}"]), password, cancellationToken);
                var current = OneCRacOutputParser.ParseObjects(text).Select(OneCSessionInfo.FromProperties)
                    .SingleOrDefault(s => string.Equals(s.Uuid, target.Session.Uuid, StringComparison.OrdinalIgnoreCase));
                if (current is null || !target.Matches(current))
                    throw new InvalidOperationException("Сеанс исчез или изменился. Обновите список - завершение отменено.");
                await RunAsync(connection, WithAuthentication(profile, password, target.ClusterUuid,
                    ["session", "terminate", $"--session={target.Session.Uuid}", $"--error-message={message}"]), password, cancellationToken);
                results.Add(new(target.Session.Uuid, true, "Сеанс завершён"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                results.Add(new(target.Session.Uuid, false, SecretRedactor.Redact(ex.Message, password)));
            }
        }
        return results;
    }

    private static async Task<IReadOnlyList<OneCSessionInfo>> ReadClusterSessionsAsync(
        IOneCRasSession connection, OneCServerConnectionProfile profile, string? password,
        string clusterUuid, string? infobaseUuid, CancellationToken cancellationToken)
    {
        // In 1C rac (8.3 and 8.5), `session list --licenses` returns ONLY license records (session, user-name,
        // host, app-id and license fields) and omits session-id, infobase, timestamps, process and all metrics.
        // Read full diagnostics without `--licenses` first, then merge license records as best-effort enrichment.
        string[] listCommand = infobaseUuid is null
            ? ["session", "list"]
            : ["session", "list", $"--infobase={infobaseUuid}"];
        var text = await RunAsync(connection, WithAuthentication(profile, password, clusterUuid, listCommand),
            password, cancellationToken);
        IReadOnlyList<OneCSessionInfo> sessions = OneCSessionInfo.ParseSessions(text);
        if (infobaseUuid is not null)
        {
            sessions = sessions
                .Select(s => string.IsNullOrWhiteSpace(s.InfobaseUuid) ? s with { InfobaseUuid = infobaseUuid } : s)
                .ToArray();
        }

        if (sessions.Count == 0)
            return sessions;

        var licensesText = await TryReadSessionLicensesAsync(
            connection, profile, password, clusterUuid, infobaseUuid, cancellationToken);
        if (!string.IsNullOrWhiteSpace(licensesText))
            sessions = OneCSessionInfo.MergeLicenses(sessions, licensesText);

        if (sessions.Any(static s => !string.IsNullOrWhiteSpace(s.ProcessUuid)))
        {
            var processMap = await TryReadProcessMapAsync(connection, profile, password, clusterUuid, cancellationToken);
            if (processMap.Count > 0)
                sessions = EnrichProcesses(sessions, processMap);
        }

        return sessions;
    }

    private static async Task<string?> TryReadSessionLicensesAsync(
        IOneCRasSession connection, OneCServerConnectionProfile profile, string? password,
        string clusterUuid, string? infobaseUuid, CancellationToken cancellationToken)
    {
        try
        {
            string[] command = infobaseUuid is null
                ? ["session", "list", "--licenses"]
                : ["session", "list", $"--infobase={infobaseUuid}", "--licenses"];
            return await RunAsync(connection, WithAuthentication(profile, password, clusterUuid, command),
                password, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best-effort enrichment; keep full session diagnostics if `session list --licenses` fails.
            return null;
        }
    }

    private static async Task<Dictionary<string, string>> TryReadProcessMapAsync(
        IOneCRasSession connection, OneCServerConnectionProfile profile, string? password,
        string clusterUuid, CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var text = await RunAsync(connection, WithAuthentication(profile, password, clusterUuid,
                ["process", "list"]), password, cancellationToken);
            foreach (var obj in OneCRacOutputParser.ParseObjects(text))
            {
                if (!obj.TryGetValue("process", out var uuid) || !Guid.TryParse(uuid.Trim(), out _))
                    continue;
                obj.TryGetValue("host", out var host);
                obj.TryGetValue("port", out var port);
                obj.TryGetValue("pid", out var pid);
                host = host?.Trim().Trim('"');
                port = port?.Trim().Trim('"');
                pid = pid?.Trim().Trim('"');
                var label = !string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(port)
                    ? (!string.IsNullOrWhiteSpace(pid) ? $"{host}:{port} (PID {pid})" : $"{host}:{port}")
                    : !string.IsNullOrWhiteSpace(port)
                        ? (!string.IsNullOrWhiteSpace(pid) ? $":{port} (PID {pid})" : $":{port}")
                        : !string.IsNullOrWhiteSpace(pid) ? $"PID {pid}" : uuid.Trim();
                map[uuid.Trim()] = label;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best-effort enrichment; fall back to raw process UUID if `process list` fails.
        }
        return map;
    }

    private static IReadOnlyList<OneCSessionInfo> EnrichProcesses(
        IReadOnlyList<OneCSessionInfo> sessions,
        IReadOnlyDictionary<string, string> processMap)
        => sessions.Select(s => s.ProcessUuid is { } uuid && processMap.TryGetValue(uuid, out var label)
            ? s with { ProcessPresentation = label }
            : s).ToArray();

    private static string[] WithAuthentication(OneCServerConnectionProfile profile, string? password,
        string cluster, string[] command)
    {
        if (!Guid.TryParse(cluster, out _)) throw new ArgumentException("Некорректный идентификатор кластера.");
        var arguments = command.Append($"--cluster={cluster}");
        if (!string.IsNullOrWhiteSpace(profile.ClusterUser))
            arguments = arguments.Concat([$"--cluster-user={profile.ClusterUser}", $"--cluster-pwd={password ?? string.Empty}"]);
        return arguments.ToArray();
    }

    private static async Task<string> RunAsync(IOneCRasSession session, string[] arguments, string? password, CancellationToken token)
    {
        try { return await session.RunAsync(arguments, token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // rac accepts credentials only as arguments; never echo them to the UI, files or diagnostics.
            throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, password));
        }
    }
}
