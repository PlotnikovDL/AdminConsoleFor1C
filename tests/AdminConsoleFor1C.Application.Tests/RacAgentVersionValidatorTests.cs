using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class RacAgentVersionValidatorTests
{
    private static OneCServerConnectionProfile Profile(string version = "8.3.27.2170") => new()
    {
        Name = "srv", Host = "srv.test", PlatformVersion = version, PlatformDirectory = @"C:\1C\bin"
    };

    [Fact]
    public async Task ExactMatchReturnsNoWarning()
    {
        var result = await RacAgentVersionValidator.CheckAsync(
            (_, _) => Task.FromResult("version : 8.3.27.2170\n"), Profile(), CancellationToken.None, allowPatchMismatch: false);
        Assert.Equal("8.3.27.2170", result.AgentVersion);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task PatchMismatchAllowedOnReadWithWarningAndRejectedOnMutation()
    {
        var readResult = await RacAgentVersionValidator.CheckAsync(
            (_, _) => Task.FromResult("version : 8.3.27.2214\n"), Profile("8.3.27.2170"), CancellationToken.None, allowPatchMismatch: true);
        Assert.Equal("8.3.27.2214", readResult.AgentVersion);
        Assert.NotNull(readResult.Warning);
        Assert.Contains("8.3.27.2214", readResult.Warning);

        await Assert.ThrowsAsync<InvalidOperationException>(() => RacAgentVersionValidator.CheckAsync(
            (_, _) => Task.FromResult("version : 8.3.27.2214\n"), Profile("8.3.27.2170"), CancellationToken.None, allowPatchMismatch: false));
    }

    [Theory]
    [InlineData("8.3.26.2170")]
    [InlineData("8.5.1.1343")]
    [InlineData("unrecognized")]
    public async Task ReleaseOrMinorMismatchRejectedEvenOnRead(string version)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => RacAgentVersionValidator.CheckAsync(
            (_, _) => Task.FromResult(version), Profile("8.3.27.2170"), CancellationToken.None, allowPatchMismatch: true));
    }
}
