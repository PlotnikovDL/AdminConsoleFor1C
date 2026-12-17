using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Core.Tests.Services;

public sealed class OneCPlatformVersionComparerTests
{
    [Fact]
    public void SortsVersionsNumericallyWithNullAndInvalidFirst()
    {
        string?[] input = ["8.3.10.20", "8.3.9.100", "8.3.27.1000", "8.3.27.999", null, "unknown", "8.5.1.10"];

        var sorted = input.OrderBy(static v => v, OneCPlatformVersionComparer.Instance).ToArray();

        string?[] expected = [null, "unknown", "8.3.9.100", "8.3.10.20", "8.3.27.999", "8.3.27.1000", "8.5.1.10"];
        Assert.Equal<IEnumerable<string?>>(expected, sorted);
    }
}
