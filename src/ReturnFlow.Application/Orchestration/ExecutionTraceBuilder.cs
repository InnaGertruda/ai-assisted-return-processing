using System.Text.RegularExpressions;

namespace ReturnFlow.Application;

internal sealed class ExecutionTraceBuilder(IBusinessRuleRegistry? registry = null)
{
    private readonly IBusinessRuleRegistry registry = registry ?? BusinessRuleRegistry.LoadDefault();

    public AiExecutionTrace CreateTrace(
        string runId,
        InterpretReturnMessageRequest request,
        string scenarioId,
        DateTimeOffset now,
        string outcome,
        ReturnIntentProposalV1? proposal,
        IReadOnlyList<AiStageResult> stages,
        string? promptVersion = null,
        string mode = AiContractVersions.NotExecutedMode) =>
        BusinessRuleEvidenceDecorator.Decorate(new(
            runId,
            request.DemoSessionId.Trim(),
            scenarioId,
            mode,
            now,
            promptVersion ?? AiContractVersions.LivePrompt,
            AiContractVersions.Schema,
            outcome,
            "Not committed",
            null,
            proposal,
            stages), registry, BusinessPolicySnapshot.Default);

    public AiExecutionTrace Enrich(
        AiExecutionTrace trace,
        ReturnInterpretationContext context,
        InterpreterResult interpreted,
        OrderResultProjector projector,
        IReadOnlyList<ItemReturnDecision>? decisions = null,
        IReadOnlyList<ProposalTransformation>? transformations = null,
        ShippingRefundPolicyDecision? shippingPolicy = null)
    {
        decisions ??= [];
        return BusinessRuleEvidenceDecorator.Decorate(trace with
        {
            OriginalLlmResponse = BoundedResponse(interpreted),
            OriginalResponseSource = interpreted.ResponseSource,
            Policy = context.Policy ?? BusinessPolicySnapshot.Default,
            ProposalTransformations = transformations ?? [],
            ItemDecisions = decisions,
            OrderItems = projector.BuildOrderOutcome(context, decisions),
            Financials = ReturnFinancialProjection.FromDecisions(
                decisions, context.CurrencyCode, context.ShipmentChargeMinorUnits, shippingPolicy),
            ShippingRefundPolicy = shippingPolicy,
        }, registry, context.Policy ?? BusinessPolicySnapshot.Default);
    }

    private static string? BoundedResponse(InterpreterResult interpreted)
    {
        var content = interpreted.OriginalOutput ?? interpreted.RawOutput;
        return content is { Length: <= 16_384 }
            && !Regex.IsMatch(content,
                @"(?i)(authorization\s*[:=]|bearer\s+[a-z0-9._-]+|api[_-]?key\s*[:=]|secret\s*[:=])")
            ? content : null;
    }
}
