using AdminConsoleFor1C.Core.Settings;

namespace AdminConsoleFor1C.Core.Tests.Settings;

public sealed class AppUpdateModelsTests
{
    private const string ValidHashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string ValidHashB = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    [Fact]
    public void AppSettingsNormalizesAndComparesAutoUpdateFields()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.AutoCheckUpdatesOnStartup);
        Assert.Null(defaults.LastUpdateCheckUtc);

        var offsetTime = new DateTimeOffset(2026, 12, 18, 15, 30, 0, TimeSpan.FromHours(3));
        var normalized = new AppSettings
        {
            AutoCheckUpdatesOnStartup = false,
            LastUpdateCheckUtc = offsetTime
        }.Normalize();

        Assert.False(normalized.AutoCheckUpdatesOnStartup);
        Assert.Equal(TimeSpan.Zero, normalized.LastUpdateCheckUtc!.Value.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 12, 30, 0, TimeSpan.Zero), normalized.LastUpdateCheckUtc);

        Assert.False(defaults.ValueEquals(normalized));
        Assert.True(normalized.ValueEquals(normalized with { LastUpdateCheckUtc = new DateTimeOffset(2026, 12, 18, 12, 30, 0, TimeSpan.Zero) }));
    }

    [Theory]
    [InlineData("sha256:0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF", ValidHashA)]
    [InlineData("  SHA256: 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  ", ValidHashA)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", ValidHashA)]
    [InlineData("\uFEFFsha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", ValidHashA)]
    public void Sha256DigestParserAcceptsValidDigests(string raw, string expected)
    {
        Assert.True(Sha256ChecksumParser.TryParseDigest(raw, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("md5:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("sha256:1234")]
    [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void Sha256DigestParserRejectsInvalidDigests(string? raw)
    {
        Assert.False(Sha256ChecksumParser.TryParseDigest(raw, out _));
    }

    [Fact]
    public void Sha256ChecksumFileParserHandlesStandardFormatsAndRejectsMismatches()
    {
        Assert.True(Sha256ChecksumParser.TryParseChecksumFile(
            $"{ValidHashA.ToUpperInvariant()}  AdminConsoleFor1C-1.4.0-win-x64-setup.exe\r\n",
            "AdminConsoleFor1C-1.4.0-win-x64-setup.exe",
            out var exact));
        Assert.Equal(ValidHashA, exact);

        Assert.True(Sha256ChecksumParser.TryParseChecksumFile(
            $"# comment\n{ValidHashB} *./release/AdminConsoleFor1C-1.4.0-win-x64-portable.zip\n",
            "adminconsolefor1c-1.4.0-win-x64-portable.zip",
            out var binaryMode));
        Assert.Equal(ValidHashB, binaryMode);

        Assert.True(Sha256ChecksumParser.TryParseChecksumFile(
            $"\n  {ValidHashA}  \n",
            "any.exe",
            out var bare));
        Assert.Equal(ValidHashA, bare);

        Assert.True(Sha256ChecksumParser.TryParseChecksumFile(
            $"{ValidHashA}  other.exe\n{ValidHashB}  target.exe\n",
            "target.exe",
            out var multiLine));
        Assert.Equal(ValidHashB, multiLine);

        Assert.True(Sha256ChecksumParser.TryParseChecksumFile(
            $"\uFEFF{ValidHashA}  target.exe\n",
            "target.exe",
            out var withBom));
        Assert.Equal(ValidHashA, withBom);

        Assert.False(Sha256ChecksumParser.TryParseChecksumFile(
            $"{ValidHashA}  other.exe\n",
            "target.exe",
            out _));

        Assert.False(Sha256ChecksumParser.TryParseChecksumFile(
            $"{ValidHashA}  target.exe\n{ValidHashB}  target.exe\n",
            "target.exe",
            out _));

        Assert.False(Sha256ChecksumParser.TryParseChecksumFile(
            "not-a-hash  target.exe\n",
            "target.exe",
            out _));

        Assert.False(Sha256ChecksumParser.TryParseChecksumFile(
            $"{ValidHashA}\n{ValidHashB}\n",
            "target.exe",
            out _));
    }

    [Fact]
    public void AssetSelectorMatchesInstallerPortableAndExcludesTestInstaller()
    {
        var release = new GitHubReleaseInfo(
            "v1.4.0",
            new Version(1, 4, 0, 0),
            "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.4.0",
            "1.4.0",
            DateTimeOffset.UtcNow,
            [
                new GitHubReleaseAsset("AdminConsoleFor1C-InstallationTest-1.4.0-win-x64-setup.exe", "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/test.exe", 10, ValidHashA),
                new GitHubReleaseAsset("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/setup.exe", 100, ValidHashA),
                new GitHubReleaseAsset("AdminConsoleFor1C-1.4.0-win-x64-setup.sha256", "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/setup.sha256", 110),
                new GitHubReleaseAsset("AdminConsoleFor1C-1.4.0-win-x64-portable.zip", "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/portable.zip", 200),
                new GitHubReleaseAsset("AdminConsoleFor1C-1.4.0-win-x64-portable.zip.sha256", "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/portable.zip.sha256", 110)
            ]);

        var installer = AppUpdateAssetSelector.Select(release, AppInstallKind.Installer);
        Assert.NotNull(installer);
        Assert.Equal("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", installer!.PackageAsset.Name);
        Assert.Equal("AdminConsoleFor1C-1.4.0-win-x64-setup.sha256", installer.ChecksumAsset!.Name);
        Assert.Equal(ValidHashA, installer.ExpectedDigestSha256);
        Assert.True(installer.CanVerifyChecksum);

        var portable = AppUpdateAssetSelector.Select(release, AppInstallKind.Portable);
        Assert.NotNull(portable);
        Assert.Equal("AdminConsoleFor1C-1.4.0-win-x64-portable.zip", portable!.PackageAsset.Name);
        Assert.Equal("AdminConsoleFor1C-1.4.0-win-x64-portable.zip.sha256", portable.ChecksumAsset!.Name);
        Assert.True(portable.CanVerifyChecksum);

        Assert.Null(AppUpdateAssetSelector.Select(release, AppInstallKind.Packaged));
        Assert.Null(AppUpdateAssetSelector.Select(release, AppInstallKind.Unknown));
    }

    [Fact]
    public void AssetSelectorReportsCanVerifyChecksumFalseWhenNeitherFileNorDigestPresent()
    {
        var release = new GitHubReleaseInfo(
            "v1.4.0",
            new Version(1, 4, 0, 0),
            "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.4.0",
            null,
            null,
            [
                new GitHubReleaseAsset("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/setup.exe", 100)
            ]);

        var selected = AppUpdateAssetSelector.Select(release, AppInstallKind.Installer);
        Assert.NotNull(selected);
        Assert.False(selected!.CanVerifyChecksum);
    }
}
