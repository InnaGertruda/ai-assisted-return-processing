namespace ReturnFlow.Application;

public sealed class ReturnInterpretationPipeline(
    IReturnIntentInterpreter interpreter,
    IReturnInterpretationStore store,
    TimeProvider timeProvider,
    IBusinessRuleRegistry? ruleRegistry = null)
{
    private readonly ReturnFlowOrchestrator orchestrator =
        new(interpreter, store, timeProvider, ruleRegistry);

    /// <summary>
    /// Used for tests only
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public Task<AiExecutionTrace> RunAsync(
        InterpretReturnMessageRequest request,
        CancellationToken cancellationToken = default) =>
        orchestrator.RunAsync(request, cancellationToken);

    public Task<InterpretReturnMessageResult> RunWithMetadataAsync(
        InterpretReturnMessageRequest request,
        CancellationToken cancellationToken = default) =>
        orchestrator.RunWithMetadataAsync(request, cancellationToken);

    public Task<AiExecutionTrace> GetAsync(
        string sessionId,
        string runId,
        CancellationToken cancellationToken = default) =>
        orchestrator.GetAsync(sessionId, runId, cancellationToken);
}
