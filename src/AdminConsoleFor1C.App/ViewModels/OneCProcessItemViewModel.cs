using AdminConsoleFor1C.Core.Services;
using FluentIcons.Common;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed record OneCProcessItemViewModel
{
    public required uint ProcessId { get; init; }

    public required string ProcessName { get; init; }

    public required OneCProcessKind Kind { get; init; }

    public required string Title { get; init; }

    public required string Description { get; init; }

    public required string ProcessIdText { get; init; }

    public required string RoleText { get; init; }

    public string? RelatedServiceName { get; init; }

    public string? RelatedServiceDisplayName { get; init; }

    public int? PrimaryPort { get; init; }

    public long WorkingSetBytes { get; init; }

    public string MemoryText { get; init; } = "-";

    public double CpuUsagePercent { get; init; } = -1;

    public string CpuText { get; init; } = "-";

    public DateTimeOffset? StartedAtUtc { get; init; }

    public TimeSpan Uptime { get; init; } = TimeSpan.Zero;

    public string UptimeText { get; init; } = "-";

    public string SearchIndex { get; init; } = string.Empty;

    public required Icon Icon { get; init; }

    public required IReadOnlyList<OneCProcessDetailItemViewModel> Details { get; init; }
}
