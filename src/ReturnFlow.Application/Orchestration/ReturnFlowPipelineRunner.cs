namespace ReturnFlow.Application;

internal sealed class ReturnFlowPipelineRunner<TCurrent>
{
    private readonly ReturnFlowPipelineRuntime runtime;
    private readonly TCurrent current;

    private ReturnFlowPipelineRunner(ReturnFlowPipelineRuntime runtime, TCurrent current)
    {
        this.runtime = runtime;
        this.current = current;
    }

    public static ReturnFlowPipelineRunner<PipelineStart> Start(
        InterpretReturnMessageRequest request,
        string runId,
        string payloadHash,
        DateTimeOffset receivedAt,
        IReturnInterpretationStore store,
        ExecutionTraceBuilder traceBuilder,
        OrderResultProjector resultProjector) =>
        new(
            new ReturnFlowPipelineRuntime(store, traceBuilder, resultProjector),
            new PipelineStart(request, runId, payloadHash, receivedAt));

    public IReadOnlyList<AiStageResult> Stages => runtime.Stages;

    public async Task<ReturnFlowPipelineRunner<TNext>> ThenAsync<TNext>(
        Func<TCurrent, IReadOnlyList<AiStageResult>, CancellationToken, Task<StageResult<TNext>>> stage,
        IReadOnlyList<string> stageIds,
        CancellationToken cancellationToken)
    {
        if (runtime.IsTerminated)
        {
            runtime.AddSkipped(stageIds);
            return new ReturnFlowPipelineRunner<TNext>(runtime, default!);
        }

        var result = await stage(current, runtime.Stages, cancellationToken);
        runtime.AddEvidence(result.Evidence);
        if (result.CanContinue)
        {
            return new ReturnFlowPipelineRunner<TNext>(runtime, result.RequiredValue);
        }

        runtime.SetTerminal(result.FinalOutcome!, result.Value is null ? current! : result.Value);
        return new ReturnFlowPipelineRunner<TNext>(runtime, result.Value!);
    }

    public async Task<ReturnFlowPipelineRunner<TCurrent>> CheckIdempotencyAsync(
        Func<TCurrent, CancellationToken, Task<IdempotencyCheckResult>> check,
        CancellationToken cancellationToken)
    {
        if (runtime.IsTerminated)
        {
            return this;
        }

        var idempotency = await check(current, cancellationToken);
        if (idempotency.Status == IdempotencyCheckStatus.Conflict)
        {
            throw new AiSubmissionConflictException();
        }

        if (idempotency.Status == IdempotencyCheckStatus.Match)
        {
            runtime.SetStoredReplay(idempotency.Trace!);
        }

        return this;
    }

    public async Task<InterpretReturnMessageResult> CompleteAsync(CancellationToken cancellationToken)
    {
        if (runtime.StoredReplay is not null)
        {
            return BuildResult(new StoredTraceResult(runtime.StoredReplay, true), interpretationExecuted: false);
        }

        if (runtime.TerminalState is ReturnExecutionResult execution)
        {
            return BuildResult(execution.Stored, execution.InterpretationExecuted);
        }

        if (runtime.TerminalOutcome is null)
        {
            throw new InvalidOperationException("The pipeline completed without a terminal result.");
        }

        var stored = await runtime.PersistTerminalTraceAsync(cancellationToken);
        return BuildResult(stored, runtime.InterpretationExecutedForTerminalState());
    }

    private static InterpretReturnMessageResult BuildResult(
        StoredTraceResult stored,
        bool interpretationExecuted)
    {
        var reused = stored.ReusedStoredResult;
        var created = !reused
            && stored.Trace.FinalOutcome == "Accepted"
            && stored.Trace.CommitStatus == "Committed"
            && stored.Trace.CreatedReturnCaseId is not null;
        return new InterpretReturnMessageResult(
            stored.Trace,
            new AiRunProcessingMetadata(
                reused ? "ReusedStoredResult" : "NewlyProcessed",
                reused,
                interpretationExecuted,
                created,
                created));
    }
}

