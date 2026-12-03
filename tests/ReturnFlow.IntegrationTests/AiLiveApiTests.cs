using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Ai;
using Xunit;

namespace ReturnFlow.IntegrationTests;

public sealed class AiLiveApiTests : IDisposable
{
    private readonly ReturnFlowApiFactory _factory = new(useProductionInterpreter: true);
    private readonly HttpClient _client;

    public AiLiveApiTests() => _client = _factory.CreateClient();

    [Fact]
    public async Task Runtime_exposes_only_recorded_interpretation_and_never_live_reason_codes()
    {
        using var scope = _factory.Services.CreateScope();
        Assert.IsType<RecordedGroqReturnIntentInterpreter>(
            scope.ServiceProvider.GetRequiredService<IReturnIntentInterpreter>());

        var status = await _client.GetFromJsonAsync<InterpretationStatus>("/api/demo/interpretation-status");
        var workspaceResponse = await _client.PostAsync("/api/demo/order-sessions", content: null);
        var workspace = (await workspaceResponse.Content
            .ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041");

        var response = await _client.PostAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/ai-runs",
            new
            {
                selectedOrderId = order.Order.Id,
                submissionKey = "unlisted-recording",
                message = "This edited text has no recording.",
            });
        var trace = (await response.Content.ReadFromJsonAsync<AiExecutionTrace>())!;

        Assert.NotNull(status);
        Assert.Equal("RecordedGroq", status.Source);
        Assert.False(status.LiveProviderEnabled);
        Assert.Equal(11, status.RecordedMessageCount);
        Assert.Equal(1, status.AuthoredDemonstrationCount);
        Assert.Equal(AiContractVersions.RecordedMode, trace.Mode);
        Assert.Equal("TechnicalFailure", trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Contains("RECORDED_GROQ_RESPONSE_NOT_FOUND",
            trace.Stages.Single(x => x.Stage == "Interpretation").ReasonCodes);
        Assert.Contains(
            trace.Stages.SelectMany(x => x.ReasonCodes),
            code => !code.StartsWith("LIVE_", StringComparison.Ordinal));
    }

    private sealed record InterpretationStatus(
        string Source,
        bool LiveProviderEnabled,
        int RecordedMessageCount,
        int AuthoredDemonstrationCount);

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

}
