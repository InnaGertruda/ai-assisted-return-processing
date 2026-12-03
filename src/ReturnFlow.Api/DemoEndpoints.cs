using System.Security.Cryptography;
using System.Text;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Ai;

namespace ReturnFlow.Api;

public static class DemoEndpoints
{
    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/demo");

        group.MapGet("/scenarios", async (
            DemoSessionService service,
            CancellationToken cancellationToken) =>
            Results.Ok(await service.GetScenariosAsync(cancellationToken)));
        group.MapGet("/interpretation-status", () => Results.Ok(new InterpretationStatus(
            "RecordedGroq",
            false,
            RecordedGroqReturnIntentInterpreter.RecordedFixtureCount,
            RecordedGroqReturnIntentInterpreter.DemonstrationFixtureCount)));

        group.MapPost("/sessions", CreateSessionAsync);
        group.MapPost("/order-sessions", CreateOrderWorkspaceAsync);
        group.MapGet("/sessions/{sessionId}/orders", GetOrderWorkspaceAsync);
        group.MapGet("/sessions/{sessionId}/orders/{orderId}", GetOrderAsync);
        group.MapGet("/sessions/{sessionId}/return-cases", GetReturnCasesAsync);
        group.MapGet("/sessions/{sessionId}/policy", GetPolicyAsync);
        group.MapPut("/sessions/{sessionId}/policy/br-ret-011", SetBrRet011Async);
        group.MapPut("/sessions/{sessionId}/policy/ship-refund", SetShippingRefundPolicyAsync);
        group.MapPut("/sessions/{sessionId}/policy/rules/{ruleId}", SetRuleConfigurationAsync);
        group.MapPost("/sessions/{sessionId}/reset", ResetSessionAsync);
        group.MapPost("/sessions/{sessionId}/order-workspace-reset", ResetOrderWorkspaceAsync);
        group.MapPost("/sessions/{sessionId}/ai-runs", RunInterpretationAsync);
        group.MapGet("/sessions/{sessionId}/ai-runs/{runId}", GetInterpretationAsync);

