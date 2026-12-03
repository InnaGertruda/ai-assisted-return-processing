namespace ReturnFlow.Application;

internal interface IFlowStage<in TInput, TOutput>
{
    Task<StageResult<TOutput>> ExecuteAsync(TInput input, CancellationToken cancellationToken);
}

internal sealed record PipelineStart(
    InterpretReturnMessageRequest Request,
    string RunId,
    string PayloadHash,
    DateTimeOffset ReceivedAt);

internal sealed record ValidatedReturnRequest(
    InterpretReturnMessageRequest Request,
    string RunId,
    string PayloadHash,
    DateTimeOffset ReceivedAt);

internal sealed record VerifiedOrderContext(
    ValidatedReturnRequest Request,
    ReturnInterpretationContext Context);

internal enum VerifiedRequestScopeKind
{
    SelectedItems,
    WholeOrder,
}

internal sealed record VerifiedRequestScope(
    VerifiedRequestScopeKind Kind,
    string? EvidenceQuote = null);

internal sealed record InterpretedReturnIntent(
    VerifiedOrderContext OrderContext,
    InterpreterResult Interpreted,
    bool InterpretationExecuted);

internal sealed record VerifiedReturnIntent(
    InterpretedReturnIntent InterpretedIntent,
    ReturnIntentProposalV1 ParsedProposal,
    ReturnIntentProposalV1 VerifiedProposal,
    IReadOnlyList<ProposalTransformation> Transformations,
    VerifiedRequestScope Scope);

internal sealed record ReturnEligibilityDecision(
    VerifiedReturnIntent VerifiedIntent,
    IReadOnlyList<ItemReturnDecision> ItemDecisions,
    ReturnIntentProposalV1 CommitProposal,
    ShippingRefundPolicyDecision ShippingRefundPolicy);

internal sealed record ReturnExecutionCommand(
    ReturnEligibilityDecision Decision,
    IReadOnlyList<AiStageResult> Stages);

internal sealed record ReturnExecutionResult(
    StoredTraceResult Stored,
    bool InterpretationExecuted);
