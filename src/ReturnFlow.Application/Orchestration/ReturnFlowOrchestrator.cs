using System.Security.Cryptography;
using System.Text;

namespace ReturnFlow.Application;

internal sealed class ReturnFlowOrchestrator(
    IReturnIntentInterpreter interpreter,
    IReturnInterpretationStore store,
    TimeProvider timeProvider,
    IBusinessRuleRegistry? ruleRegistry = null)
{
    private readonly ReturnEligibilityStage eligibilityStage = new(
        new ShippingRefundPolicyEvaluator(ruleRegistry ?? BusinessRuleRegistry.LoadDefault()));
    private static readonly ReturnIntentVerificationStage IntentVerificationStage = new();
    private readonly ExecutionTraceBuilder traceBuilder = new(ruleRegistry);
    private static readonly OrderResultProjector ResultProjector = new();
    private readonly RequestInputStage inputStage = new();
    private readonly OrderRequestStage orderStage = new(store);
    private readonly ReturnIntentInterpretationStage interpretationStage = new(interpreter);
    private readonly ReturnExecutionStage executionStage = new(store);

    public async Task<AiExecutionTrace> RunAsync(
        InterpretReturnMessageRequest request,
        CancellationToken cancellationToken = default) =>
        (await RunWithMetadataAsync(request, cancellationToken)).Trace;

    public async Task<InterpretReturnMessageResult> RunWithMetadataAsync(
        InterpretReturnMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.DemoSessionId)
            || string.IsNullOrWhiteSpace(request.SelectedOrderId))
        {
            throw new AiResourceNotFoundException();
        }

        var now = timeProvider.GetUtcNow();
        var runId = $"airun-{Guid.NewGuid():N}";
        var payloadHash = CreatePayloadHash(request);

        var pipeline = ReturnFlowPipelineRunner<PipelineStart>.Start(
            request,
            runId,
            payloadHash,
            now,
            store,
            traceBuilder,
            ResultProjector);

        var afterInput = await pipeline.ThenAsync(
            (input, _, ct) => inputStage.ExecuteAsync(input, ct),
            ["InputGuardrails"],
            cancellationToken);

        var afterOrder = await afterInput.ThenAsync(
            (input, _, ct) => orderStage.ExecuteAsync(input, ct),
            ["ContextRetrieval"],
            cancellationToken);

        var afterIdempotency = await afterOrder.CheckIdempotencyAsync(
            (input, ct) => store.CheckIdempotencyAsync(
                input.Request.Request.DemoSessionId.Trim(),
                input.Request.Request.SubmissionKey.Trim(),
                input.Request.PayloadHash,
                input.Request.ReceivedAt,
                ct),
            cancellationToken);

        var afterInterpretation = await afterIdempotency.ThenAsync(
            (input, _, ct) => interpretationStage.ExecuteAsync(input, ct),
            ["Interpretation"],
            cancellationToken);

        var afterVerification = await afterInterpretation.ThenAsync(
            (input, _, ct) => IntentVerificationStage.ExecuteAsync(input, ct),
            ["SchemaVerification", "GroundingVerification"],
            cancellationToken);

        var afterEligibility = await afterVerification.ThenAsync(
            (input, _, ct) => eligibilityStage.ExecuteAsync(input, ct),
            ["BusinessValidation"],
            cancellationToken);

        var afterExecution = await afterEligibility.ThenAsync(
            (input, stages, ct) => executionStage.ExecuteAsync(
                new ReturnExecutionCommand(input, stages.ToArray()),
                ct),
            ["Commit"],
            cancellationToken);

        return await afterExecution.CompleteAsync(cancellationToken);
    }

    public async Task<AiExecutionTrace> GetAsync(
        string sessionId,
        string runId,
        CancellationToken cancellationToken = default) =>
        await store.GetTraceAsync(sessionId, runId, timeProvider.GetUtcNow(), cancellationToken)
        ?? throw new AiResourceNotFoundException();

    private static string CreatePayloadHash(InterpretReturnMessageRequest request)
    {
        var canonical = string.Join('\n',
            request.SelectedOrderId?.Trim() ?? string.Empty,
            request.Message?.Trim() ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }
}
