using AdminConsoleFor1C.Core.Diagnostics;

namespace AdminConsoleFor1C.Core.Tests.Services;

public sealed class SecretRedactorTests
{
    [Fact]
    public void Redact_ReplacesLongestSecretsFirstAndIgnoresEmptyValues()
    {
        var result = SecretRedactor.Redact(
            "failed with password and pass",
            null,
            "",
            "pass",
            "password",
            "pass");

        Assert.Equal("failed with *** and ***", result);
    }

    [Fact]
    public void Redact_HandlesNullAndEmptyInput()
    {
        Assert.Equal(string.Empty, SecretRedactor.Redact(null, "secret"));
        Assert.Equal(string.Empty, SecretRedactor.Redact(string.Empty, "secret"));
        Assert.Equal("plain text", SecretRedactor.Redact("plain text"));
    }

    [Fact]
    public void RedactCommandLineSecrets_MasksKnownPasswordFlagsOnly()
    {
        const string input = "rac infobase create --name=Test --cluster-user=Admin --cluster-pwd=secret123 --db-pwd=\"my pass\" --infobase-pwd=abc --pwd=xyz";

        var result = SecretRedactor.RedactCommandLineSecrets(input);

        Assert.Equal(
            "rac infobase create --name=Test --cluster-user=Admin --cluster-pwd=*** --db-pwd=*** --infobase-pwd=*** --pwd=***",
            result);
    }
}
