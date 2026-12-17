namespace AdminConsoleFor1C.Core.Administration;

public sealed record OneCServerSessionSnapshot(
    IReadOnlyList<OneCClusterInfo> Clusters, DateTimeOffset UpdatedAt, string? Warning = null);

public sealed record OneCSessionTarget(Guid ConnectionId, string ClusterUuid, OneCSessionInfo Session)
{
    public void Validate(OneCServerConnectionProfile profile)
    {
        if (ConnectionId != profile.Id)
            throw new ArgumentException("Сеанс не относится к выбранному подключению.");
        if (!Guid.TryParse(ClusterUuid, out _) || !Guid.TryParse(Session.Uuid, out _))
            throw new ArgumentException("Сеанс не имеет корректного идентификатора.");
        if (!Guid.TryParse(Session.InfobaseUuid, out _))
            throw new ArgumentException("У сеанса отсутствует корректный идентификатор информационной базы.");
    }

    public bool Matches(OneCSessionInfo current) =>
        string.Equals(Session.Uuid, current.Uuid, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Session.InfobaseUuid, current.InfobaseUuid, StringComparison.OrdinalIgnoreCase)
        && Session.UserName == current.UserName
        && Session.StartedAt == current.StartedAt && Session.Host == current.Host
        && Session.Application == current.Application;
}

public sealed record OneCSessionTerminationResult(string SessionUuid, bool Success, string Message);
