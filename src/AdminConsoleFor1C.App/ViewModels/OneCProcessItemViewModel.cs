using System.Collections.ObjectModel;
using AdminConsoleFor1C.Core.Collections;
using AdminConsoleFor1C.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentIcons.Common;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class OneCProcessItemViewModel : ObservableObject
{
    public uint ProcessId { get; init; }

    public string ProcessName { get; init; } = string.Empty;

    public OneCProcessKind Kind { get; init; }

    public DateTimeOffset? StartedAtUtc { get; init; }

    public (uint ProcessId, long StartedTicks) InstanceKey => (ProcessId, StartedAtUtc?.UtcTicks ?? 0);

    [ObservableProperty] public partial string Title { get; set; } = string.Empty;

    [ObservableProperty] public partial string Description { get; set; } = string.Empty;

    [ObservableProperty] public partial string ProcessIdText { get; set; } = string.Empty;

    [ObservableProperty] public partial string RoleText { get; set; } = string.Empty;

    [ObservableProperty] public partial string? RelatedServiceName { get; set; }

    [ObservableProperty] public partial string? RelatedServiceDisplayName { get; set; }

    [ObservableProperty] public partial int? PrimaryPort { get; set; }

    [ObservableProperty] public partial long WorkingSetBytes { get; set; }

    [ObservableProperty] public partial string MemoryText { get; set; } = "-";

    [ObservableProperty] public partial double CpuUsagePercent { get; set; } = -1;

    [ObservableProperty] public partial string CpuText { get; set; } = "-";

    [ObservableProperty] public partial TimeSpan Uptime { get; set; } = TimeSpan.Zero;

    [ObservableProperty] public partial string UptimeText { get; set; } = "-";

    [ObservableProperty] public partial string SearchIndex { get; set; } = string.Empty;

    [ObservableProperty] public partial Icon Icon { get; set; } = Icon.AppGeneric;

    public ObservableCollection<OneCProcessDetailItemViewModel> Details { get; init; } = [];

    public void UpdateFrom(OneCProcessItemViewModel fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);

        Title = fresh.Title;
        Description = fresh.Description;
        ProcessIdText = fresh.ProcessIdText;
        RoleText = fresh.RoleText;
        RelatedServiceName = fresh.RelatedServiceName;
        RelatedServiceDisplayName = fresh.RelatedServiceDisplayName;
        PrimaryPort = fresh.PrimaryPort;
        WorkingSetBytes = fresh.WorkingSetBytes;
        MemoryText = fresh.MemoryText;
        CpuUsagePercent = fresh.CpuUsagePercent;
        CpuText = fresh.CpuText;
        Uptime = fresh.Uptime;
        UptimeText = fresh.UptimeText;
        SearchIndex = fresh.SearchIndex;
        Icon = fresh.Icon;

        ObservableCollectionReconciler.SyncByKey(
            Details,
            fresh.Details,
            static d => d.Title,
            EqualityComparer<OneCProcessDetailItemViewModel>.Default.Equals,
            StringComparer.Ordinal);
    }

    public bool HasSameContent(OneCProcessItemViewModel? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return ProcessId == other.ProcessId
            && string.Equals(ProcessName, other.ProcessName, StringComparison.Ordinal)
            && Kind == other.Kind
            && StartedAtUtc == other.StartedAtUtc
            && string.Equals(Title, other.Title, StringComparison.Ordinal)
            && string.Equals(Description, other.Description, StringComparison.Ordinal)
            && string.Equals(ProcessIdText, other.ProcessIdText, StringComparison.Ordinal)
            && string.Equals(RoleText, other.RoleText, StringComparison.Ordinal)
            && string.Equals(RelatedServiceName, other.RelatedServiceName, StringComparison.Ordinal)
            && string.Equals(RelatedServiceDisplayName, other.RelatedServiceDisplayName, StringComparison.Ordinal)
            && PrimaryPort == other.PrimaryPort
            && WorkingSetBytes == other.WorkingSetBytes
            && string.Equals(MemoryText, other.MemoryText, StringComparison.Ordinal)
            && CpuUsagePercent.Equals(other.CpuUsagePercent)
            && string.Equals(CpuText, other.CpuText, StringComparison.Ordinal)
            && Uptime == other.Uptime
            && string.Equals(UptimeText, other.UptimeText, StringComparison.Ordinal)
            && string.Equals(SearchIndex, other.SearchIndex, StringComparison.Ordinal)
            && Icon == other.Icon
            && Details.SequenceEqual(other.Details);
    }
}