        return endpoints;
    }

    private static async Task<IResult> CreateOrderWorkspaceAsync(
        DemoSessionService service,
        CancellationToken cancellationToken)
    {
        var workspace = await service.CreateOrderWorkspaceAsync(cancellationToken);
        return Results.Created(
            $"/api/demo/sessions/{workspace.SessionId}/orders",
            workspace);
    }

    private static async Task<IResult> GetOrderWorkspaceAsync(
        string sessionId,
        DemoSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.GetOrderWorkspaceAsync(sessionId, cancellationToken));
        }
        catch (DemoResourceNotFoundException)
        {
            return NotFound();
        }
    }

    private static async Task<IResult> CreateSessionAsync(
        CreateDemoSessionRequest request,
        DemoSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            var session = await service.CreateSessionAsync(request.ScenarioId, cancellationToken);
            return Results.Created(
                $"/api/demo/sessions/{session.SessionId}/orders/{session.Order.Id}",
                session);
        }
        catch (DemoRequestException exception)
        {
            return Results.BadRequest(new DemoApiError(exception.ReasonCode));
        }
    }

    private static async Task<IResult> GetOrderAsync(
        string sessionId,
        string orderId,
        DemoSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.GetOrderAsync(
                sessionId,
                orderId,
                cancellationToken));
        }
        catch (DemoResourceNotFoundException)
        {
            return NotFound();
        }
    }

    private static async Task<IResult> GetReturnCasesAsync(
        string sessionId,
        DemoSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.GetReturnCasesAsync(sessionId, cancellationToken));
        }
        catch (DemoResourceNotFoundException)
        {
            return NotFound();
        }
    }

    private static async Task<IResult> ResetSessionAsync(
        string sessionId,
        DemoSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.ResetSessionAsync(sessionId, cancellationToken));
        }
        catch (DemoResourceNotFoundException)
        {
            return NotFound();
        }
    }

    private static async Task<IResult> ResetOrderWorkspaceAsync(
        string sessionId,
        DemoSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.ResetOrderWorkspaceAsync(sessionId, cancellationToken));
        }
        catch (DemoResourceNotFoundException)
        {
            return NotFound();
        }
    }

    private static IResult NotFound() =>
        Results.NotFound(new DemoApiError(DemoResourceNotFoundException.SafeReasonCode));

    private static async Task<IResult> RunInterpretationAsync(
        string sessionId,
        RunInterpretationRequest request,
        HttpContext httpContext,
        IBusinessPolicyStore policyStore,
        ReturnInterpretationPipeline pipeline,
        CancellationToken cancellationToken)
    {
        if (!policyStore.TryBeginExecution(sessionId))
        {
            return NotFound();
        }

        try
        {
            var result = await pipeline.RunWithMetadataAsync(
                new InterpretReturnMessageRequest(
                    sessionId,
                    request.SelectedOrderId,
                    request.SubmissionKey,
                    request.Message,
                    ClientPartition(httpContext)),
                cancellationToken);
            return Results.Ok(RunInterpretationResponse.From(result));
        }
        catch (AiResourceNotFoundException)
        {
            return NotFound();
        }
        catch (AiSubmissionConflictException)
        {
            return Results.Conflict(new DemoApiError(AiSubmissionConflictException.SafeReasonCode));
        }
        finally
        {
            policyStore.EndExecution(sessionId);
        }
    }

    private static async Task<IResult> GetPolicyAsync(
        string sessionId,
        IBusinessPolicyStore policyStore,
        IBusinessRuleRegistry registry,
        CancellationToken cancellationToken)
    {
        try
        {
            var policy = await policyStore.GetAsync(sessionId, cancellationToken);
            return Results.Ok(ToPolicySnapshot(sessionId, policy, policyStore, registry));
        }
        catch (DemoResourceNotFoundException)
        {
            return NotFound();
        }
    }

    private static async Task<IResult> SetBrRet011Async(
        string sessionId,
        SetBrRet011Request request,
        IBusinessPolicyStore policyStore,
        IBusinessRuleRegistry registry,
        CancellationToken cancellationToken)
    {
        try
        {
            var updated = await policyStore.SetBrRet011Async(
                sessionId,
                request.Enabled,
                cancellationToken);
            if (updated is null)
            {
                return NotFound();
            }

            return Results.Ok(ToPolicySnapshot(sessionId, updated, policyStore, registry));
        }
        catch (DemoRequestException exception) when (exception.ReasonCode == "POLICY_UPDATE_BLOCKED_IN_FLIGHT")
        {
            return Results.Conflict(new DemoApiError(exception.ReasonCode));
        }
    }

    private static async Task<IResult> SetShippingRefundPolicyAsync(
        string sessionId,
        SetShippingRefundPolicyRequest request,
        IBusinessPolicyStore policyStore,
        IBusinessRuleRegistry registry,
        CancellationToken cancellationToken)
    {
        try
        {
            var updated = await policyStore.SetShippingRefundPolicyAsync(
                sessionId, request.Enabled, cancellationToken);
            if (updated is null) return NotFound();
            return Results.Ok(ToPolicySnapshot(sessionId, updated, policyStore, registry));
        }
        catch (DemoRequestException exception) when (exception.ReasonCode == "POLICY_UPDATE_BLOCKED_IN_FLIGHT")
        {
            return Results.Conflict(new DemoApiError(exception.ReasonCode));
        }
    }

    private static async Task<IResult> SetRuleConfigurationAsync(
        string sessionId,
        string ruleId,
        SetRuleConfigurationRequest request,
        IBusinessPolicyStore policyStore,
        IBusinessRuleRegistry registry,
        CancellationToken cancellationToken)
    {
        BusinessRuleDefinition definition;
        try { definition = registry.GetRequired(ruleId); }
        catch (KeyNotFoundException) { return Results.NotFound(new DemoApiError("UNKNOWN_RULE_ID")); }

        if (!definition.Configurable)
            return Results.BadRequest(new DemoApiError("RULE_NOT_CONFIGURABLE"));

        try
        {
            var updated = ruleId switch
            {
                "BR-RET-011" => await policyStore.SetBrRet011Async(
                    sessionId, request.Enabled, cancellationToken),
                "SHIP-REFUND-04" => await policyStore.SetShippingRefundBlackFridayAsync(
                    sessionId, request.Enabled, cancellationToken),
                _ => throw new DemoRequestException("RULE_NOT_CONFIGURABLE"),
            };
            return updated is null
                ? NotFound()
                : Results.Ok(ToPolicySnapshot(sessionId, updated, policyStore, registry));
        }
        catch (DemoRequestException exception) when (exception.ReasonCode == "POLICY_UPDATE_BLOCKED_IN_FLIGHT")
        {
            return Results.Conflict(new DemoApiError(exception.ReasonCode));
        }
        catch (DemoRequestException exception)
        {
            return Results.BadRequest(new DemoApiError(exception.ReasonCode));
        }
    }

    private static DemoPolicySnapshot ToPolicySnapshot(
        string sessionId,
        BusinessPolicySnapshot policy,
        IBusinessPolicyStore policyStore,
        IBusinessRuleRegistry registry) => new(
            sessionId,
            policy.BrRet011Enabled,
            policy.DeliveryChargeReturnsAllowed,
            policy.ShippingRefundPolicyEnabled,
            policy.ShippingRefundBlackFridayEnabled,
            policy.ShippingRefundPolicyEnabled && policy.ShippingRefundBlackFridayEnabled,
            policyStore.IsExecutionInProgress(sessionId),
            registry.Snapshot(new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["BR-RET-011"] = policy.BrRet011Enabled,
                ["SHIP-REFUND-04"] = policy.ShippingRefundBlackFridayEnabled,
            }));

    private static string ClientPartition(HttpContext httpContext)
    {
        var address = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unavailable";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address)))
            .ToLowerInvariant();
    }

    private static async Task<IResult> GetInterpretationAsync(
        string sessionId,
        string runId,
        ReturnInterpretationPipeline pipeline,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await pipeline.GetAsync(sessionId, runId, cancellationToken));
        }
        catch (AiResourceNotFoundException)
        {
            return NotFound();
        }
    }
}

