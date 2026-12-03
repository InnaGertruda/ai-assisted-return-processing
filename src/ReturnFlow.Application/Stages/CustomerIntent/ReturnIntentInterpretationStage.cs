namespace ReturnFlow.Application;

internal sealed class ReturnIntentInterpretationStage(IReturnIntentInterpreter interpreter)
    : IFlowStage<VerifiedOrderContext, InterpretedReturnIntent>
{
    public async Task<StageResult<InterpretedReturnIntent>> ExecuteAsync(
        VerifiedOrderContext input,
        CancellationToken cancellationToken)
    {
        var request = input.Request.Request;
        var context = input.Context;
        var interpreted = await interpreter.InterpretAsync(
            new InterpreterRequest(
                context.ScenarioId,
                request.Message.Trim(),
                context,
                request.ClientPartition),
            cancellationToken);
        var interpretationExecuted = interpreted.Mode == AiContractVersions.LiveMode;
        var interpretedIntent = new InterpretedReturnIntent(input, interpreted, interpretationExecuted);

        if (!interpreted.Matched || interpreted.RawOutput is null)
        {
            return StageResult<InterpretedReturnIntent>.Stop(
                new AiStageResult(
                    "Interpretation",
                    "Failed",
                    [interpreted.FailureReasonCode ?? "AI_INTERPRETATION_FAILED"],
                    ["BR-RET-010"],
                    []),
                "TechnicalFailure",
                interpretedIntent);
        }

        return StageResult<InterpretedReturnIntent>.Continue(
            interpretedIntent,
            new AiStageResult(
                "Interpretation",
                "Passed",
                [interpreted.Mode switch
                {
                    AiContractVersions.RecordedMode => "RECORDED_GROQ_RESPONSE_LOADED",
                    AiContractVersions.TestAuthoredMode => "TEST_AUTHORED_DEMONSTRATION_LOADED",
                    _ => "LIVE_PROVIDER_RESPONSE_RECEIVED",
                }],
                ["BR-RET-010"],
                [new SafeEvidence("interpretationSource", interpreted.Mode)]));
    }
}
