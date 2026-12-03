using System.Net;
using System.Net.Http.Json;
using ReturnFlow.Application;
using Xunit;

namespace ReturnFlow.IntegrationTests;

public sealed class DeliveryChargePolicyApiTests : IClassFixture<ReturnFlowApiFactory>
{
    private readonly HttpClient _client;

    public DeliveryChargePolicyApiTests(ReturnFlowApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Policy_defaults_to_enabled_per_new_workspace_session()
    {
        var workspace = await CreateWorkspaceAsync();

        var policy = await GetPolicyAsync(workspace.SessionId);

        Assert.True(policy.BrRet011Enabled);
        Assert.False(policy.DeliveryChargeReturnsAllowed);
        Assert.False(policy.UpdateBlockedByInFlightExecution);
    }

    [Fact]
    public async Task Refund_toggle_is_session_scoped_and_never_disables_physical_shipping_restriction()
    {
        var first = await CreateWorkspaceAsync();
        var second = await CreateWorkspaceAsync();

        var updated = await SetPolicyAsync(first.SessionId, false);
        var firstPolicy = await GetPolicyAsync(first.SessionId);
        var secondPolicy = await GetPolicyAsync(second.SessionId);

        Assert.False(updated.BrRet011Enabled);
        Assert.False(firstPolicy.BrRet011Enabled);
        Assert.False(firstPolicy.DeliveryChargeReturnsAllowed);
        Assert.True(secondPolicy.BrRet011Enabled);
        Assert.False(secondPolicy.DeliveryChargeReturnsAllowed);

        var reset = await _client.PostAsync(
            $"/api/demo/sessions/{first.SessionId}/order-workspace-reset",
            content: null);
        reset.EnsureSuccessStatusCode();

        var resetPolicy = await GetPolicyAsync(first.SessionId);
        Assert.False(resetPolicy.BrRet011Enabled);
        Assert.False(resetPolicy.DeliveryChargeReturnsAllowed);
    }

    [Fact]
    public async Task Shipping_only_mixed_and_whole_order_requests_preserve_physical_shipping_safeguard()
    {
        var workspace = await CreateWorkspaceAsync();
        var order = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");
        var shippingRejected = await RunAsync(workspace.SessionId, order.Order.Id,
            "policy-enabled-shipping", "I want to return the shipment charge.");
        Assert.Equal("CannotProceed", shippingRejected.FinalOutcome);
        Assert.Equal("Failed", RuleEvaluation(shippingRejected, "BusinessValidation", "BR-RET-012").Status);

        var mixedWorkspace = await CreateWorkspaceAsync();
        var mixedOrder = mixedWorkspace.Orders.Single(x => x.EvaluationScenarioId == "S01");
        var mixed = await RunAsync(mixedWorkspace.SessionId, mixedOrder.Order.Id,
            "policy-mixed", "Return one lamp and the original shipping charge.");
        Assert.Equal("Accepted", mixed.FinalOutcome);
        Assert.Single(mixed.ItemDecisions, x => x.LineType == "Product" && x.CommittedQuantity == 1);
        Assert.Single(mixed.ItemDecisions, x => x.LineType == "ShippingCharge" && x.CommittedQuantity == 0);

        var wholeWorkspace = await CreateWorkspaceAsync();
        var wholeOrderRef = wholeWorkspace.Orders.Single(x => x.EvaluationScenarioId == "S01");
        var wholeOrder = await RunAsync(wholeWorkspace.SessionId, wholeOrderRef.Order.Id,
            "policy-whole", "I want to return the whole order.");
        Assert.Equal("Accepted", wholeOrder.FinalOutcome);
        Assert.DoesNotContain(wholeOrder.ItemDecisions, x =>
            x.LineType == "ShippingCharge" && x.CommittedQuantity > 0);
    }

    [Fact]
    public async Task Repeated_shipping_only_requests_are_always_rejected()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");
        var first = await RunAsync(workspace.SessionId, selected.Order.Id,
            "policy-dup-first", "I want to return the shipment charge.");
        var second = await RunAsync(workspace.SessionId, selected.Order.Id,
            "policy-dup-second", "I want to return the shipment charge.");

        Assert.Equal("CannotProceed", first.FinalOutcome);
        Assert.Equal("CannotProceed", second.FinalOutcome);
        Assert.Equal("Failed", RuleEvaluation(second, "BusinessValidation", "BR-RET-012").Status);
    }

    [Fact]
    public async Task Idempotent_replay_keeps_mandatory_physical_shipping_evidence()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");
        var first = await RunAsync(workspace.SessionId, selected.Order.Id,
            "policy-replay-key", "I want to return the shipment charge.");

