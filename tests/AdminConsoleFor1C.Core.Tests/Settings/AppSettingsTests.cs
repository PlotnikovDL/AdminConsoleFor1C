using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Core.Tests.Settings;

public sealed class AppSettingsTests
{
    [Fact]
    public void NormalizeClampsOutOfRangeValuesAndDeduplicatesDirectories()
    {
        var raw = new AppSettings
        {
            Theme = (AppThemePreference)99,
            DataAutoRefreshIntervalSeconds = 1,
            ProcessesAutoRefreshIntervalSeconds = 0,
            RasStartupTimeoutSeconds = 999,
            RacCommandTimeoutSeconds = -5,
            RacCreateInfobaseTimeoutSeconds = 10,
            RasPoolIdleTtlMinutes = 120,
            AdditionalPlatformDirectories =
            [
                "  \"D:\\1cv8\\\"  ",
                "d:\\1cv8",
                "",
                "   ",
                "C:\\bad\npath",
                "C:\\",
                "C:\\\\\\",
                "D:///",
                "////",
                "\\\\server\\share\\",
                "E:/custom/1cv8/8.3.27.2214/bin/"
            ],
            LastSectionTag = "  Infobases  ",
            WindowPlacement = new WindowPlacementSettings { X = 10, Y = 20, Width = 0, Height = -100, IsMaximized = false }
        };

        var normalized = raw.Normalize();

        Assert.Equal(AppThemePreference.System, normalized.Theme);
        Assert.Equal(AppSettings.MinDataAutoRefreshSeconds, normalized.DataAutoRefreshIntervalSeconds);
        Assert.Equal(AppSettings.DefaultProcessesAutoRefreshSeconds, normalized.ProcessesAutoRefreshIntervalSeconds);
        Assert.Equal(AppSettings.MaxRasStartupTimeoutSeconds, normalized.RasStartupTimeoutSeconds);
        Assert.Equal(AppSettings.DefaultRacCommandTimeoutSeconds, normalized.RacCommandTimeoutSeconds);
        Assert.Equal(AppSettings.MinRacCreateInfobaseTimeoutSeconds, normalized.RacCreateInfobaseTimeoutSeconds);
        Assert.Equal(AppSettings.MaxRasPoolIdleTtlMinutes, normalized.RasPoolIdleTtlMinutes);
        Assert.Equal(["D:\\1cv8", "C:\\", "D:/", "\\\\server\\share", "E:/custom/1cv8/8.3.27.2214/bin"], normalized.AdditionalPlatformDirectories);
        Assert.Equal("infobases", normalized.LastSectionTag);
        Assert.Null(normalized.WindowPlacement);
    }

    [Fact]
    public void NormalizePreservesMaximizedFlagWhenSizeIsMissing()
    {
        var normalized = new AppSettings
        {
            WindowPlacement = new WindowPlacementSettings { IsMaximized = true }
        }.Normalize();

        Assert.NotNull(normalized.WindowPlacement);
        Assert.True(normalized.WindowPlacement!.IsMaximized);
        Assert.Null(normalized.WindowPlacement.Width);
        Assert.Null(normalized.WindowPlacement.Height);
    }

    [Fact]
    public void ValueEqualsComparesDirectoriesCaseInsensitively()
    {
        var first = new AppSettings { AdditionalPlatformDirectories = [@"D:\1cv8", @"E:\Tools"] };
        var second = new AppSettings { AdditionalPlatformDirectories = [@"d:\1cv8", @"e:\tools"] };
        var third = new AppSettings { AdditionalPlatformDirectories = [@"D:\1cv8"] };

        Assert.True(first.ValueEquals(second));
        Assert.False(first.ValueEquals(third));
        Assert.False(first.ValueEquals(null));
    }

    [Fact]
    public void ResolveWindowPlacementCentersScaledDefaultWhenNoSavedPlacement()
    {
        var primary = new WindowBounds(0, 0, 1920, 1040);
        var resolved = AppSettings.ResolveWindowPlacement(null, [primary], primary, rasterizationScale: 1.0);

        Assert.Equal(AppSettings.DefaultWindowWidthDip, resolved.Width);
        Assert.Equal(AppSettings.DefaultWindowHeightDip, resolved.Height);
        Assert.Equal((1920 - 1360) / 2, resolved.X);
        Assert.Equal((1040 - 860) / 2, resolved.Y);
        Assert.False(resolved.IsMaximized);
    }

    [Fact]
    public void ResolveWindowPlacementScalesDefaultForHighDpi4KDisplay()
    {
        var primary = new WindowBounds(0, 0, 3840, 2080);
        var resolved = AppSettings.ResolveWindowPlacement(null, [primary], primary, rasterizationScale: 2.0);

        Assert.Equal(2720, resolved.Width);
        Assert.Equal(1720, resolved.Height);
        Assert.False(resolved.IsMaximized);
    }

    [Fact]
    public void ResolveWindowPlacementClampsToSmallWorkArea()
    {
        var primary = new WindowBounds(0, 0, 1024, 640);
        var resolved = AppSettings.ResolveWindowPlacement(null, [primary], primary, rasterizationScale: 1.0);

        Assert.Equal(1024, resolved.Width);
        Assert.Equal(640, resolved.Height);
        Assert.Equal(0, resolved.X);
        Assert.Equal(0, resolved.Y);
    }

