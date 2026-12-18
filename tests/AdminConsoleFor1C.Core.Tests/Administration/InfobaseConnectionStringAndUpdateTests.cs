using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Core.Tests.Administration;

public sealed class InfobaseConnectionStringAndUpdateTests
{
    private static OneCServerConnectionProfile Profile(string host) => new()
    {
        Name = host,
        Host = host,
        AgentPort = 1540,
        PlatformDirectory = @"C:\1cv8\8.3.27.2214\bin",
        PlatformVersion = "8.3.27.2214"
    };

    private static OneCClusterInfo Cluster(string? host, int? port = 1541) => new()
    {
        Uuid = "11111111-1111-1111-1111-111111111111",
        Host = host,
        Port = port
    };

    [Theory]
    [InlineData("srv-1c", null, "UT_PROD", "Srvr=\"srv-1c\";Ref=\"UT_PROD\";")]
    [InlineData("srv-1c", 1541, "UT_PROD", "Srvr=\"srv-1c\";Ref=\"UT_PROD\";")]
    [InlineData("srv-1c", 2541, "UT_PROD", "Srvr=\"srv-1c:2541\";Ref=\"UT_PROD\";")]
    [InlineData("::1", 1541, "TestBase", "Srvr=\"[::1]\";Ref=\"TestBase\";")]
    [InlineData("::1", 3541, "TestBase", "Srvr=\"[::1]:3541\";Ref=\"TestBase\";")]
    [InlineData("[2001:db8::1]", 4541, "Test Base", "Srvr=\"[2001:db8::1]:4541\";Ref=\"Test Base\";")]
    [InlineData("srv-1c", 1541, "Base \"A\"", "Srvr=\"srv-1c\";Ref=\"Base \"\"A\"\"\";")]
    public void FormatsConnectionStringAndEscapesQuotes(string host, int? port, string name, string expected)
    {
        Assert.Equal(expected, OneCInfobaseConnectionString.Format(host, port, name));
    }

    [Theory]
    [InlineData(null, 1541, "Base")]
    [InlineData("   ", 1541, "Base")]
    [InlineData("srv", 1541, null)]
    [InlineData("srv", 1541, "   ")]
    [InlineData("srv\n1", 1541, "Base")]
    [InlineData("srv", 1541, "Base\r\n1")]
    [InlineData("srv", 1541, "Base\0")]
    [InlineData("srv", 0, "Base")]
    [InlineData("srv", -1, "Base")]
    [InlineData("srv", 70000, "Base")]
    public void RejectsInvalidConnectionStringInputs(string? host, int? port, string? name)
    {
        Assert.Throws<ArgumentException>(() => OneCInfobaseConnectionString.Format(host, port, name));
    }

    [Theory]
    [InlineData("remote.example", "localhost", "WORKSTATION", "remote.example")]
    [InlineData("10.0.0.5", "127.0.0.1", "WORKSTATION", "10.0.0.5")]
    [InlineData("10.0.0.5", "::1", "WORKSTATION", "10.0.0.5")]
    [InlineData("10.0.0.5", "127.0.1.1", "WORKSTATION", "10.0.0.5")]
    [InlineData("10.0.0.5", "WORKSTATION", "WORKSTATION", "10.0.0.5")]
    [InlineData("10.0.0.5", "app-node-1", "WORKSTATION", "app-node-1")]
    [InlineData("10.0.0.5", null, "WORKSTATION", "10.0.0.5")]
    [InlineData("localhost", "localhost", "WORKSTATION", "localhost")]
    [InlineData("localhost", "WORKSTATION", "WORKSTATION", "WORKSTATION")]
    public void ResolvesRemoteProfileHostWhenClusterHostIsLocal(string profileHost, string? clusterHost, string machine, string expected)
    {
        var resolved = OneCInfobaseConnectionString.ResolveHost(Profile(profileHost), Cluster(clusterHost), machine);
        Assert.Equal(expected, resolved);
    }

    [Fact]
    public void BuildsLaunchArgumentsAndExecutableNames()
    {
        Assert.Equal("1cv8c.exe", OneCInfobaseConnectionString.GetExecutableFileName(OneCClientLaunchMode.ThinClient));
        Assert.Equal("1cv8.exe", OneCInfobaseConnectionString.GetExecutableFileName(OneCClientLaunchMode.ThickClient));
        Assert.Equal("1cv8.exe", OneCInfobaseConnectionString.GetExecutableFileName(OneCClientLaunchMode.Designer));

        Assert.Equal(
            ["ENTERPRISE", "/S", "srv/Base"],
            OneCInfobaseConnectionString.BuildLaunchArguments(OneCClientLaunchMode.ThinClient, "srv", 1541, "Base"));
        Assert.Equal(
            ["ENTERPRISE", "/S", "srv:2541/Base"],
            OneCInfobaseConnectionString.BuildLaunchArguments(OneCClientLaunchMode.ThickClient, "srv", 2541, "Base"));
        Assert.Equal(
            ["DESIGNER", "/S", "[::1]:3541/My Base"],
            OneCInfobaseConnectionString.BuildLaunchArguments(OneCClientLaunchMode.Designer, "::1", 3541, "My Base"));
    }

    [Theory]
    [InlineData("srv", "bad/name")]
    [InlineData("srv", "bad\\name")]
    [InlineData("srv", "bad\"name")]
    [InlineData("srv", "bad\nname")]
    [InlineData("bad/host", "Base")]
    public void RejectsUnsafeCharactersInLaunchArguments(string host, string name)
    {
        Assert.Throws<ArgumentException>(() =>
            OneCInfobaseConnectionString.BuildLaunchArguments(OneCClientLaunchMode.ThinClient, host, 1541, name));
    }

    [Fact]
    public void UpdateOptionsValidatesDatabaseFieldsAndAllowsPasswordOnlyChange()
    {
        var empty = new OneCInfobaseUpdateOptions();
        Assert.False(empty.HasChanges);
        Assert.Throws<ArgumentException>(() => empty.Validate());
        empty.Validate(hasDatabasePasswordChange: true);

        foreach (var dbms in new[] { "MSSQLServer", "PostgreSQL", "IBMDB2", "OracleDatabase" })
        {
            var valid = new OneCInfobaseUpdateOptions { Dbms = dbms, DbServer = "sql", DbName = "db", DbUser = "" };
            Assert.True(valid.HasChanges);
            valid.Validate();
        }

        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { Dbms = "MySQL" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { Dbms = "postgresql" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DbServer = "" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DbServer = " sql " }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DbServer = "sql\n1" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DbName = "   " }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DbName = " db" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DbName = "db\t1" }.Validate());
        Assert.Throws<ArgumentException>(() => new OneCInfobaseUpdateOptions { DbUser = "sa\0" }.Validate());
    }
}
