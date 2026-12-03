namespace ReturnFlow.Application;

internal sealed class ReturnExecutionStage(IReturnInterpretationStore store)
    : IFlowStage<ReturnExecutionCommand, ReturnExecutionResult>
{
    private static readonly ExecutionTraceBuilder TraceBuilder = new();
    private static readonly OrderResultProjector ResultProjector = new();

    public async Task<StageResult<ReturnExecutionResult>> ExecuteAsync(
        ReturnExecutionCommand input,
        CancellationToken cancellationToken)
    {
        var decision = input.Decision;
        var verified = decision.VerifiedIntent;
        var interpreted = verified.InterpretedIntent;
        var orderContext = interpreted.OrderContext;
        var request = orderContext.Request;

        var preCommitTrace = TraceBuilder.Enrich(
            TraceBuilder.CreateTrace(
                request.RunId,
                request.Request,
                orderContext.Context.ScenarioId,
                request.ReceivedAt,
                "EligibleForCommit",
                verified.ParsedProposal,
                input.Stages,
                interpreted.Interpreted.PromptVersion,
                interpreted.Interpreted.Mode),
            orderContext.Context,
            interpreted.Interpreted,
            ResultProjector,
            decision.ItemDecisions,
            verified.Transformations,
            decision.ShippingRefundPolicy);

        try
        {
            var stored = await store.CommitAsync(
                new ReturnCommitRequest(
                    request.Request,
                    request.PayloadHash,
                    decision.CommitProposal,
                    preCommitTrace)
                {
                    Policy = orderContext.Context.Policy ?? BusinessPolicySnapshot.Default,
                    ShippingRefundPolicy = decision.ShippingRefundPolicy,
                },
                cancellationToken);

            return StageResult<ReturnExecutionResult>.Stop(
                [],
                stored.Trace.FinalOutcome,
                new ReturnExecutionResult(stored, interpreted.InterpretationExecuted));
        }
        catch (Exception exception) when (exception is not (
            OperationCanceledException or AiResourceNotFoundException or AiSubmissionConflictException))
        {
            var failedCommitStage = new AiStageResult(
                "Commit",
                "Failed",
                ["ATOMIC_COMMIT_TECHNICAL_FAILURE"],
                ["BR-RET-004", "BR-AUD-001"],
                [])
            {
                RuleEvaluations = NotEvaluatedRulesForCommit(
                    "A technical failure prevented an authoritative commit result."),
            };
            var technicalFailure = TraceBuilder.Enrich(
                TraceBuilder.CreateTrace(
                    request.RunId,
                    request.Request,
                    orderContext.Context.ScenarioId,
                    request.ReceivedAt,
                    "TechnicalFailure",
                    verified.ParsedProposal,
                    input.Stages.Append(failedCommitStage).ToArray(),
                    interpreted.Interpreted.PromptVersion,
                    interpreted.Interpreted.Mode),
                orderContext.Context,
                interpreted.Interpreted,
                ResultProjector,
                decision.ItemDecisions,
                verified.Transformations,
                decision.ShippingRefundPolicy);
            var stored = await store.SaveTraceAsync(
                technicalFailure,
                request.Request.SubmissionKey.Trim(),
                request.PayloadHash,
                cancellationToken);

            return StageResult<ReturnExecutionResult>.Stop(
                [],
                technicalFailure.FinalOutcome,
                new ReturnExecutionResult(stored, interpreted.InterpretationExecuted));
        }
    }

    private static IReadOnlyList<BusinessRuleEvaluation> NotEvaluatedRulesForCommit(
        string explanation) =>
        PipelineEvidenceCatalog.NotEvaluatedRulesForStage("Commit", explanation);
}
