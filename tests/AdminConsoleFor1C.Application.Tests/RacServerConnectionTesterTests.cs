using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class RacServerConnectionTesterTests
{
    private const string ClusterId = "11111111-1111-1111-1111-111111111111";

    private static OneCServerConnectionProfile Profile(
        OneCRasConnectionMode mode = OneCRasConnectionMode.RemoteServer,
        string user = "",
        string version = "8.3.27.2170") => new()
    {
        Name = "srv", Host = "linux.test", RasMode = mode, RasPort = 1545,
        PlatformVersion = version, PlatformDirectory = @"C:\1C\bin", ClusterUser = user
    };

    [Fact]
    public async Task ReportsSuccessWithPatchWarningAndRedactsAuthErrors()
    {
        var tester = new RacServerConnectionTester(new FakeFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2214",
            "cluster" => $"cluster : {ClusterId}\nname : Main\n",
            _ => ""
        }));

        var ok = await tester.TestAsync(Profile(), null);
        Assert.True(ok.Success);
        Assert.Equal("8.3.27.2214", ok.AgentVersion);
        Assert.Equal(1, ok.ClusterCount);
        Assert.Contains("RAS: linux.test:1545", ok.Message);
        Assert.Contains("Версия RAS: 8.3.27.2214", ok.Message);
        Assert.NotNull(ok.Warning);

        const string secret = "top-secret-cluster-pwd";
        var authFailTester = new RacServerConnectionTester(new FakeFactory(args => args[0] switch
        {
            "agent" => "version : 8.3.27.2170",
            "cluster" => $"cluster : {ClusterId}\nname : Main\n",
            _ => throw new InvalidOperationException($"Auth denied for {secret}")
        }));

        var denied = await authFailTester.TestAsync(Profile(user: "Admin"), secret);
        Assert.False(denied.Success);
        Assert.Contains("Admin", denied.Message);
        Assert.DoesNotContain(secret, denied.Message);
    }

    [Theory]
    [InlineData("8.3.15.1869")]
    [InlineData("8.3.23.2040")]
    public async Task LocalManagedStartsWithClusterListWithoutAgentVersion(string version)
    {
        var commands = new List<IReadOnlyList<string>>();
        var tester = new RacServerConnectionTester(new FakeFactory(args =>
        {
            commands.Add(args);
            return args[0] == "cluster"
                ? $"cluster : {ClusterId}\nname : Main\n"
                : throw new InvalidOperationException("Unexpected command: " + string.Join(' ', args));
        }));

        var ok = await tester.TestAsync(Profile(OneCRasConnectionMode.LocalManaged, version: version), null);
        Assert.True(ok.Success);
        Assert.Equal(version, ok.AgentVersion);
        Assert.Null(ok.Warning);
        Assert.Equal(1, ok.ClusterCount);
        Assert.Contains("Агент: linux.test:1540", ok.Message);
        Assert.Contains($"Платформа: {version}", ok.Message);
        Assert.Equal(["cluster", "list"], Assert.Single(commands));
    }

    [Fact]
    public async Task RemoteServerBelow8316SkipsAgentVersionAndNotesItInMessage()
    {
        var commands = new List<IReadOnlyList<string>>();
        var tester = new RacServerConnectionTester(new FakeFactory(args =>
        {
            commands.Add(args);
            return args[0] == "cluster"
                ? $"cluster : {ClusterId}\nname : Main\n"
                : "1C:Enterprise 8.3 Remote Administrative Client Utility\nИспользование:\n";
        }));

        var ok = await tester.TestAsync(Profile(OneCRasConnectionMode.RemoteServer, version: "8.3.15.1869"), null);
        Assert.True(ok.Success);
        Assert.Null(ok.AgentVersion);
        Assert.Null(ok.Warning);
        Assert.Equal(1, ok.ClusterCount);
        Assert.Contains("Платформа: 8.3.15.1869", ok.Message);
        Assert.Contains("8.3.16", ok.Message);
        Assert.Equal(["cluster", "list"], Assert.Single(commands));

        var authFailTester = new RacServerConnectionTester(new FakeFactory(args => args[0] switch
        {
            "cluster" => $"cluster : {ClusterId}\nname : Main\n",
            _ => throw new InvalidOperationException("Auth denied")
        }));
        var denied = await authFailTester.TestAsync(Profile(OneCRasConnectionMode.RemoteServer, user: "Admin", version: "8.3.15.1869"), "pwd");
        Assert.False(denied.Success);
        Assert.Null(denied.AgentVersion);
    }

    [Fact]
    public async Task RemoteServerAt8316RunsAgentVersionBeforeClusterList()
    {
        var commands = new List<IReadOnlyList<string>>();
        var tester = new RacServerConnectionTester(new FakeFactory(args =>
        {
            commands.Add(args);
            return args[0] switch
            {
                "agent" => "8.3.16.0\n",
                "cluster" => $"cluster : {ClusterId}\nname : Main\n",
                _ => throw new InvalidOperationException("Unexpected command: " + string.Join(' ', args))
            };
        }));

        var ok = await tester.TestAsync(Profile(OneCRasConnectionMode.RemoteServer, version: "8.3.16.0"), null);
        Assert.True(ok.Success);
        Assert.Equal("8.3.16.0", ok.AgentVersion);
        Assert.Contains("Версия RAS: 8.3.16.0", ok.Message);
        Assert.Equal(2, commands.Count);
        Assert.Equal(["agent", "version"], commands[0]);
        Assert.Equal(["cluster", "list"], commands[1]);
    }

    [Fact]
    public async Task LocalManagedClusterListFailureReturnsRedactedError()
    {
        const string secret = "local-secret-pwd";
        var tester = new RacServerConnectionTester(new FakeFactory(_ =>
            throw new InvalidOperationException($"Несовместимая версия протокола ({secret})")));

        var failed = await tester.TestAsync(Profile(OneCRasConnectionMode.LocalManaged, version: "8.3.23.2040"), secret);
        Assert.False(failed.Success);
        Assert.Null(failed.AgentVersion);
        Assert.Contains("Несовместимая версия протокола", failed.Message);
        Assert.DoesNotContain(secret, failed.Message);
    }

    private sealed class FakeFactory(Func<IReadOnlyList<string>, string> respond) : IOneCRasSessionFactory
    {
        public Task<IOneCRasSession> OpenAsync(OneCServerConnectionProfile profile, CancellationToken cancellationToken)
            => Task.FromResult<IOneCRasSession>(new FakeSession(respond));
    }

    private sealed class FakeSession(Func<IReadOnlyList<string>, string> respond) : IOneCRasSession
    {
        public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
            => Task.FromResult(respond(arguments));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
