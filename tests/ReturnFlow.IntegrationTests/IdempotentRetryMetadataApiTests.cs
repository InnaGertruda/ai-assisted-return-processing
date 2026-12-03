using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Persistence;
using Xunit;

namespace ReturnFlow.IntegrationTests;

public sealed class IdempotentRetryMetadataApiTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Successful_retry_is_explicitly_reused_without_state_or_evidence_changes()
    {
        using var factory = new ReturnFlowApiFactory();
        var client = factory.CreateClient();
        var session = await CreateSessionAsync(client, "S01");
        var initialAvailable = Assert.Single(session.Order.Items, x => x.LineType == "Product").AvailableQuantity;

        var first = await RunAsync(
            client, session, "retry-success", "I want to return one more lamp.");
        var afterFirst = await GetOrderAsync(client, session);
        var firstCases = await GetCasesAsync(client, session.SessionId);
        var evidenceBeforeRetry = await ReadEvidenceAsync(factory, session.SessionId);

        var retry = await RunAsync(
            client, session, "retry-success", "I want to return one more lamp.");
        var afterRetry = await GetOrderAsync(client, session);
        var retryCases = await GetCasesAsync(client, session.SessionId);
        var evidenceAfterRetry = await ReadEvidenceAsync(factory, session.SessionId);

        Assert.Equal("NewlyProcessed", first.Processing.Status);
        Assert.False(first.Processing.ReusedStoredResult);
        Assert.Equal("ReusedStoredResult", retry.Processing.Status);
        Assert.True(retry.Processing.ReusedStoredResult);
        Assert.False(retry.Processing.AiInterpretationExecutedThisRequest);
        Assert.False(retry.Processing.ReturnCaseCreatedThisRequest);
        Assert.False(retry.Processing.ReturnQuantityAllocatedThisRequest);
        Assert.Equal(first.Trace.RunId, retry.Trace.RunId);
        Assert.Equal(first.Trace.CreatedReturnCaseId, retry.Trace.CreatedReturnCaseId);
        Assert.Equal(initialAvailable - 1, Assert.Single(afterFirst.Items, x => x.LineType == "Product").AvailableQuantity);
        Assert.Equal(
            Assert.Single(afterFirst.Items, x => x.LineType == "Product").AvailableQuantity,
            Assert.Single(afterRetry.Items, x => x.LineType == "Product").AvailableQuantity);
        Assert.Equal(firstCases.Length, retryCases.Length);
        Assert.Equal(evidenceBeforeRetry, evidenceAfterRetry);

        var independent = await RunAsync(
            client, session, "new-independent-key", "I want to return one more lamp.");
        Assert.Equal("NewlyProcessed", independent.Processing.Status);
        Assert.NotEqual(first.Trace.RunId, independent.Trace.RunId);
        Assert.NotEqual(first.Trace.CreatedReturnCaseId, independent.Trace.CreatedReturnCaseId);
    }

    [Fact]
    public async Task Failed_original_result_is_reused_without_rewriting_the_trace()
    {
        using var factory = new ReturnFlowApiFactory();
        var client = factory.CreateClient();
        var session = await CreateSessionAsync(client, "S08");

        var first = await RunAsync(client, session, "retry-failure", "Return one lamp.");
        var evidenceBeforeRetry = await ReadEvidenceAsync(factory, session.SessionId);
        var retry = await RunAsync(client, session, "retry-failure", "Return one lamp.");
        var evidenceAfterRetry = await ReadEvidenceAsync(factory, session.SessionId);

        Assert.Equal("TechnicalFailure", first.Trace.FinalOutcome);
        Assert.Equal("TechnicalFailure", retry.Trace.FinalOutcome);
        Assert.Equal(first.Trace.RunId, retry.Trace.RunId);
        Assert.Null(retry.Trace.CreatedReturnCaseId);
        Assert.True(retry.Processing.ReusedStoredResult);
        Assert.False(retry.Processing.AiInterpretationExecutedThisRequest);
        Assert.False(retry.Processing.ReturnCaseCreatedThisRequest);
        Assert.False(retry.Processing.ReturnQuantityAllocatedThisRequest);
        Assert.Equal(evidenceBeforeRetry, evidenceAfterRetry);
        Assert.Equal(0, evidenceAfterRetry.DecisionCount);
    }

    private static async Task<DemoSessionSnapshot> CreateSessionAsync(HttpClient client, string scenarioId)
    {
        var response = await client.PostAsJsonAsync("/api/demo/sessions", new { scenarioId });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DemoSessionSnapshot>())!;
    }

    private static async Task<ApiRun> RunAsync(
        HttpClient client,
        DemoSessionSnapshot session,
        string submissionKey,
        string message)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/demo/sessions/{session.SessionId}/ai-runs",
            new
            {
                selectedOrderId = session.Order.Id,
                submissionKey,
                message,
            });
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync();
        var trace = JsonSerializer.Deserialize<AiExecutionTrace>(json, JsonOptions)!;
        var metadata = JsonSerializer.Deserialize<MetadataEnvelope>(json, JsonOptions)!;
        return new ApiRun(trace, metadata.Processing);
    }

    private static async Task<DemoOrderSummary> GetOrderAsync(
        HttpClient client,
        DemoSessionSnapshot session) =>
        (await client.GetFromJsonAsync<DemoOrderSummary>(
            $"/api/demo/sessions/{session.SessionId}/orders/{session.Order.Id}"))!;

    private static async Task<DemoReturnCaseSummary[]> GetCasesAsync(
        HttpClient client,
        string sessionId) =>
        (await client.GetFromJsonAsync<DemoReturnCaseSummary[]>(
            $"/api/demo/sessions/{sessionId}/return-cases"))!;

    private static async Task<EvidenceSnapshot> ReadEvidenceAsync(
        ReturnFlowApiFactory factory,
        string sessionId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ReturnFlowDbContext>();
        var tracePayloads = await database.AiTraces.AsNoTracking()
            .Where(x => x.DemoSessionId == sessionId)
            .OrderBy(x => x.Id)
            .Select(x => x.PayloadJson)
            .ToArrayAsync();
        var decisions = await database.DecisionRecords.AsNoTracking()
            .Where(x => x.DemoSessionId == sessionId)
            .OrderBy(x => x.Id)
            .Select(x => $"{x.Id}|{x.AiExecutionTraceId}|{x.ReturnCaseId}|{x.Outcome}|{x.RuleReferences}")
            .ToArrayAsync();
        return new EvidenceSnapshot(
            string.Join("\n---trace---\n", tracePayloads),
            string.Join("\n---decision---\n", decisions),
            decisions.Length);
    }

    private sealed record ApiRun(AiExecutionTrace Trace, AiRunProcessingMetadata Processing);

    private sealed record MetadataEnvelope(AiRunProcessingMetadata Processing);

    private sealed record EvidenceSnapshot(
        string TracePayloads,
        string Decisions,
        int DecisionCount);

}
