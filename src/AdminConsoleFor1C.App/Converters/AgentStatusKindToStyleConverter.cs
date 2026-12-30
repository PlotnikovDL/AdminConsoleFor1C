using AdminConsoleFor1C.App.ViewModels;
using Microsoft.UI.Xaml.Data;

namespace AdminConsoleFor1C.App.Converters;

// Returns a ThemeResource-backed TextBlock or Border Style instead of a resolved Brush from Application.Current.Resources,
// so status labels and pills follow runtime RootGrid.RequestedTheme and OS theme changes cleanly.
public sealed class AgentStatusKindToStyleConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        var kind = value is AgentStatusKind k ? k : AgentStatusKind.Neutral;
        var mode = parameter as string;

        var key = mode switch
        {
            "PillBorder" => kind switch
            {
                AgentStatusKind.Success => "AdminConsoleStatusPillSuccessBorderStyle",
                AgentStatusKind.Attention => "AdminConsoleStatusPillAttentionBorderStyle",
                AgentStatusKind.Critical => "AdminConsoleStatusPillCriticalBorderStyle",
                _ => "AdminConsoleStatusPillNeutralBorderStyle"
            },
            "PillText" => kind switch
            {
                AgentStatusKind.Success => "AdminConsoleStatusPillSuccessTextStyle",
                AgentStatusKind.Attention => "AdminConsoleStatusPillAttentionTextStyle",
                AgentStatusKind.Critical => "AdminConsoleStatusPillCriticalTextStyle",
                _ => "AdminConsoleStatusPillNeutralTextStyle"
            },
            _ => kind switch
            {
                AgentStatusKind.Success => "AdminConsoleSummaryStatusSuccessTextBlockStyle",
                AgentStatusKind.Attention => "AdminConsoleSummaryStatusAttentionTextBlockStyle",
                AgentStatusKind.Critical => "AdminConsoleSummaryStatusCriticalTextBlockStyle",
                _ => "AdminConsoleSummaryStatusNeutralTextBlockStyle"
            }
        };

        return Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue(key, out var style) == true
            ? style
            : null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}
