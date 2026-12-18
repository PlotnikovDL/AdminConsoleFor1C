using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml.Data;

namespace AdminConsoleFor1C.App.Converters;

// Returns a ThemeResource-backed TextBlock Style instead of a resolved Brush from Application.Current.Resources,
// so expiration and status labels follow runtime RootGrid.RequestedTheme and OS theme changes cleanly.
public sealed class LicenseExpirationStateToStyleConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        var isSummary = string.Equals(parameter as string, "Summary", StringComparison.OrdinalIgnoreCase);
        var state = value is OneCLicenseExpirationState parsed ? parsed : OneCLicenseExpirationState.None;

        var key = isSummary
            ? state switch
            {
                OneCLicenseExpirationState.Expired => "AdminConsoleSummaryMetricValueCriticalTextBlockStyle",
                OneCLicenseExpirationState.ExpiringSoon => "AdminConsoleSummaryMetricValueAttentionTextBlockStyle",
                _ => "AdminConsoleSummaryMetricValueTextBlockStyle"
            }
            : state switch
            {
                OneCLicenseExpirationState.Expired => "AdminConsoleTableCellStatusCriticalTextBlockStyle",
                OneCLicenseExpirationState.ExpiringSoon => "AdminConsoleTableCellStatusAttentionTextBlockStyle",
                OneCLicenseExpirationState.Perpetual or OneCLicenseExpirationState.None => "AdminConsoleTableCellStatusNeutralTextBlockStyle",
                _ => "AdminConsoleTableCellTabularTextStyle"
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
