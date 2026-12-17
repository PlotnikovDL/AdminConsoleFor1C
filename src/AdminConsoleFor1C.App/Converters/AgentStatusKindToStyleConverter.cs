using AdminConsoleFor1C.App.ViewModels;
using Microsoft.UI.Xaml.Data;

namespace AdminConsoleFor1C.App.Converters;

// Returns a ThemeResource-backed TextBlock Style instead of a resolved Brush from Application.Current.Resources,
// so status labels follow runtime RootGrid.RequestedTheme and OS theme changes cleanly.
public sealed class AgentStatusKindToStyleConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        var key = value is AgentStatusKind kind ? kind switch
        {
            AgentStatusKind.Success => "AdminConsoleSummaryStatusSuccessTextBlockStyle",
            AgentStatusKind.Attention => "AdminConsoleSummaryStatusAttentionTextBlockStyle",
            AgentStatusKind.Critical => "AdminConsoleSummaryStatusCriticalTextBlockStyle",
            _ => "AdminConsoleSummaryStatusNeutralTextBlockStyle"
        } : "AdminConsoleSummaryStatusNeutralTextBlockStyle";

        return Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue(key, out var style) == true
            ? style
            : null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}
