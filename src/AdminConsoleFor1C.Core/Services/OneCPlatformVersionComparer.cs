namespace AdminConsoleFor1C.Core.Services;

public sealed class OneCPlatformVersionComparer : IComparer<string?>
{
    public static OneCPlatformVersionComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        var leftParsed = Version.TryParse(x?.Trim(), out var leftVersion);
        var rightParsed = Version.TryParse(y?.Trim(), out var rightVersion);

        if (leftParsed && rightParsed)
        {
            var comparison = leftVersion!.CompareTo(rightVersion);
            if (comparison != 0)
            {
                return comparison;
            }
        }
        else if (leftParsed != rightParsed)
        {
            return leftParsed ? 1 : -1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(x?.Trim(), y?.Trim());
    }
}
