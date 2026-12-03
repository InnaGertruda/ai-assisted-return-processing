namespace ReturnFlow.Application;

internal static class PipelineEvidenceCatalog
{
    public static AiStageResult Skipped(string stage) =>
        new(
            stage,
            "Skipped",
            ["UPSTREAM_STAGE_DID_NOT_PASS"],
            [],
            [])
        {
            RuleEvaluations = NotEvaluatedRulesForStage(
                stage,
                "An earlier pipeline stage prevented this rule from being evaluated."),
        };

    public static IReadOnlyList<BusinessRuleEvaluation> NotEvaluatedRulesForStage(
        string stage,
        string explanation) =>
        stage switch
        {
            "SchemaVerification" => [NotEvaluated("BR-RET-003", stage, explanation)],
            "GroundingVerification" =>
            [
                NotEvaluated("BR-RET-002", stage, explanation),
                NotEvaluated("BR-RET-008", stage, explanation),
            ],
            "BusinessValidation" =>
            [
                NotEvaluated("BR-RET-004", stage, explanation),
                NotEvaluated("BR-RET-007", stage, explanation),
                NotEvaluated("BR-RET-012", stage, explanation),
                NotEvaluated("BR-RET-010", stage, explanation),
            ],
            "Commit" =>
            [
                NotEvaluated("BR-RET-001", stage, explanation),
                NotEvaluated("BR-RET-002", stage, explanation),
                NotEvaluated("BR-RET-003", stage, explanation),
                NotEvaluated("BR-RET-004", stage, explanation),
                NotEvaluated("BR-RET-005", stage, explanation),
                NotEvaluated("BR-RET-006", stage, explanation),
                NotEvaluated("BR-AUD-001", stage, explanation),
            ],
            _ => [],
        };

    private static BusinessRuleEvaluation NotEvaluated(
        string ruleId,
        string stage,
        string explanation) =>
        new(
            ruleId,
            "NotEvaluated",
            stage,
            explanation,
            [],
            $"{ruleId.Replace('-', '_')}_NOTEVALUATED",
            "Inform");
}
