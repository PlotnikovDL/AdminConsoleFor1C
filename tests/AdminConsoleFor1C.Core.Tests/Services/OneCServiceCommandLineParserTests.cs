using AdminConsoleFor1C.Core.Services;

namespace AdminConsoleFor1C.Core.Tests.Services;

public sealed class OneCServiceCommandLineParserTests
{
    [Fact]
    public void Parse_ReturnsExecutablePathAndArguments_WhenPathIsQuoted()
    {
        var commandLine = OneCServiceCommandLineParser.Parse(
            "\"C:\\Program Files\\1cv8\\8.5.1.100\\bin\\ragent.exe\" -srvc -agent -port 1540");

        Assert.Equal("C:\\Program Files\\1cv8\\8.5.1.100\\bin\\ragent.exe", commandLine.ExecutablePath);
        Assert.Equal("-srvc -agent -port 1540", commandLine.Arguments);
    }

    [Fact]
    public void GetOptionValue_ReturnsValues_ForDashArguments()
    {
        const string arguments = "-srvc -agent -regport 1541 -port 1540 -range 1560:1591 -d \"C:\\Program Files\\1cv8\\srvinfo\\1540\" -debugServerPort 1550";

        Assert.Equal("1540", OneCServiceCommandLineParser.GetOptionValue(arguments, "port"));
        Assert.Equal("1541", OneCServiceCommandLineParser.GetOptionValue(arguments, "regport"));
        Assert.Equal("1560:1591", OneCServiceCommandLineParser.GetOptionValue(arguments, "range"));
        Assert.Equal("C:\\Program Files\\1cv8\\srvinfo\\1540", OneCServiceCommandLineParser.GetOptionValue(arguments, "d"));
        Assert.Equal("1550", OneCServiceCommandLineParser.GetOptionValue(arguments, "debugserverport"));
    }

    [Fact]
    public void GetOptionValue_ReturnsValues_ForSlashArguments()
    {
        const string arguments = "/srvc /agent /regport 2541 /port 2540 /range 2560:2591 /d \"c:\\cluster data\"";

        Assert.Equal("2540", OneCServiceCommandLineParser.GetOptionValue(arguments, "port"));
        Assert.Equal("2541", OneCServiceCommandLineParser.GetOptionValue(arguments, "regport"));
        Assert.Equal("2560:2591", OneCServiceCommandLineParser.GetOptionValue(arguments, "range"));
        Assert.Equal("c:\\cluster data", OneCServiceCommandLineParser.GetOptionValue(arguments, "d"));
    }

    [Fact]
    public void GetOptionValue_ReturnsValue_ForLongArgumentWithEquals()
    {
        const string arguments = "cluster --service --port=1545 localhost:1540";

        Assert.Equal("1545", OneCServiceCommandLineParser.GetOptionValue(arguments, "port"));
    }

    [Fact]
    public void GetVersionFromExecutablePath_ReturnsVersion_From1CPath()
    {
        var version = OneCServiceCommandLineParser.GetVersionFromExecutablePath(
            "C:\\Program Files\\1cv8\\8.5.1.100\\bin\\ras.exe");

        Assert.Equal("8.5.1.100", version);
    }

    [Theory]
    [InlineData(@"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe", OneCServiceKind.ServerAgent)]
    [InlineData(@"C:\Program Files\1cv8\8.3.27.2170\bin\RAS.EXE", OneCServiceKind.AdministrationServer)]
    [InlineData(@"C:\Program Files\1cv8\8.3.27.2170\bin\dbgs.exe", OneCServiceKind.DebugServer)]
    [InlineData(@"C:\Program Files\1cv8\8.3.27.2170\bin\crserver.exe", OneCServiceKind.RepositoryServer)]
    [InlineData(@"C:\Program Files\1cv8\8.5.1.100\bin\ibsrv.exe", OneCServiceKind.StandaloneServer)]
    public void GetKind_And_IsProbablyOneCService_MatchKnownExecutables(string executablePath, OneCServiceKind expected)
    {
        Assert.Equal(expected, OneCServiceCommandLineParser.GetKind("CustomName", "Custom Display", executablePath));
        Assert.True(OneCServiceCommandLineParser.IsProbablyOneCService("CustomName", "Custom Display", executablePath));
    }

    [Theory]
    [InlineData("CDPUserSvc_1c2a3b", "Connected Devices Platform User Service_1c2a3b", @"C:\Windows\system32\svchost.exe")]
    [InlineData("OneSyncSvc_1c4f2", "Sync Host_1c4f2", @"C:\Windows\system32\svchost.exe")]
    [InlineData("1C:Enterprise Fake", "Служба 1С", @"C:\Program Files\1cv8\8.3.27.2170\bin\helper.exe")]
    [InlineData("1cv8-backup", "1C Backup", @"C:\Tools\ragent.exe.bak")]
    [InlineData("1cv8-wrapper", "1C Wrapper", @"C:\Tools\my-ragent.exe")]
    [InlineData("1cv8-null", "1C Null", null)]
    [InlineData("1cv8-empty", "1C Empty", "   ")]
    public void GetKind_And_IsProbablyOneCService_RejectNonOneCExecutables(string name, string display, string? executablePath)
    {
        Assert.Equal(OneCServiceKind.Unknown, OneCServiceCommandLineParser.GetKind(name, display, executablePath));
        Assert.False(OneCServiceCommandLineParser.IsProbablyOneCService(name, display, executablePath));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\svchost.exe -k ragent.exe", @"C:\Windows\System32\svchost.exe")]
    [InlineData(@"C:\Windows\System32\cmd /c ragent.exe", null)]
    [InlineData(@"powershell -File ragent.exe", null)]
    [InlineData(@"C:\Tools\ragent.exe.bak", null)]
    [InlineData("\"C:\\Program Files\\1cv8\\ragent.exe", null)]
    [InlineData(@"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe -srvc -agent", @"C:\Program Files\1cv8\8.3.27.2170\bin\ragent.exe")]
    public void Parse_HandlesUnquotedAndMaliciousCommandLines(string commandLine, string? expectedExecutable)
    {
        var parsed = OneCServiceCommandLineParser.Parse(commandLine);
        Assert.Equal(expectedExecutable, parsed.ExecutablePath);
    }
}
