using ReturnFlow.RecordingGenerator;
using Xunit;

namespace ReturnFlow.UnitTests;

public sealed class RecordingGeneratorConfigurationTests
{
    [Fact]
    public void ResolveModelId_prefers_cli_override_over_user_secret()
    {
        IReadOnlyDictionary<string, string> cliValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["--model-id"] = "cli-model",
        };

        var providerSettings = new ProviderSettings("secret-model", "secret-key");

        var resolved = RecordingGeneratorConfiguration.ResolveModelId(cliValues, providerSettings);

        Assert.Equal("cli-model", resolved);
    }

    [Fact]
    public void ResolveModelId_uses_user_secret_when_cli_missing()
    {
        IReadOnlyDictionary<string, string> cliValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var providerSettings = new ProviderSettings("secret-model", "secret-key");

        var resolved = RecordingGeneratorConfiguration.ResolveModelId(cliValues, providerSettings);

        Assert.Equal("secret-model", resolved);
    }

    [Fact]
    public void ResolveModelId_falls_back_to_default_when_cli_and_user_secret_missing()
    {
        IReadOnlyDictionary<string, string> cliValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var providerSettings = new ProviderSettings(null, null);

        var resolved = RecordingGeneratorConfiguration.ResolveModelId(cliValues, providerSettings);

        Assert.Equal(RecordingGeneratorConfiguration.DefaultModelId, resolved);
    }

    [Fact]
    public void ResolveApiKey_prefers_environment_value_over_user_secret()
    {
        var providerSettings = new ProviderSettings("secret-model", "secret-key");

        var resolved = RecordingGeneratorConfiguration.ResolveApiKey(
            "GROQ_API_KEY",
            providerSettings,
            _ => "env-key");

        Assert.Equal("env-key", resolved);
    }

    [Fact]
    public void ResolveApiKey_uses_user_secret_when_environment_missing()
    {
        var providerSettings = new ProviderSettings("secret-model", "secret-key");

        var resolved = RecordingGeneratorConfiguration.ResolveApiKey(
            "GROQ_API_KEY",
            providerSettings,
            _ => null);

        Assert.Equal("secret-key", resolved);
    }

    [Fact]
    public void ResolveApiKey_returns_null_when_environment_and_user_secret_missing()
    {
        var providerSettings = new ProviderSettings("secret-model", null);

        var resolved = RecordingGeneratorConfiguration.ResolveApiKey(
            "GROQ_API_KEY",
            providerSettings,
            _ => null);

        Assert.Null(resolved);
    }
}
