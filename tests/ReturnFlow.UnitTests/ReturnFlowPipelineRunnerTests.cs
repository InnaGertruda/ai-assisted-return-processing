using ReturnFlow.Application;
using Xunit;

namespace ReturnFlow.UnitTests;

public sealed class ReturnFlowPipelineRunnerTests
{
    private static readonly InterpretReturnMessageRequest Request = new(
        "session-1",
        "order-1",
        "submission-1",
        "I want to return one lamp.");

    private static readonly ReturnInterpretationContext Context = new(
        "session-1",
        "S01",
        "order-1",
        [new DemoOrderItemSummary("item-1", "LAMP", "Arc lamp", 3, 1, 0, 2, ["case-1"])]);

    [Fact]
    public async Task Terminal_stage_short_circuits_and_marks_remaining_stages_as_skipped()
    {
        var store = new RunnerStore(Context);
        var runner = ReturnFlowPipelineRunner<PipelineStart>.Start(
            Request,
            "airun-1",
            "hash-1",
            DateTimeOffset.UtcNow,
            store,
            new ExecutionTraceBuilder(),
            new OrderResultProjector());

        var afterInput = await runner.ThenAsync(
            (start, _, _) => Task.FromResult(StageResult<ValidatedReturnRequest>.Continue(
                new ValidatedReturnRequest(start.Request, start.RunId, start.PayloadHash, start.ReceivedAt),
                new AiStageResult("InputGuardrails", "Passed", ["INPUT_ACCEPTED"], ["BR-RET-010"], []))),
            ["InputGuardrails"],
            CancellationToken.None);

        var afterOrder = await afterInput.ThenAsync(
            (input, _, _) => Task.FromResult(StageResult<VerifiedOrderContext>.Continue(
                new VerifiedOrderContext(input, Context),
                new AiStageResult("ContextRetrieval", "Passed", ["SESSION_ORDER_CONTEXT_SCOPED"], ["BR-RET-002"], []))),
            ["ContextRetrieval"],
            CancellationToken.None);

        var afterInterpretation = await afterOrder.ThenAsync(
            (input, _, _) => Task.FromResult(StageResult<InterpretedReturnIntent>.Stop(
                new AiStageResult("Interpretation", "Failed", ["AI_INTERPRETATION_FAILED"], ["BR-RET-010"], []),
                "TechnicalFailure",
                new InterpretedReturnIntent(
                    input,
                    new InterpreterResult(false, null, "AI_INTERPRETATION_FAILED", AiContractVersions.Prompt, AiContractVersions.NotExecutedMode),
                    false))),
            ["Interpretation"],
            CancellationToken.None);

        var verificationExecuted = false;
        var afterVerification = await afterInterpretation.ThenAsync(
            (_, _, _) =>
            {
                verificationExecuted = true;
                return Task.FromResult(StageResult<VerifiedReturnIntent>.Continue(default!, []));
            },
            ["SchemaVerification", "GroundingVerification"],
            CancellationToken.None);

        var eligibilityExecuted = false;
        var afterEligibility = await afterVerification.ThenAsync(
            (_, _, _) =>
            {
                eligibilityExecuted = true;
                return Task.FromResult(StageResult<ReturnEligibilityDecision>.Continue(default!, []));
            },
            ["BusinessValidation"],
            CancellationToken.None);

        var commitExecuted = false;
        var afterCommit = await afterEligibility.ThenAsync(
            (_, _, _) =>
            {
                commitExecuted = true;
                return Task.FromResult(StageResult<ReturnExecutionResult>.Continue(default!, []));
            },
            ["Commit"],
            CancellationToken.None);

        var result = await afterCommit.CompleteAsync(CancellationToken.None);

        Assert.False(verificationExecuted);
        Assert.False(eligibilityExecuted);
        Assert.False(commitExecuted);
        Assert.Equal("TechnicalFailure", result.Trace.FinalOutcome);
        Assert.Contains(result.Trace.Stages, x => x.Stage == "SchemaVerification" && x.Status == "Skipped");
        Assert.Contains(result.Trace.Stages, x => x.Stage == "GroundingVerification" && x.Status == "Skipped");
        Assert.Contains(result.Trace.Stages, x => x.Stage == "BusinessValidation" && x.Status == "Skipped");
        Assert.Contains(result.Trace.Stages, x => x.Stage == "Commit" && x.Status == "Skipped");
        Assert.Single(store.SavedTraces);
        Assert.Null(store.CommitRequest);
    }