internal sealed class ReturnFlowPipelineRuntime(
    IReturnInterpretationStore store,
    ExecutionTraceBuilder traceBuilder,
    OrderResultProjector resultProjector)
{
    private readonly List<AiStageResult> stages = [];

    public IReadOnlyList<AiStageResult> Stages => stages;

    public bool IsTerminated => StoredReplay is not null || TerminalOutcome is not null;

    public AiExecutionTrace? StoredReplay { get; private set; }

    public string? TerminalOutcome { get; private set; }

    public object? TerminalState { get; private set; }

    public void AddEvidence(IReadOnlyList<AiStageResult> evidence)
    {
        if (evidence.Count == 0)
        {
            return;
        }

        stages.AddRange(evidence);
    }

    public void AddSkipped(IReadOnlyList<string> stageIds)
    {
        if (StoredReplay is not null || stageIds.Count == 0)
        {
            return;
        }

        foreach (var stageId in stageIds)
        {
            stages.Add(PipelineEvidenceCatalog.Skipped(stageId));
        }
    }

    public void SetTerminal(string outcome, object state)
    {
        TerminalOutcome = outcome;
        TerminalState = state;
    }

    public void SetStoredReplay(AiExecutionTrace trace)
    {
        StoredReplay = trace;
    }

    public bool InterpretationExecutedForTerminalState() => TerminalState switch
    {
        InterpretedReturnIntent interpreted => interpreted.InterpretationExecuted,
        VerifiedReturnIntent verified => verified.InterpretedIntent.InterpretationExecuted,
        ReturnEligibilityDecision decision => decision.VerifiedIntent.InterpretedIntent.InterpretationExecuted,
        ReturnExecutionResult execution => execution.InterpretationExecuted,
        _ => false,
    };

    public async Task<StoredTraceResult> PersistTerminalTraceAsync(CancellationToken cancellationToken)
    {
        if (TerminalOutcome is null || TerminalState is null)
        {
            throw new InvalidOperationException("Cannot persist a terminal trace without terminal state.");
        }

        return TerminalState switch
        {
            ValidatedReturnRequest input => await PersistInputFailureAsync(input, cancellationToken),
            InterpretedReturnIntent interpreted => await PersistInterpretationTerminalAsync(interpreted, null, [], cancellationToken),
            VerifiedReturnIntent verified => await PersistVerificationTerminalAsync(verified, cancellationToken),
            ReturnEligibilityDecision decision => await PersistEligibilityTerminalAsync(decision, cancellationToken),
            _ => throw new InvalidOperationException($"Unsupported terminal state: {TerminalState.GetType().Name}"),
        };
    }

    private async Task<StoredTraceResult> PersistInputFailureAsync(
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

        var trace = traceBuilder.CreateTrace(
                input.RunId,
                request,
                context.ScenarioId,
                input.ReceivedAt,
                TerminalOutcome!,
                null,
                stages)
            with
        {
            Policy = context.Policy ?? BusinessPolicySnapshot.Default,
            OrderItems = resultProjector.BuildOrderOutcome(context, []),
        };

        return await store.SaveTraceAsync(
            trace,
            request.SubmissionKey.Trim(),
            input.PayloadHash,
            cancellationToken);
    }

    private async Task<StoredTraceResult> PersistInterpretationTerminalAsync(
        InterpretedReturnIntent interpreted,
        ReturnIntentProposalV1? proposal,
        IReadOnlyList<ProposalTransformation> transformations,
        CancellationToken cancellationToken)
    {
        var context = interpreted.OrderContext.Context;
        var request = interpreted.OrderContext.Request;
        var trace = traceBuilder.Enrich(
            traceBuilder.CreateTrace(
                request.RunId,
                request.Request,
                context.ScenarioId,
                request.ReceivedAt,
                TerminalOutcome!,
                proposal,
                stages,
                interpreted.Interpreted.PromptVersion,
                interpreted.Interpreted.Mode),
            context,
            interpreted.Interpreted,
            resultProjector,
            transformations: transformations);

        return await store.SaveTraceAsync(
            trace,
            request.Request.SubmissionKey.Trim(),
            request.PayloadHash,
            cancellationToken);
    }

    private Task<StoredTraceResult> PersistVerificationTerminalAsync(
        VerifiedReturnIntent verified,
        CancellationToken cancellationToken) =>
        PersistInterpretationTerminalAsync(
            verified.InterpretedIntent,
            verified.ParsedProposal,
            verified.Transformations,
            cancellationToken);

    private async Task<StoredTraceResult> PersistEligibilityTerminalAsync(
        ReturnEligibilityDecision decision,
        CancellationToken cancellationToken)
    {
        var verified = decision.VerifiedIntent;
        var interpreted = verified.InterpretedIntent;
        var context = interpreted.OrderContext.Context;
        var request = interpreted.OrderContext.Request;
        var trace = traceBuilder.Enrich(
            traceBuilder.CreateTrace(
                request.RunId,
                request.Request,
                context.ScenarioId,
                request.ReceivedAt,
                TerminalOutcome!,
                verified.ParsedProposal,
                stages,
                interpreted.Interpreted.PromptVersion,
                interpreted.Interpreted.Mode),
            context,
            interpreted.Interpreted,
            resultProjector,
            decision.ItemDecisions,
            verified.Transformations,
            decision.ShippingRefundPolicy);

        return await store.SaveTraceAsync(
            trace,
            request.Request.SubmissionKey.Trim(),
            request.PayloadHash,
            cancellationToken);
    }
}