        var replay = await RunAsync(workspace.SessionId, selected.Order.Id,
            "policy-replay-key", "I want to return the shipment charge.");

        Assert.False(first.Policy?.DeliveryChargeReturnsAllowed);
        Assert.False(replay.Policy?.DeliveryChargeReturnsAllowed);
        Assert.Equal(first.RunId, replay.RunId);
        Assert.True(replay.Processing.ReusedStoredResult);
    }

    [Fact]
    public async Task Policy_update_is_blocked_while_request_is_processing()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var factory = new ReturnFlowApiFactory(
            new BlockingInterpreter(started, release));
        using var client = factory.CreateClient();

        var workspaceResponse = await client.PostAsync("/api/demo/order-sessions", content: null);
        workspaceResponse.EnsureSuccessStatusCode();
        var workspace = (await workspaceResponse.Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");

        var runTask = client.PostAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/ai-runs",
            new
            {
                selectedOrderId = selected.Order.Id,
                submissionKey = "policy-lock-run",
                message = "I want to return one more lamp.",
            });

        await started.Task;

        var updateResponse = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/BR-RET-011",
            new { enabled = false });

        release.SetResult(true);
        var runResponse = await runTask;

        Assert.Equal(HttpStatusCode.Conflict, updateResponse.StatusCode);
        var updateError = await updateResponse.Content.ReadFromJsonAsync<DemoError>();
        Assert.Equal("POLICY_UPDATE_BLOCKED_IN_FLIGHT", updateError!.ReasonCode);

        Assert.NotEqual(HttpStatusCode.NotFound, runResponse.StatusCode);
    }

    private async Task<DemoOrderWorkspaceSnapshot> CreateWorkspaceAsync()
    {
        var response = await _client.PostAsync("/api/demo/order-sessions", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
    }

    private async Task<DemoPolicySnapshotDto> GetPolicyAsync(string sessionId) =>
        (await _client.GetFromJsonAsync<DemoPolicySnapshotDto>(
            $"/api/demo/sessions/{sessionId}/policy"))!;

    private async Task<DemoPolicySnapshotDto> SetPolicyAsync(string sessionId, bool enabled)
    {
        var response = await _client.PutAsJsonAsync(
            $"/api/demo/sessions/{sessionId}/policy/br-ret-011",
            new { enabled });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DemoPolicySnapshotDto>())!;
    }

    private async Task<RunResult> RunAsync(
        string sessionId,
        string orderId,
        string submissionKey,
        string message)
    {
        var response = await _client.PostAsJsonAsync(
            $"/api/demo/sessions/{sessionId}/ai-runs",
            new
            {
                selectedOrderId = orderId,
                submissionKey,
                message,
            });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunResult>())!;
    }

    private static BusinessRuleEvaluation RuleEvaluation(
        RunResult trace,
        string stage,
        string ruleId) =>
        trace.Stages.Single(x => x.Stage == stage).RuleEvaluations.Single(x => x.RuleId == ruleId);

    private sealed record DemoPolicySnapshotDto(
        string SessionId,
        bool BrRet011Enabled,
        bool DeliveryChargeReturnsAllowed,
        bool UpdateBlockedByInFlightExecution);

    private sealed record DemoError(string ReasonCode);

    private sealed record RunResult(
        string RunId,
        string FinalOutcome,
        string CommitStatus,
        string? CreatedReturnCaseId,
        IReadOnlyList<AiStageResult> Stages,
        AiRunProcessingMetadata Processing,
        BusinessPolicySnapshot? Policy,
        IReadOnlyList<ItemReturnDecision> ItemDecisions);

    private sealed class BlockingInterpreter(
        TaskCompletionSource<bool> started,
        TaskCompletionSource<bool> release)
        : IReturnIntentInterpreter
    {
        public async Task<InterpreterResult> InterpretAsync(
            InterpreterRequest request,
            CancellationToken cancellationToken)
        {
            started.TrySetResult(true);
            await release.Task.WaitAsync(cancellationToken);
            var itemId = request.Context.Items.Single(x => x.LineType == "Product").Id;
            var output =
                $$"""
                {"schemaVersion":"1.1","intent":"CreateReturn","items":[{"candidateOrderItemId":"{{itemId}}","productMention":"lamp","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one more lamp"]}],"ambiguityIssues":[],"requiresClarification":false}
                """;
            return new InterpreterResult(true, output, null,
                AiContractVersions.LivePrompt, AiContractVersions.TestAuthoredMode)
            {
                OriginalOutput = output,
                ResponseSource = "Blocking test interpreter",
            };
        }
    }
}
