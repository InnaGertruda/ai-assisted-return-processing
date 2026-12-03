using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ReturnFlow.Application;

namespace ReturnFlow.Infrastructure.Ai;

public sealed class RecordedGroqReturnIntentInterpreter : IReturnIntentInterpreter
{
    private const string RecordedResourceName =
        "ReturnFlow.Infrastructure.Ai.Fixtures.recorded-groq-return-intent-v1.json";
    private const string DemonstrationResourceName =
        "ReturnFlow.Infrastructure.Ai.Fixtures.test-authored-return-intent-v1.json";
    private static readonly Regex ItemPlaceholder = new(
        "\\{\\{item:(?<code>[A-Z0-9-]+)\\}\\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly RecordedCatalog HistoricalCatalog = LoadCatalog(RecordedResourceName);
    private static readonly RecordedCatalog AuthoredCatalog = LoadCatalog(DemonstrationResourceName);

    public static int FixtureCount => HistoricalCatalog.Fixtures.Count + AuthoredCatalog.Fixtures.Count;
    public static int RecordedFixtureCount => HistoricalCatalog.Fixtures.Count;
    public static int DemonstrationFixtureCount => AuthoredCatalog.Fixtures.Count;

    public Task<InterpreterResult> InterpretAsync(
        InterpreterRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var recordedFixture = FindFixture(HistoricalCatalog, request);
        var fixture = recordedFixture ?? FindFixture(AuthoredCatalog, request);
        var catalog = recordedFixture is null ? AuthoredCatalog : HistoricalCatalog;
        var mode = recordedFixture is null
            ? AiContractVersions.TestAuthoredMode
            : AiContractVersions.RecordedMode;
        if (fixture is null)
        {
            return Task.FromResult(new InterpreterResult(
                false,
                null,
                "RECORDED_GROQ_RESPONSE_NOT_FOUND",
                HistoricalCatalog.PromptVersion,
                AiContractVersions.RecordedMode));
        }

        var originalOutput = fixture.Response.ToJsonString();
        var response = fixture.Response.DeepClone();
        foreach (var value in response.AsObject()["items"]!.AsArray()
                     .Select(x => x!.AsObject()["candidateOrderItemId"]))
        {
            if (value is not JsonValue jsonValue
                || !jsonValue.TryGetValue<string>(out var candidate)
                || candidate is null)
            {
                continue;
            }

            var match = ItemPlaceholder.Match(candidate);
            if (!match.Success)
            {
                continue;
            }

            var productCode = match.Groups["code"].Value;
            var matches = request.Context.Items
                .Where(x => string.Equals(x.ProductCode, productCode, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length != 1)
            {
                return Task.FromResult(new InterpreterResult(
                    false,
                    null,
                    "RECORDED_GROQ_CONTEXT_MISMATCH",
                    catalog.PromptVersion,
                    mode));
            }

            jsonValue.ReplaceWith(matches[0].Id);
        }

        return Task.FromResult(new InterpreterResult(
            true,
            response.ToJsonString(),
            null,
            catalog.PromptVersion,
            mode)
        {
            OriginalOutput = originalOutput,
            ResponseSource = recordedFixture is null
                ? "Test-authored deterministic demonstration JSON; not produced by Groq"
                : "Recorded assistant content (normalized stored JSON; not the full provider HTTP response)",
        });
    }

    private static RecordedFixture? FindFixture(RecordedCatalog catalog, InterpreterRequest request) =>
        catalog.Fixtures.SingleOrDefault(x =>
            string.Equals(x.ScenarioId, RecordedScenarioId(request.ScenarioId), StringComparison.Ordinal)
            && string.Equals(x.Message, request.Message, StringComparison.Ordinal));

    private static string RecordedScenarioId(string scenarioId) =>
        scenarioId.StartsWith("P4-", StringComparison.Ordinal) ? "S01" : scenarioId;

    private static RecordedCatalog LoadCatalog(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The response catalog '{resourceName}' is missing.");
        return JsonSerializer.Deserialize<RecordedCatalog>(
                   stream,
                   new JsonSerializerOptions(JsonSerializerDefaults.Web))
               ?? throw new InvalidOperationException("The recorded Groq response catalog is invalid.");
    }

    private sealed record RecordedCatalog(
        string FixtureVersion,
        string Source,
        string PromptVersion,
        string Normalization,
        IReadOnlyList<RecordedFixture> Fixtures);

    private sealed record RecordedFixture(
        string Id,
        string ScenarioId,
        string Label,
        string Message,
        JsonNode Response);
}
