using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class RacServerConnectionTesterTests
{
    private const string ClusterId = "11111111-1111-1111-1111-111111111111";

    private static OneCServerConnectionProfile Profile(OneCRasConnectionMode mode = OneCRasConnectionMode.RemoteServer, string user = "") => new()
    {
        Name = "srv", Host = "linux.test", RasMode = mode, RasPort = 1545,
        PlatformVersion = "8.3.27.2170", PlatformDirectory = @"C:\1C\bin", ClusterUser = user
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
