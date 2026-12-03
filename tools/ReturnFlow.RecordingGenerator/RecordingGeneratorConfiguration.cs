using Microsoft.Extensions.Configuration;
using System.Reflection;

namespace ReturnFlow.RecordingGenerator;

internal static class RecordingGeneratorConfiguration
{
    internal const string ReturnFlowApiUserSecretsId = "ReturnFlow.Api-5c284245-6fc2-450b-a111-f631c35750e4";
    internal const string LiveModelIdKey = "LIVE_MODEL_ID";
    internal const string LiveModelApiKeyKey = "LIVE_MODEL_API_KEY";
    internal const string DefaultModelId = "meta-llama/llama-4-scout-17b-16e-instruct";

    public static ProviderSettings LoadProviderSettings()
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(Assembly.GetExecutingAssembly(), optional: true)
            .Build();

        return new ProviderSettings(
            Normalize(configuration[LiveModelIdKey]),
            Normalize(configuration[LiveModelApiKeyKey]));
    }

    public static string ResolveModelId(IReadOnlyDictionary<string, string> cliValues, ProviderSettings providerSettings)
    {
        var fromCli = Normalize(cliValues.GetValueOrDefault("--model-id", string.Empty));
        return fromCli
            ?? providerSettings.LiveModelId
            ?? DefaultModelId;
    }

    public static string? ResolveApiKey(string apiKeyEnvironmentVariable, ProviderSettings providerSettings, Func<string, string?> getEnvironmentVariable)
    {
        var fromEnvironment = Normalize(getEnvironmentVariable(apiKeyEnvironmentVariable));
        return fromEnvironment ?? providerSettings.LiveModelApiKey;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

internal sealed record ProviderSettings(string? LiveModelId, string? LiveModelApiKey);
