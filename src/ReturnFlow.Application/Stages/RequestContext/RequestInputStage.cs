namespace ReturnFlow.Application;

internal sealed class RequestInputStage : IFlowStage<PipelineStart, ValidatedReturnRequest>
{
    private const int MaximumMessageLength = 2_000;

    public Task<StageResult<ValidatedReturnRequest>> ExecuteAsync(
        PipelineStart input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = input.Request;
        var validated = new ValidatedReturnRequest(
            request,
            input.RunId,
            input.PayloadHash,
            input.ReceivedAt);

        var failureReason = ValidateInput(request);
        if (failureReason is not null)
        {
            return Task.FromResult(StageResult<ValidatedReturnRequest>.Stop(
                new AiStageResult(
                    "InputGuardrails",
                    "Failed",
                    [failureReason],
                    ["BR-RET-010"],
                    []),
                "CannotProceed",
                validated));
        }

        return Task.FromResult(StageResult<ValidatedReturnRequest>.Continue(
            validated,
            new AiStageResult(
                "InputGuardrails",
                "Passed",
                ["INPUT_ACCEPTED"],
                ["BR-RET-010"],
                [])));
    }

    private static string? ValidateInput(InterpretReturnMessageRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.SubmissionKey) || request.SubmissionKey.Trim().Length > 120)
        {
            return "SUBMISSION_KEY_INVALID";
        }

        if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > MaximumMessageLength)
        {
            return "MESSAGE_INVALID";
        }

        return null;
    }
}