    [Fact]
    public void ResolveWindowPlacementPreservesSecondaryMonitorWithNegativeCoordinates()
    {
        var leftMonitor = new WindowBounds(-1920, 0, 1920, 1040);
        var primary = new WindowBounds(0, 0, 1920, 1040);
        var saved = new WindowPlacementSettings { X = -1700, Y = 80, Width = 1400, Height = 900, IsMaximized = true };

        var resolved = AppSettings.ResolveWindowPlacement(saved, [leftMonitor, primary], primary, 1.0);

        Assert.Equal(-1700, resolved.X);
        Assert.Equal(80, resolved.Y);
        Assert.Equal(1400, resolved.Width);
        Assert.Equal(900, resolved.Height);
        Assert.True(resolved.IsMaximized);
    }

    [Fact]
    public void ResolveWindowPlacementFallsBackToPrimaryWhenOffScreen()
    {
        var primary = new WindowBounds(0, 0, 1920, 1040);
        var saved = new WindowPlacementSettings { X = 4200, Y = 200, Width = 1200, Height = 800, IsMaximized = false };

        var resolved = AppSettings.ResolveWindowPlacement(saved, [primary], primary, 1.0);

        Assert.Equal((1920 - 1200) / 2, resolved.X);
        Assert.Equal((1040 - 800) / 2, resolved.Y);
        Assert.Equal(1200, resolved.Width);
        Assert.Equal(800, resolved.Height);
    }

    [Fact]
    public void ResolveWindowPlacementFallsBackWhenBarelyIntersectingEdge()
    {
        var primary = new WindowBounds(0, 0, 1920, 1040);
        var saved = new WindowPlacementSettings { X = 1900, Y = 100, Width = 1200, Height = 800 };

        var resolved = AppSettings.ResolveWindowPlacement(saved, [primary], primary, 1.0);

        Assert.Equal((1920 - 1200) / 2, resolved.X);
        Assert.Equal((1040 - 800) / 2, resolved.Y);
    }

    [Fact]
    public void ResolveWindowPlacementClampsOversizedSavedWindowIntoWorkArea()
    {
        var primary = new WindowBounds(0, 0, 1280, 720);
        var saved = new WindowPlacementSettings { X = -50, Y = -40, Width = 2000, Height = 1200 };

        var resolved = AppSettings.ResolveWindowPlacement(saved, [primary], primary, 1.0);

        Assert.Equal(0, resolved.X);
        Assert.Equal(0, resolved.Y);
        Assert.Equal(1280, resolved.Width);
        Assert.Equal(720, resolved.Height);
    }

    [Theory]
    [InlineData("v1.3.0", 1, 3, 0, 0)]
    [InlineData("V2.4.5.10", 2, 4, 5, 10)]
    [InlineData("1.2.0-beta.1", 1, 2, 0, 0)]
    [InlineData("1.2.0+abc123", 1, 2, 0, 0)]
    [InlineData("1.4", 1, 4, 0, 0)]
    public void ReleaseVersionParserParsesValidTags(string raw, int major, int minor, int build, int revision)
    {
        Assert.True(ReleaseVersionParser.TryParse(raw, out var version));
        Assert.Equal(new Version(major, minor, build, revision), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("release")]
    [InlineData("v")]
    public void ReleaseVersionParserRejectsInvalidTags(string? raw)
    {
        Assert.False(ReleaseVersionParser.TryParse(raw, out _));
    }

    [Fact]
    public void ReleaseVersionParserComparesThreeAndFourPartVersions()
    {
        Assert.Equal(0, ReleaseVersionParser.Compare(new Version(1, 2, 0), new Version(1, 2, 0, 0)));
        Assert.True(ReleaseVersionParser.Compare(new Version(1, 3, 0), new Version(1, 2, 9, 9)) > 0);
        Assert.Equal("1.2.0", ReleaseVersionParser.FormatShort(new Version(1, 2, 0, 0)));
        Assert.Equal("1.2.0.5", ReleaseVersionParser.FormatShort(new Version(1, 2, 0, 5)));
    }

    [Fact]
    public void NormalizeAndValueEqualsHandleTableVisibleColumns()
    {
        var raw = new AppSettings
        {
            TableVisibleColumns = new Dictionary<string, IReadOnlyList<string>>
            {
                ["  Sessions  "] = ["User", "user", "CPU", "", "bad\ncol", "  ram  "],
                ["emptyTable"] = ["", "   "],
                ["bad\tkey"] = ["a"],
                ["Infobases"] = ["name", "platform"]
            }
        };

        var normalized = raw.Normalize();
        Assert.Equal(2, normalized.TableVisibleColumns.Count);
        Assert.Equal(["CPU", "ram", "User"], normalized.TableVisibleColumns["sessions"]);
        Assert.Equal(["name", "platform"], normalized.TableVisibleColumns["infobases"]);

        var reordered = new AppSettings
        {
            TableVisibleColumns = new Dictionary<string, IReadOnlyList<string>>
            {
                ["INFOBASES"] = ["PLATFORM", "NAME"],
                ["sessions"] = ["ram", "user", "cpu"]
            }
        };
        var different = new AppSettings
        {
            TableVisibleColumns = new Dictionary<string, IReadOnlyList<string>>
            {
                ["sessions"] = ["user"]
            }
        };

        Assert.True(normalized.ValueEquals(reordered));
        Assert.False(normalized.ValueEquals(different));
        Assert.False(normalized.ValueEquals(new AppSettings()));
    }
}
