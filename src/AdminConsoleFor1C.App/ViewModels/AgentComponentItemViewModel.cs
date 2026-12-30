using AdminConsoleFor1C.Core.Services;
using FluentIcons.Common;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed record AgentComponentItemViewModel
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required string SummaryDescription { get; init; }

    public required string StatusText { get; init; }

    public required string ProcessSummaryText { get; init; }

    public required string StatusSummaryText { get; init; }

    public required AgentStatusKind StatusKind { get; init; }

    public required string PrimaryPortSummaryText { get; init; }

    public required string VersionSummaryText { get; init; }

    public required string StartModeSummaryText { get; init; }

    public required string TechnicalSummaryText { get; init; }

    public required int SortOrder { get; init; }

    public required Icon Icon { get; init; }

    public required IReadOnlyList<AgentComponentDetailItemViewModel> Details { get; init; }

    public IReadOnlyList<AgentComponentDetailItemViewModel> PrimaryDetails { get; init; } = [];

    public IReadOnlyList<AgentComponentDetailItemViewModel> TechnicalDetails { get; init; } = [];

    public required IReadOnlyList<OneCProcessItemViewModel> Processes { get; init; }

    public required string? ServiceName { get; init; }

    public required string ServiceDisplayName { get; init; }

    public OneCServiceKind ServiceKind { get; init; }

    public int? PrimaryPort { get; init; }

    public string? Version { get; init; }

    public string? DataDirectory { get; init; }

    public string? BinDirectory { get; init; }

    public required bool CanStartService { get; init; }

    public required bool CanStopService { get; init; }

    public required bool CanRestartService { get; init; }

    public bool IsKnownOneCService { get; init; }

    public bool HasService => !string.IsNullOrWhiteSpace(ServiceName);

    public bool CanManageService => HasService && IsKnownOneCService;

    public bool IsServerAgent => ServiceKind == OneCServiceKind.ServerAgent;

    public bool CanEditService => HasService && ServiceKind is OneCServiceKind.ServerAgent or OneCServiceKind.AdministrationServer;

    public bool HasDataDirectory => !string.IsNullOrWhiteSpace(DataDirectory);

    public bool HasBinDirectory => !string.IsNullOrWhiteSpace(BinDirectory);

    public bool HasSamePresentation(AgentComponentItemViewModel? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        if (!string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Title, other.Title, StringComparison.Ordinal)
            || !string.Equals(SummaryDescription, other.SummaryDescription, StringComparison.Ordinal)
            || !string.Equals(StatusText, other.StatusText, StringComparison.Ordinal)
            || !string.Equals(ProcessSummaryText, other.ProcessSummaryText, StringComparison.Ordinal)
            || !string.Equals(StatusSummaryText, other.StatusSummaryText, StringComparison.Ordinal)
            || StatusKind != other.StatusKind
            || !string.Equals(PrimaryPortSummaryText, other.PrimaryPortSummaryText, StringComparison.Ordinal)
            || !string.Equals(VersionSummaryText, other.VersionSummaryText, StringComparison.Ordinal)
            || !string.Equals(StartModeSummaryText, other.StartModeSummaryText, StringComparison.Ordinal)
            || !string.Equals(TechnicalSummaryText, other.TechnicalSummaryText, StringComparison.Ordinal)
            || SortOrder != other.SortOrder
            || Icon != other.Icon
            || !string.Equals(ServiceName, other.ServiceName, StringComparison.Ordinal)
            || !string.Equals(ServiceDisplayName, other.ServiceDisplayName, StringComparison.Ordinal)
            || ServiceKind != other.ServiceKind
            || PrimaryPort != other.PrimaryPort
            || !string.Equals(Version, other.Version, StringComparison.Ordinal)
            || !string.Equals(DataDirectory, other.DataDirectory, StringComparison.Ordinal)
            || !string.Equals(BinDirectory, other.BinDirectory, StringComparison.Ordinal)
            || CanStartService != other.CanStartService
            || CanStopService != other.CanStopService
            || CanRestartService != other.CanRestartService
            || IsKnownOneCService != other.IsKnownOneCService
            || !Details.SequenceEqual(other.Details)
            || Processes.Count != other.Processes.Count)
        {
            return false;
        }

        for (var i = 0; i < Processes.Count; i++)
        {
            if (!Processes[i].HasSameContent(other.Processes[i]))
                return false;
        }

        return true;
    }
}
