using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Infrastructure.Services;

public sealed partial class RacInfobaseClient(IOneCRasSessionFactory factory) : IOneCInfobaseClient
{
    public async Task<IReadOnlyList<OneCClusterInfo>> ReadAsync(OneCServerConnectionProfile profile, string? password,
        CancellationToken cancellationToken = default)
        => (await ReadDetailedAsync(profile, password, cancellationToken)).Clusters;

    public async Task<OneCInfobaseReadResult> ReadDetailedAsync(OneCServerConnectionProfile profile, string? password,
        CancellationToken cancellationToken = default)
    {
        profile.Validate();
        try
        {
            await using var session = await factory.OpenAsync(profile, cancellationToken);
            var versionCheck = await RacAgentVersionValidator.CheckAsync(
                session.RunAsync, profile, cancellationToken, allowPatchMismatch: true);
            var clusters = await ReadClustersAsync(session, cancellationToken);
            var result = new List<OneCClusterInfo>();
            foreach (var cluster in clusters)
            {
                try
                {
                    var text = await session.RunAsync(Authenticate(profile, password, cluster.Uuid,
                        ["infobase", "summary", "list"]), cancellationToken);
                    result.Add(cluster with { Infobases = ParseInfobases(text) });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { result.Add(cluster with { DetailsMessage = SecretRedactor.Redact(ex.Message, password) }); }
            }
            return new(result, versionCheck.Warning);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, password)); }
    }

    public async Task<string> CreateAsync(OneCServerConnectionProfile profile, OneCInfobaseCreationTarget target,
        OneCEmptyInfobaseOptions options, string? clusterPassword, string? databasePassword,
        CancellationToken cancellationToken = default)
    {
        profile.Validate();
        options.Validate();
        if (databasePassword is not null && databasePassword.Any(char.IsControl))
            throw new ArgumentException("Пароль СУБД не должен содержать управляющие символы.");
        if (profile.Id != target.ConnectionId || !Guid.TryParse(target.Cluster.Uuid, out _))
            throw new ArgumentException("Выбранный кластер не относится к этому подключению.");
        var sent = false;
        string? createdUuid = null;
        try
        {
            await using var session = await factory.OpenAsync(profile, cancellationToken);
            await RacAgentVersionValidator.CheckAsync(session.RunAsync, profile, cancellationToken, allowPatchMismatch: false);
            var clusters = await ReadClustersAsync(session, cancellationToken);
            var current = clusters.SingleOrDefault(c => string.Equals(c.Uuid, target.Cluster.Uuid, StringComparison.OrdinalIgnoreCase));
            if (current is null || !string.Equals(current.Host, target.Cluster.Host, StringComparison.OrdinalIgnoreCase)
                || current.Port != target.Cluster.Port)
                throw new InvalidOperationException("Кластер исчез или его адрес изменился. Обновите список и выберите кластер заново.");
            var existing = await session.RunAsync(Authenticate(profile, clusterPassword, current.Uuid,
                ["infobase", "summary", "list"]), cancellationToken);
            if (ParseInfobases(existing).Any(b => string.Equals(b.Name, options.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"В выбранном кластере уже есть база «{options.Name}».");
            var args = new List<string>
            {
                "infobase", "create", $"--name={options.Name}", $"--dbms={options.Dbms}",
                $"--db-server={options.DbServer}", $"--db-name={options.DbName}", $"--locale={options.Locale}",
                $"--db-user={options.DbUser}", $"--db-pwd={databasePassword ?? ""}", $"--descr={options.Description}",
                $"--date-offset={options.DateOffset}", $"--security-level={options.SecurityLevel}",
                $"--scheduled-jobs-deny={(options.ScheduledJobsDeny ? "on" : "off")}",
                $"--license-distribution={(options.LicenseDistribution ? "allow" : "deny")}"
            };
            if (options.CreateDatabase) args.Add("--create-database");
            cancellationToken.ThrowIfCancellationRequested();
            sent = true;
            var output = await session.RunAsync(Authenticate(profile, clusterPassword, current.Uuid, args), cancellationToken);
            var created = ParseInfobases(output).SingleOrDefault(b => Guid.TryParse(b.Uuid, out _));
            if (created is null) throw new InvalidOperationException("Сервер не вернул идентификатор созданной базы.");
            createdUuid = created.Uuid;
            return createdUuid;
        }
        catch (Exception) when (createdUuid is not null)
        {
            return createdUuid;
        }
        catch (RacCommandFailedException ex) when (sent && ex.HasDiagnosticOutput && !ex.IsTransportFailure && !IsLikelyTransportOrTimeoutError(ex.Message))
        {
            throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, clusterPassword, databasePassword));
        }
        catch (Exception ex) when (sent)
        {
            throw new OneCInfobaseCreationUncertainException(
                "Команда создания отправлена, но результат не подтверждён. Обновите список баз и проверьте СУБД перед повторной попыткой.\n"
                + SecretRedactor.Redact(ex.Message, clusterPassword, databasePassword));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, clusterPassword, databasePassword)); }
    }

    public async Task<OneCInfobaseSummaryInfo> ReadInfoAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target,
        string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null,
        CancellationToken cancellationToken = default)
    {
        profile.Validate();
        target.Validate(profile);
        var infobasePassword = infobaseCredentials?.Password;
        try
        {
            await using var session = await factory.OpenAsync(profile, cancellationToken);
            await RacAgentVersionValidator.CheckAsync(session.RunAsync, profile, cancellationToken, allowPatchMismatch: true);
            var args = WithInfobaseAuth(["infobase", "info", $"--infobase={target.InfobaseUuid}"], infobaseCredentials);
            var output = await session.RunAsync(Authenticate(profile, clusterPassword, target.ClusterUuid, args), cancellationToken);
            var parsed = ParseInfobases(output).FirstOrDefault(b => Guid.TryParse(b.Uuid, out _))
                ?? throw new InvalidOperationException("Сервер не вернул сведения об информационной базе.");
            return parsed with { ClusterUuid = target.ClusterUuid, HasDetailedInfo = true };
        }
        catch (RacCommandFailedException ex) when (!ex.HasDiagnosticOutput)
        {
            throw new InvalidOperationException(
                $"Кластер 1С не вернул параметры базы (rac завершился с кодом {ex.ExitCode} без текста ошибки). Обычно это означает, что на кластере не запущен рабочий процесс rphost.exe.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, clusterPassword, infobasePassword)); }
    }

    public async Task<IReadOnlyDictionary<string, OneCInfobaseSummaryInfo>> ReadInfoBatchAsync(
        OneCServerConnectionProfile profile,
        IReadOnlyList<OneCInfobaseTarget> targets,
        string? clusterPassword,
        Func<string, OneCInfobaseCredentials?>? infobaseCredentialsProvider = null,
        int maxConcurrency = 1,
        Action<OneCInfobaseSummaryInfo>? onItemLoaded = null,
        CancellationToken cancellationToken = default)
    {
        profile.Validate();
        ArgumentNullException.ThrowIfNull(targets);
        var results = new ConcurrentDictionary<string, OneCInfobaseSummaryInfo>(StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0)
            return results;

        const int consecutiveTransportFailureLimit = 2;

        try
        {
            await using var session = await factory.OpenAsync(profile, cancellationToken);
            await RacAgentVersionValidator.CheckAsync(session.RunAsync, profile, cancellationToken, allowPatchMismatch: true);

            var degree = Math.Clamp(maxConcurrency, 1, 4);
            if (degree == 1)
            {
                var consecutiveTransportFailures = 0;
                foreach (var target in targets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    OneCInfobaseCredentials? creds = null;
                    try
                    {
                        target.Validate(profile);
                        creds = infobaseCredentialsProvider?.Invoke(target.InfobaseUuid);
                        var args = WithInfobaseAuth(["infobase", "info", $"--infobase={target.InfobaseUuid}"], creds);
                        var output = await session.RunAsync(
                            Authenticate(profile, clusterPassword, target.ClusterUuid, args),
                            cancellationToken);
                        var parsed = ParseInfobases(output).FirstOrDefault(b => Guid.TryParse(b.Uuid, out _));
                        consecutiveTransportFailures = 0;
                        if (parsed is not null)
                        {
                            var enriched = parsed with
                            {
                                ClusterUuid = target.ClusterUuid,
                                HasDetailedInfo = true
                            };
                            results[target.InfobaseUuid] = enriched;
                            onItemLoaded?.Invoke(enriched);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        System.Diagnostics.Trace.TraceInformation(
                            $"Skipped background infobase info for {target.InfobaseUuid}: {SecretRedactor.Redact(ex.Message, clusterPassword, creds?.Password)}");
                        if (IsServerUnavailableForBatch(ex))
                        {
                            consecutiveTransportFailures++;
                            if (consecutiveTransportFailures >= consecutiveTransportFailureLimit)
                                break;
                        }
                        else
                        {
                            consecutiveTransportFailures = 0;
                        }
                    }
                }

                return results;
            }

            using var gate = new SemaphoreSlim(degree);
            var sharedTransportFailures = 0;

            await Task.WhenAll(targets.Select(async target =>
            {
                await gate.WaitAsync(cancellationToken);
                OneCInfobaseCredentials? creds = null;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref sharedTransportFailures) >= consecutiveTransportFailureLimit)
                        return;
                    target.Validate(profile);
                    creds = infobaseCredentialsProvider?.Invoke(target.InfobaseUuid);
                    var args = WithInfobaseAuth(["infobase", "info", $"--infobase={target.InfobaseUuid}"], creds);
                    var output = await session.RunAsync(
                        Authenticate(profile, clusterPassword, target.ClusterUuid, args),
                        cancellationToken);
                    var parsed = ParseInfobases(output).FirstOrDefault(b => Guid.TryParse(b.Uuid, out _));
                    Interlocked.Exchange(ref sharedTransportFailures, 0);
                    if (parsed is not null)
                    {
                        var enriched = parsed with
                        {
                            ClusterUuid = target.ClusterUuid,
                            HasDetailedInfo = true
                        };
                        results[target.InfobaseUuid] = enriched;
                        onItemLoaded?.Invoke(enriched);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    System.Diagnostics.Trace.TraceInformation(
                        $"Skipped background infobase info for {target.InfobaseUuid}: {SecretRedactor.Redact(ex.Message, clusterPassword, creds?.Password)}");
                    if (IsServerUnavailableForBatch(ex))
                        Interlocked.Increment(ref sharedTransportFailures);
                    else
                        Interlocked.Exchange(ref sharedTransportFailures, 0);
                }
                finally
                {
                    gate.Release();
                }
            }));

            return results;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, clusterPassword));
        }
    }

    private static bool IsServerUnavailableForBatch(Exception ex) => ex switch
    {
        TimeoutException => true,
        RacCommandFailedException rac => !rac.HasDiagnosticOutput || rac.IsTransportFailure || IsLikelyTransportOrTimeoutError(rac.Message),
        _ => IsLikelyTransportOrTimeoutError(ex.Message)
    };

    public async Task UpdateAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target,
        OneCInfobaseUpdateOptions options, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null,
        string? databasePassword = null, CancellationToken cancellationToken = default)
    {
        profile.Validate();
        target.Validate(profile);
        ArgumentNullException.ThrowIfNull(options);
        if (databasePassword is not null && databasePassword.Any(char.IsControl))
            throw new ArgumentException("Пароль СУБД не должен содержать управляющие символы.");
        options.Validate(hasDatabasePasswordChange: databasePassword is not null);
        var infobasePassword = infobaseCredentials?.Password;
        try
        {
            await using var session = await factory.OpenAsync(profile, cancellationToken);
            await RacAgentVersionValidator.CheckAsync(session.RunAsync, profile, cancellationToken, allowPatchMismatch: false);
            var args = new List<string> { "infobase", "update", $"--infobase={target.InfobaseUuid}" };
            if (options.SessionsDeny is { } sessionsDeny)
                args.Add($"--sessions-deny={(sessionsDeny ? "on" : "off")}");
            if (options.ScheduledJobsDeny is { } jobsDeny)
                args.Add($"--scheduled-jobs-deny={(jobsDeny ? "on" : "off")}");
            if (options.DeniedFrom is not null)
                args.Add($"--denied-from={OneCInfobaseUpdateOptions.FormatOptionalDateTimeForRac(options.DeniedFrom, "Начало периода блокировки")}");
            if (options.DeniedTo is not null)
                args.Add($"--denied-to={OneCInfobaseUpdateOptions.FormatOptionalDateTimeForRac(options.DeniedTo, "Конец периода блокировки")}");
            if (options.DeniedMessage is not null)
                args.Add($"--denied-message={options.DeniedMessage}");
            if (options.DeniedParameter is not null)
                args.Add($"--denied-parameter={options.DeniedParameter}");
            if (options.PermissionCode is not null)
                args.Add($"--permission-code={options.PermissionCode}");
            if (options.LicenseDistribution is not null)
                args.Add($"--license-distribution={options.LicenseDistribution.ToLowerInvariant()}");
            if (options.Description is not null)
                args.Add($"--descr={options.Description}");
            if (options.Dbms is not null)
                args.Add($"--dbms={options.Dbms}");
            if (options.DbServer is not null)
                args.Add($"--db-server={options.DbServer}");
            if (options.DbName is not null)
                args.Add($"--db-name={options.DbName}");
            if (options.DbUser is not null)
                args.Add($"--db-user={options.DbUser}");
            if (databasePassword is not null)
                args.Add($"--db-pwd={databasePassword}");

            var fullArgs = Authenticate(profile, clusterPassword, target.ClusterUuid, WithInfobaseAuth(args, infobaseCredentials));
            try
            {
                await session.RunAsync(fullArgs, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && IsTransientResetError(ex.Message))
            {
                await Task.Delay(800, cancellationToken);
                await session.RunAsync(fullArgs, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, clusterPassword, infobasePassword, databasePassword)); }
    }

    public async Task DropAsync(OneCServerConnectionProfile profile, OneCInfobaseTarget target,
        OneCInfobaseDropOptions options, string? clusterPassword, OneCInfobaseCredentials? infobaseCredentials = null,
        CancellationToken cancellationToken = default)
    {
        profile.Validate();
        target.Validate(profile);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var infobasePassword = infobaseCredentials?.Password;
        try
        {
            await using var session = await factory.OpenAsync(profile, cancellationToken);
            await RacAgentVersionValidator.CheckAsync(session.RunAsync, profile, cancellationToken, allowPatchMismatch: false);
            var args = new List<string> { "infobase", "drop", $"--infobase={target.InfobaseUuid}" };
            if (options.DropDatabase) args.Add("--drop-database");
            if (options.ClearDatabase) args.Add("--clear-database");
            await session.RunAsync(
                Authenticate(profile, clusterPassword, target.ClusterUuid, WithInfobaseAuth(args, infobaseCredentials)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new InvalidOperationException(SecretRedactor.Redact(ex.Message, clusterPassword, infobasePassword)); }
    }

    private static async Task<IReadOnlyList<OneCClusterInfo>> ReadClustersAsync(IOneCRasSession session, CancellationToken token)
        => OneCRacOutputParser.ParseObjects(await session.RunAsync(["cluster", "list"], token))
            .Select(OneCClusterInfo.FromProperties).Where(c => Guid.TryParse(c.Uuid, out _)).ToArray();
    private static OneCInfobaseSummaryInfo[] ParseInfobases(string output) => OneCRacOutputParser.ParseObjects(output)
        .Select(OneCInfobaseSummaryInfo.FromProperties).ToArray();
    private static IEnumerable<string> WithInfobaseAuth(IEnumerable<string> args, OneCInfobaseCredentials? credentials)
    {
        if (credentials is not { HasUserName: true }) return args;
        return args.Concat([$"--infobase-user={credentials.UserName}", $"--infobase-pwd={credentials.Password ?? ""}"]);
    }

    private static bool IsTransientResetError(string message)
        => message.Contains("10054", StringComparison.Ordinal)
            || message.Contains("принудительно разорвал", StringComparison.OrdinalIgnoreCase)
            || message.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase);

    private static string[] Authenticate(OneCServerConnectionProfile profile, string? password, string cluster, IEnumerable<string> args)
    {
        var result = args.Append($"--cluster={cluster}");
        if (!string.IsNullOrWhiteSpace(profile.ClusterUser))
            result = result.Concat([$"--cluster-user={profile.ClusterUser}", $"--cluster-pwd={password ?? ""}"]);
        return result.ToArray();
    }
    private static bool IsLikelyTransportOrTimeoutError(string message)
    {
        return WinsockTransportErrorRegex().IsMatch(message)
            || message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || message.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || message.Contains("время ожидания", StringComparison.OrdinalIgnoreCase)
            || message.Contains("таймаут", StringComparison.OrdinalIgnoreCase)
            || message.Contains("принудительно разорвал", StringComparison.OrdinalIgnoreCase)
            || message.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection error", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection reset", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection closed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection lost", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection aborted", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection abort", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection refused", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no connection could be made", StringComparison.OrdinalIgnoreCase)
            || message.Contains("error connecting", StringComparison.OrdinalIgnoreCase)
            || message.Contains("error establishing connection", StringComparison.OrdinalIgnoreCase)
            || message.Contains("cannot connect", StringComparison.OrdinalIgnoreCase)
            || message.Contains("could not connect", StringComparison.OrdinalIgnoreCase)
            || message.Contains("failed to connect", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unable to connect", StringComparison.OrdinalIgnoreCase)
            || message.Contains("not responding", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unreachable", StringComparison.OrdinalIgnoreCase)
            || message.Contains("disconnected", StringComparison.OrdinalIgnoreCase)
            || message.Contains("recv returns zero", StringComparison.OrdinalIgnoreCase)
            || message.Contains("dataexchangetcpclient", StringComparison.OrdinalIgnoreCase)
            || message.Contains("rtrsrvc", StringComparison.OrdinalIgnoreCase)
            || message.Contains("broken pipe", StringComparison.OrdinalIgnoreCase)
            || message.Contains("end of stream", StringComparison.OrdinalIgnoreCase)
            || message.Contains("network error", StringComparison.OrdinalIgnoreCase)
            || message.Contains("administration server", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ошибка соединения", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ошибка установки соединения", StringComparison.OrdinalIgnoreCase)
            || message.Contains("подключение не установлено", StringComparison.OrdinalIgnoreCase)
            || message.Contains("не удалось подключиться", StringComparison.OrdinalIgnoreCase)
            || message.Contains("не удалось установить соединение", StringComparison.OrdinalIgnoreCase)
            || message.Contains("попытка установить соединение была безуспешной", StringComparison.OrdinalIgnoreCase)
            || message.Contains("отверг запрос на подключение", StringComparison.OrdinalIgnoreCase)
            || message.Contains("соединение разорвано", StringComparison.OrdinalIgnoreCase)
            || message.Contains("соединение закрыто", StringComparison.OrdinalIgnoreCase)
            || message.Contains("разрыв соединения", StringComparison.OrdinalIgnoreCase)
            || message.Contains("потеряно соединение", StringComparison.OrdinalIgnoreCase)
            || message.Contains("не отвечает", StringComparison.OrdinalIgnoreCase)
            || message.Contains("недоступен", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ошибка сетевого", StringComparison.OrdinalIgnoreCase)
            || message.Contains("сетевая ошибка", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ошибка передачи данных", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ошибка чтения из сокета", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ошибка записи в сокет", StringComparison.OrdinalIgnoreCase)
            || message.Contains("сервер администрирования", StringComparison.OrdinalIgnoreCase)
            || message.Contains("сервера администрирования", StringComparison.OrdinalIgnoreCase)
            || message.Contains("серверу администрирования", StringComparison.OrdinalIgnoreCase)
            || message.Contains("сервером администрирования", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\b100(?:5[1-478]|6[0145])\b", RegexOptions.CultureInvariant)]
    private static partial Regex WinsockTransportErrorRegex();
}
