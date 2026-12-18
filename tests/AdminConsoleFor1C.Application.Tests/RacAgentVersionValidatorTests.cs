using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class RacAgentVersionValidatorTests
{
    private const string RacHelpOutput =
        "1C:Enterprise 8.3 Remote Administrative Client Utility\nИспользование:\n\trac help [options] [arguments]\n"
        + "Поддерживаемые режимы:\ncluster\n";

    private static OneCServerConnectionProfile Profile(
        string version = "8.3.27.2170",
        OneCRasConnectionMode mode = OneCRasConnectionMode.RemoteServer) => new()
    {
        Name = "srv",
        Host = "srv.test",
        RasMode = mode,
        PlatformVersion = version,
        PlatformDirectory = @"C:\1C\bin"
    };

    [Fact]
    public async Task ExactMatchReturnsNoWarning()
    {
        string[]? captured = null;
        var result = await RacAgentVersionValidator.CheckAsync(
            (args, _) => { captured = args; return Task.FromResult("version : 8.3.27.2170\n"); },
            Profile(),
            CancellationToken.None,
            allowPatchMismatch: false);
        Assert.NotNull(captured);
        Assert.Equal(["agent", "version"], captured);
        Assert.Equal("8.3.27.2170", result.AgentVersion);
        Assert.Null(result.Warning);
        Assert.True(result.IsVerified);
    }

    [Fact]
    public async Task PatchMismatchAllowedOnReadWithWarningAndRejectedOnMutation()
    {
        var readResult = await RacAgentVersionValidator.CheckAsync(
            (_, _) => Task.FromResult("version : 8.3.27.2214\n"), Profile("8.3.27.2170"), CancellationToken.None, allowPatchMismatch: true);
        Assert.Equal("8.3.27.2214", readResult.AgentVersion);
        Assert.NotNull(readResult.Warning);
        Assert.Contains("8.3.27.2214", readResult.Warning);
        Assert.True(readResult.IsVerified);

        await Assert.ThrowsAsync<InvalidOperationException>(() => RacAgentVersionValidator.CheckAsync(
            (_, _) => Task.FromResult("version : 8.3.27.2214\n"), Profile("8.3.27.2170"), CancellationToken.None, allowPatchMismatch: false));
    }

    [Theory]
    [InlineData("8.3.26.2170")]
    [InlineData("8.5.1.1343")]
    [InlineData("unrecognized")]
    [InlineData("")]
    [InlineData(RacHelpOutput)]
    [InlineData("1C:Enterprise 8.3.15.1869 Remote Administrative Client Utility\nИспользование:\n")]
    public async Task ReleaseMinorOrHelpOutputRejectedOnRemoteServer8316AndNewer(string output)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RacAgentVersionValidator.CheckAsync(
            (_, _) => Task.FromResult(output), Profile("8.3.27.2170"), CancellationToken.None, allowPatchMismatch: true));
        if (!System.Text.RegularExpressions.Regex.IsMatch(output, @"^\d+\.\d+\.\d+\.\d+$"))
        {
            Assert.Contains("RAS", ex.Message);
            Assert.DoesNotContain("агента", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("8.3.16.0")]
    [InlineData("8.3.16.1030")]
    [InlineData("8.3.23.2040")]
    [InlineData("8.5.1.1529")]
    public async Task RemoteServerAtOrAbove8316RunsAgentVersion(string version)
    {
        var calls = 0;
        var result = await RacAgentVersionValidator.CheckAsync(
            (args, _) =>
            {
                calls++;
                Assert.Equal(["agent", "version"], args);
                return Task.FromResult(version + "\n");
            },
            Profile(version, OneCRasConnectionMode.RemoteServer),
            CancellationToken.None,
            allowPatchMismatch: false);

        Assert.Equal(1, calls);
        Assert.Equal(version, result.AgentVersion);
        Assert.Null(result.Warning);
        Assert.True(result.IsVerified);
    }

    [Theory]
    [InlineData("8.2.19.130", true)]
    [InlineData("8.2.19.130", false)]
    [InlineData("8.3.15.1869", true)]
    [InlineData("8.3.15.1869", false)]
    [InlineData("8.3.15.9999", false)]
    public async Task RemoteServerBelow8316SkipsAgentVersionEvenIfRacWouldPrintHelp(string version, bool allowPatchMismatch)
    {
        var calls = 0;
        var result = await RacAgentVersionValidator.CheckAsync(
            (_, _) => { calls++; return Task.FromResult(RacHelpOutput); },
            Profile(version, OneCRasConnectionMode.RemoteServer),
            CancellationToken.None,
            allowPatchMismatch);

        Assert.Equal(0, calls);
        Assert.Equal(version, result.AgentVersion);
        Assert.Null(result.Warning);
        Assert.False(result.IsVerified);
    }

    [Theory]
    [InlineData("8.3.15.1869", true)]
    [InlineData("8.3.15.1869", false)]
    [InlineData("8.3.16.1030", false)]
    [InlineData("8.3.23.2040", true)]
    [InlineData("8.3.27.2170", false)]
    [InlineData("8.5.1.1529", false)]
    public async Task LocalManagedAlwaysSkipsAgentVersion(string version, bool allowPatchMismatch)
    {
        var calls = 0;
        var result = await RacAgentVersionValidator.CheckAsync(
            (_, _) => { calls++; throw new InvalidOperationException("agent version must not be called in LocalManaged."); },
            Profile(version, OneCRasConnectionMode.LocalManaged),
            CancellationToken.None,
            allowPatchMismatch);

        Assert.Equal(0, calls);
        Assert.Equal(version, result.AgentVersion);
        Assert.Null(result.Warning);
        Assert.False(result.IsVerified);
    }

    [Theory]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.3", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, " 8.3 ", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.2", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.3.15", false)]
    [InlineData(OneCRasConnectionMode.RemoteServer, " 8.3.15.1869 ", false)]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.3.15.1869-beta", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.3.16", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.3.16.0", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, "not-a-version", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, "", true)]
    [InlineData(OneCRasConnectionMode.RemoteServer, null, true)]
    [InlineData(OneCRasConnectionMode.LocalManaged, "not-a-version", false)]
    public void ShouldCheckVersionHandlesBoundariesAndInvalidStrings(OneCRasConnectionMode mode, string? version, bool expected)
    {
        Assert.Equal(expected, RacAgentVersionValidator.ShouldCheckVersion(Profile(version!, mode)));
    }

    [Theory]
    [InlineData(OneCRasConnectionMode.LocalManaged, "8.3.27.2170")]
    [InlineData(OneCRasConnectionMode.RemoteServer, "8.3.15.1869")]
    public async Task SkippedCheckStillHonorsCancelledToken(OneCRasConnectionMode mode, string version)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => RacAgentVersionValidator.CheckAsync(
            (_, _) => throw new InvalidOperationException("Should not execute."),
            Profile(version, mode),
            cts.Token));
    }
}
