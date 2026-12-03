namespace ReturnFlow.Application;

internal sealed class OrderRequestStage(IReturnInterpretationStore store)
    : IFlowStage<ValidatedReturnRequest, VerifiedOrderContext>
{
    public async Task<StageResult<VerifiedOrderContext>> ExecuteAsync(
        ValidatedReturnRequest input,
        CancellationToken cancellationToken)
    {
        var request = input.Request;
        var context = await store.GetContextAsync(
            request.DemoSessionId.Trim(),
            request.SelectedOrderId.Trim(),
            input.ReceivedAt,
            cancellationToken);
        if (context is null)
        {
            throw new AiResourceNotFoundException();
        }

        return StageResult<VerifiedOrderContext>.Continue(
            new VerifiedOrderContext(input, context),
            new AiStageResult(
                "ContextRetrieval",
                "Passed",
                ["SESSION_ORDER_CONTEXT_SCOPED"],
                ["BR-RET-002"],
                [new SafeEvidence("scenarioId", context.ScenarioId)]));
    }
}