    [Fact]
    public async Task Idempotency_replay_returns_stored_result_without_new_trace_or_commit()
    {
        var replay = new AiExecutionTrace(
            "airun-existing",
            Request.DemoSessionId,
            "S01",
            AiContractVersions.NotExecutedMode,
            DateTimeOffset.UtcNow,
            AiContractVersions.Prompt,
            AiContractVersions.Schema,
            "Accepted",
            "Committed",
            "case-1",
            null,
            []);

        var store = new RunnerStore(Context)
        {
            IdempotencyResult = new IdempotencyCheckResult(IdempotencyCheckStatus.Match, replay),
        };

        var runner = ReturnFlowPipelineRunner<PipelineStart>.Start(
            Request,
            "airun-2",
            "hash-2",
            DateTimeOffset.UtcNow,
            store,
            new ExecutionTraceBuilder(),
            new OrderResultProjector());

        var afterInput = await runner.ThenAsync(
            (start, _, _) => Task.FromResult(StageResult<ValidatedReturnRequest>.Continue(
                new ValidatedReturnRequest(start.Request, start.RunId, start.PayloadHash, start.ReceivedAt),
                new AiStageResult("InputGuardrails", "Passed", ["INPUT_ACCEPTED"], ["BR-RET-010"], []))),
            ["InputGuardrails"],
            CancellationToken.None);

        var afterOrder = await afterInput.ThenAsync(
            (input, _, _) => Task.FromResult(StageResult<VerifiedOrderContext>.Continue(
                new VerifiedOrderContext(input, Context),
                new AiStageResult("ContextRetrieval", "Passed", ["SESSION_ORDER_CONTEXT_SCOPED"], ["BR-RET-002"], []))),
            ["ContextRetrieval"],
            CancellationToken.None);

        var afterIdempotency = await afterOrder.CheckIdempotencyAsync(
            (_, _) => Task.FromResult(store.IdempotencyResult),
            CancellationToken.None);

        var afterInterpretation = await afterIdempotency.ThenAsync<InterpretedReturnIntent>(
            (_, _, _) => throw new InvalidOperationException("Interpretation should not execute on replay."),
            ["Interpretation"],
            CancellationToken.None);

        var afterVerification = await afterInterpretation.ThenAsync<VerifiedReturnIntent>(
            (_, _, _) => throw new InvalidOperationException("Verification should not execute on replay."),
            ["SchemaVerification", "GroundingVerification"],
            CancellationToken.None);

        var afterEligibility = await afterVerification.ThenAsync<ReturnEligibilityDecision>(
            (_, _, _) => throw new InvalidOperationException("Eligibility should not execute on replay."),
            ["BusinessValidation"],
            CancellationToken.None);

        var afterCommit = await afterEligibility.ThenAsync<ReturnExecutionResult>(
            (_, _, _) => throw new InvalidOperationException("Commit should not execute on replay."),
            ["Commit"],
            CancellationToken.None);

        var result = await afterCommit.CompleteAsync(CancellationToken.None);

        Assert.Same(replay, result.Trace);
        Assert.True(result.Processing.ReusedStoredResult);
        Assert.False(result.Processing.AiInterpretationExecutedThisRequest);
        Assert.Empty(store.SavedTraces);
        Assert.Null(store.CommitRequest);
    }

    private sealed class RunnerStore(ReturnInterpretationContext context) : IReturnInterpretationStore
    {
        public List<AiExecutionTrace> SavedTraces { get; } = [];

        public ReturnCommitRequest? CommitRequest { get; private set; }

        public IdempotencyCheckResult IdempotencyResult { get; init; } =
            new(IdempotencyCheckStatus.NotFound);

        public Task<ReturnInterpretationContext?> GetContextAsync(
            string sessionId,
            string orderId,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult<ReturnInterpretationContext?>(
                sessionId == context.DemoSessionId && orderId == context.OrderId ? context : null);

        public Task<IdempotencyCheckResult> CheckIdempotencyAsync(
            string sessionId,
            string submissionKey,
            string payloadHash,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult(IdempotencyResult);

        public Task<StoredTraceResult> SaveTraceAsync(
            AiExecutionTrace trace,
            string submissionKey,
            string payloadHash,
            CancellationToken cancellationToken)
        {
            SavedTraces.Add(trace);
            return Task.FromResult(new StoredTraceResult(trace, false));
        }

        public Task<StoredTraceResult> CommitAsync(
            ReturnCommitRequest request,
            CancellationToken cancellationToken)
        {
            CommitRequest = request;
            throw new InvalidOperationException("Commit should not execute in these runner tests.");
        }

        public Task<AiExecutionTrace?> GetTraceAsync(
            string sessionId,
            string runId,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult<AiExecutionTrace?>(null);
    }
}
