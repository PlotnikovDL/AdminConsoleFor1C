using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml.Data;

namespace AdminConsoleFor1C.App.Converters;

// Returns a ThemeResource-backed Style instead of a resolved Brush from Application.Current.Resources,
// so table accents and lock icons track runtime RootGrid.RequestedTheme and OS theme changes cleanly.
public sealed class TableCellToneToStyleConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        var tone = value is TableCellTone parsed ? parsed : TableCellTone.Default;
        var mode = parameter as string;

        string key;
        if (string.Equals(mode, "Icon", StringComparison.OrdinalIgnoreCase))
        {
            key = tone switch
            {
                TableCellTone.Critical => "AdminConsoleLockIconCriticalStyle",
                TableCellTone.Attention => "AdminConsoleLockIconAttentionStyle",
                _ => "AdminConsoleLockIconNeutralStyle"
            };
        }
        else if (string.Equals(mode, "Summary", StringComparison.OrdinalIgnoreCase))
        {
            key = tone switch
            {
                TableCellTone.Critical => "AdminConsoleSummaryMetricValueCriticalTextBlockStyle",
                TableCellTone.Attention => "AdminConsoleSummaryMetricValueAttentionTextBlockStyle",
                TableCellTone.Success => "AdminConsoleSummaryMetricValueSuccessTextBlockStyle",
                _ => "AdminConsoleSummaryMetricValueTextBlockStyle"
            };
        }
        else if (string.Equals(mode, "PillBorder", StringComparison.OrdinalIgnoreCase))
        {
            key = tone switch
            {
                TableCellTone.Critical => "AdminConsoleStatusPillCriticalBorderStyle",
                TableCellTone.Attention => "AdminConsoleStatusPillAttentionBorderStyle",
                TableCellTone.Success => "AdminConsoleStatusPillSuccessBorderStyle",
                TableCellTone.Accent => "AdminConsoleStatusPillAccentBorderStyle",
                _ => "AdminConsoleStatusPillNeutralBorderStyle"
            };
        }
        else if (string.Equals(mode, "PillText", StringComparison.OrdinalIgnoreCase))
        {
            key = tone switch
            {
                TableCellTone.Critical => "AdminConsoleStatusPillCriticalTextStyle",
                TableCellTone.Attention => "AdminConsoleStatusPillAttentionTextStyle",
                TableCellTone.Success => "AdminConsoleStatusPillSuccessTextStyle",
                TableCellTone.Accent => "AdminConsoleStatusPillAccentTextStyle",
                _ => "AdminConsoleStatusPillNeutralTextStyle"
            };
        }
        else if (string.Equals(mode, "Right", StringComparison.OrdinalIgnoreCase))
        {
            key = tone switch
            {
                TableCellTone.Critical => "AdminConsoleTableCellRightStatusCriticalTextBlockStyle",
                TableCellTone.Attention => "AdminConsoleTableCellRightStatusAttentionTextBlockStyle",
                TableCellTone.Neutral => "AdminConsoleTableCellRightStatusNeutralTextBlockStyle",
                _ => "AdminConsoleTableCellRightTabularTextStyle"
            };
        }
        else
        {
            key = tone switch
            {
                TableCellTone.Critical => "AdminConsoleTableCellStatusCriticalTextBlockStyle",
                TableCellTone.Attention => "AdminConsoleTableCellStatusAttentionTextBlockStyle",
                TableCellTone.Success => "AdminConsoleTableCellStatusSuccessTextBlockStyle",
                TableCellTone.Accent => "AdminConsoleTableCellStatusAccentTextBlockStyle",
                TableCellTone.Neutral => "AdminConsoleTableCellStatusNeutralTextBlockStyle",
                _ => "AdminConsoleTableCellTextStyle"
            };
        }

        return Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue(key, out var style) == true
            ? style
            : null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