public sealed record CreateDemoSessionRequest(string ScenarioId);

public sealed record RunInterpretationRequest(
    string SelectedOrderId,
    string SubmissionKey,
    string Message);

public sealed record SetBrRet011Request(bool Enabled);
public sealed record SetShippingRefundPolicyRequest(bool Enabled);
public sealed record SetRuleConfigurationRequest(bool Enabled);

public sealed record RunInterpretationResponse(
    string RunId,
    string DemoSessionId,
    string ScenarioId,
    string Mode,
    DateTimeOffset ReceivedAt,
    string PromptVersion,
    string SchemaVersion,
    string FinalOutcome,
    string CommitStatus,
    string? CreatedReturnCaseId,
    ReturnIntentProposalV1? Proposal,
    IReadOnlyList<AiStageResult> Stages,
    AiRunProcessingMetadata Processing)
{
    public string? OriginalLlmResponse { get; init; }
    public string? OriginalResponseSource { get; init; }
    public BusinessPolicySnapshot? Policy { get; init; }
    public IReadOnlyList<ProposalTransformation> ProposalTransformations { get; init; } = [];
    public IReadOnlyList<ItemReturnDecision> ItemDecisions { get; init; } = [];
    public IReadOnlyList<OrderItemReturnOutcome> OrderItems { get; init; } = [];
    public ReturnFinancialSnapshot? Financials { get; init; }
    public ShippingRefundPolicyDecision? ShippingRefundPolicy { get; init; }

    public static RunInterpretationResponse From(InterpretReturnMessageResult result) => new(
        result.Trace.RunId,
        result.Trace.DemoSessionId,
        result.Trace.ScenarioId,
        result.Trace.Mode,
        result.Trace.ReceivedAt,
        result.Trace.PromptVersion,
        result.Trace.SchemaVersion,
        result.Trace.FinalOutcome,
        result.Trace.CommitStatus,
        result.Trace.CreatedReturnCaseId,
        result.Trace.Proposal,
        result.Trace.Stages,
        result.Processing)
    {
        OriginalLlmResponse = result.Trace.OriginalLlmResponse,
        OriginalResponseSource = result.Trace.OriginalResponseSource,
        Policy = result.Trace.Policy,
        ProposalTransformations = result.Trace.ProposalTransformations,
        ItemDecisions = result.Trace.ItemDecisions,
        OrderItems = result.Trace.OrderItems,
        Financials = result.Trace.Financials,
        ShippingRefundPolicy = result.Trace.ShippingRefundPolicy,
    };
}

public sealed record DemoApiError(string ReasonCode);

public sealed record InterpretationStatus(
    string Source,
    bool LiveProviderEnabled,
    int RecordedMessageCount,
    int AuthoredDemonstrationCount);
