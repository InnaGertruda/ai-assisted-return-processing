namespace ReturnFlow.Application;

public static class BusinessRuleEvidenceDecorator
{
    public static AiExecutionTrace Decorate(
        AiExecutionTrace trace,
        IBusinessRuleRegistry registry,
        BusinessPolicySnapshot policy)
    {
        var overrides = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["BR-RET-011"] = policy.BrRet011Enabled,
            ["SHIP-REFUND-04"] = policy.ShippingRefundBlackFridayEnabled,
        };
        var stages = trace.Stages.Select(stage => stage with
        {
            RuleEvaluations = stage.RuleEvaluations.Select(evaluation =>
            {
                BusinessRuleDefinition? definition = null;
                try { definition = registry.GetRequired(evaluation.RuleId); }
                catch (KeyNotFoundException) { }
                return definition is null ? evaluation : evaluation with
                {
                    RuleVersion = definition.Version,
                    ParentPolicyId = definition.ParentId,
                    EvaluationOrder = definition.Priority,
                    Skipped = evaluation.Status == "NotEvaluated",
                    SkipReason = evaluation.Status == "NotEvaluated" ? evaluation.ReasonCode : null,
                };
            }).ToArray(),
        }).ToArray();
        return trace with
        {
            Stages = stages,
            BusinessRuleRegistrySchemaVersion = registry.SchemaVersion,
            RuleConfiguration = registry.Snapshot(overrides),
        };
    }
}
