using System.Text.Json;
using ReturnFlow.Application;
using Xunit;

namespace ReturnFlow.UnitTests;

public sealed class BusinessRuleRegistryTests
{
    [Fact]
    public void Default_registry_contains_every_documented_rule_with_explicit_code_implementation()
    {
        var registry = BusinessRuleRegistry.LoadDefault();
        var expected = new[]
        {
            "BR-RET-001", "BR-RET-002", "BR-RET-003", "BR-RET-004", "BR-RET-005",
            "BR-RET-006", "BR-RET-007", "BR-RET-008", "BR-RET-010", "BR-RET-011", "BR-RET-012", "BR-AUD-001",
            "SHIP-REFUND-01", "SHIP-REFUND-02", "SHIP-REFUND-03", "SHIP-REFUND-04",
        };

        Assert.Equal("1.0", registry.SchemaVersion);
        Assert.Equal(expected.Order(), registry.Rules.Select(x => x.Id).Order());
        Assert.All(registry.Rules, rule =>
        {
            if (rule.Type == BusinessRuleType.CodeBackedRule)
                Assert.False(string.IsNullOrWhiteSpace(rule.ImplementationKey));
            Assert.False(string.IsNullOrWhiteSpace(rule.Version));
            Assert.NotNull(rule.Source);
        });
        Assert.Equal(BusinessRuleType.DecisionPolicy, registry.GetRequired("BR-RET-011").Type);
        Assert.Equal("2.0.0", registry.GetRequired("BR-RET-011").Version);
        Assert.Equal(BusinessRuleType.CodeBackedRule, registry.GetRequired("BR-RET-012").Type);
        Assert.All(registry.GetRequired("BR-RET-011").ChildRuleIds,
            id => Assert.Equal("BR-RET-011", registry.GetRequired(id).ParentId));
        Assert.DoesNotContain(registry.Rules, rule => rule.Id == "SHIP-REFUND");
        Assert.Contains("UNVERIFIED", registry.GetRequired("BR-RET-011").Description);
    }

    [Theory]
    [InlineData("Equals", "10", 10, true)]
    [InlineData("NotEquals", "9", 10, true)]
    [InlineData("GreaterThan", "9", 10, true)]
    [InlineData("GreaterThanOrEqual", "10", 10, true)]
    [InlineData("LessThan", "11", 10, true)]
    [InlineData("LessThanOrEqual", "10", 10, true)]
    [InlineData("In", "[9,10,11]", 10, true)]
    [InlineData("NotIn", "[8,9]", 10, true)]
    public void Every_supported_operator_is_typed_and_deterministic(
        string op, string valueJson, long actual, bool expectedMatch)
    {
        var registry = BusinessRuleRegistry.Parse(PolicyJson(
            $"{{\"fact\":\"quantity\",\"operator\":\"{op}\",\"value\":{valueJson}}}"));
        var result = new BusinessRuleEvaluator(registry).EvaluatePolicy("POL-1",
            Facts(TrustedFact.Integer("quantity", actual)));

        Assert.Equal(expectedMatch ? "CASE-1" : null, result.SelectedRuleId);
        Assert.Equal(expectedMatch ? "MATCH" : "DEFAULT", result.Decision.ReasonCode);
    }

    [Fact]
    public void All_and_any_groups_use_registered_typed_facts()
    {
        const string condition = """
        {"all":[
          {"fact":"quantity","operator":"GreaterThanOrEqual","value":2},
          {"any":[
            {"fact":"channel","operator":"Equals","value":"Email"},
            {"fact":"channel","operator":"Equals","value":"Chat"}
          ]}
        ]}
        """;
        var evaluator = new BusinessRuleEvaluator(BusinessRuleRegistry.Parse(PolicyJson(condition)));

        var result = evaluator.EvaluatePolicy("POL-1", Facts(
            TrustedFact.Integer("quantity", 2), TrustedFact.String("channel", "Chat")));

        Assert.Equal("CASE-1", result.SelectedRuleId);
        Assert.Equal(3, result.Evaluations[0].Conditions.Count);
        Assert.Equal(2, result.Evaluations[0].TrustedFacts.Count);
    }

    [Fact]
    public void First_match_uses_priority_and_marks_remaining_children_not_evaluated()
    {
        var registry = BusinessRuleRegistry.Parse(TwoCasePolicyJson(enabled: true));
        var result = new BusinessRuleEvaluator(registry).EvaluatePolicy("POL-1",
            Facts(TrustedFact.Integer("quantity", 5)));

        Assert.Equal("CASE-HIGH", result.SelectedRuleId);
        Assert.Equal("HIGH", result.Decision.ReasonCode);
        Assert.Equal("NotEvaluated", result.Evaluations.Single(x => x.RuleId == "CASE-LOW").Status);
        Assert.Equal("FIRST_MATCH_SELECTED", result.Evaluations.Single(x => x.RuleId == "CASE-LOW").SkipReason);
    }

    [Fact]
    public void Disabled_parent_returns_disabled_result_and_does_not_evaluate_children()
    {
        var registry = BusinessRuleRegistry.Parse(TwoCasePolicyJson(enabled: false));
        var result = new BusinessRuleEvaluator(registry).EvaluatePolicy("POL-1", new Dictionary<string, TrustedFact>());

        Assert.Equal("POLICY_DISABLED", result.Decision.ReasonCode);
        Assert.All(result.Evaluations, evaluation =>
        {
            Assert.Equal("NotEvaluated", evaluation.Status);
            Assert.True(evaluation.Skipped);
            Assert.Equal("PARENT_POLICY_DISABLED", evaluation.SkipReason);
        });
    }

    [Fact]
    public void Nonmatching_cases_are_not_applicable_and_policy_uses_default()
    {
        var result = new BusinessRuleEvaluator(BusinessRuleRegistry.Parse(TwoCasePolicyJson(enabled: true)))
            .EvaluatePolicy("POL-1", Facts(TrustedFact.Integer("quantity", 0)));

        Assert.Null(result.SelectedRuleId);
        Assert.Equal("DEFAULT", result.Decision.ReasonCode);
        Assert.All(result.Evaluations, evaluation => Assert.Equal("NotApplicable", evaluation.Status));
    }

    [Theory]
    [InlineData("UNKNOWN_TRUSTED_FACT")]
    [InlineData("FACT_TYPE_MISMATCH")]
    public void Unknown_or_wrongly_typed_facts_fail_safely(string expectedReason)
    {
        var evaluator = new BusinessRuleEvaluator(BusinessRuleRegistry.Parse(PolicyJson(
            "{\"fact\":\"quantity\",\"operator\":\"GreaterThan\",\"value\":1}")));
        var facts = expectedReason == "UNKNOWN_TRUSTED_FACT"
            ? new Dictionary<string, TrustedFact>()
            : Facts(TrustedFact.String("quantity", "many"));

        var result = evaluator.EvaluatePolicy("POL-1", facts);

        Assert.Equal("Failed", result.Decision.Status);
        Assert.Equal(expectedReason, result.Decision.ReasonCode);
    }

    [Fact]
    public void Currency_mismatch_fails_safely_and_money_uses_minor_units()
    {
        var evaluator = new BusinessRuleEvaluator(BusinessRuleRegistry.Parse(PolicyJson(
            "{\"fact\":\"amount\",\"operator\":\"GreaterThanOrEqual\",\"value\":1000,\"currency\":\"EUR\"}")));

        var result = evaluator.EvaluatePolicy("POL-1",
            Facts(TrustedFact.Money("amount", 1200, "PLN")));

        Assert.Equal("CURRENCY_MISMATCH", result.Decision.ReasonCode);
    }

    [Fact]
    public void Malformed_json_unknown_properties_unsupported_operators_and_duplicate_priorities_are_rejected()
    {
        Assert.Throws<BusinessRuleRegistryValidationException>(() => BusinessRuleRegistry.Parse("{"));
        Assert.Throws<BusinessRuleRegistryValidationException>(() => BusinessRuleRegistry.Parse(
            PolicyJson("{\"fact\":\"quantity\",\"operator\":\"RunScript\",\"value\":1}")));
        Assert.Throws<BusinessRuleRegistryValidationException>(() => BusinessRuleRegistry.Parse(
            PolicyJson("{\"fact\":\"quantity\",\"operator\":\"Equals\",\"value\":1}")
                .Replace("\"reasonCode\":\"MATCH\"", "\"reasonCode\":\"MATCH\",\"script\":\"danger\"")));
        Assert.Throws<BusinessRuleRegistryValidationException>(() => BusinessRuleRegistry.Parse(
            TwoCasePolicyJson(enabled: true).Replace("\"priority\":20", "\"priority\":10")));
    }

    [Fact]
    public void Code_backed_implementation_resolution_is_explicit_and_missing_keys_fail()
    {
        var registry = BusinessRuleRegistry.LoadDefault();
        var implementations = registry.Rules.Where(x => x.Type == BusinessRuleType.CodeBackedRule).Select(x =>
            (ICodeBackedRuleImplementation)new ExistingStageRuleImplementation(x.ImplementationKey!)).ToArray();
        var resolver = new CodeBackedRuleImplementationRegistry(implementations);

        resolver.Validate(registry);
        Assert.Equal("return-capacity.authoritative-allocation",
            resolver.Resolve("return-capacity.authoritative-allocation").Key);
        Assert.Throws<KeyNotFoundException>(() =>
            new CodeBackedRuleImplementationRegistry([]).Validate(registry));
    }

    [Fact]
    public void Trace_evidence_contains_rule_version_and_effective_configuration()
    {
        var builder = new ExecutionTraceBuilder(BusinessRuleRegistry.LoadDefault());
        var request = new InterpretReturnMessageRequest("session", "order", "key", "message");
        var stage = new AiStageResult("BusinessValidation", "Passed", ["PREFLIGHT_ELIGIBLE"],
            ["BR-RET-004"], [])
        {
            RuleEvaluations =
            [
                new BusinessRuleEvaluation("BR-RET-004", "Passed", "BusinessValidation",
                    "Capacity remains.", [], "BR_RET_004_PASSED", "Inform"),
            ],
        };

        var trace = builder.CreateTrace("run", request, "scenario", DateTimeOffset.UnixEpoch,
            "Accepted", null, [stage]);

        Assert.Equal("1.0", trace.BusinessRuleRegistrySchemaVersion);
        Assert.Equal("1.0.0", trace.Stages[0].RuleEvaluations[0].RuleVersion);
        Assert.True(trace.RuleConfiguration.Single(x => x.RuleId == "BR-RET-011").Enabled);
    }

    [Fact]
    public void Historical_trace_without_registry_fields_remains_readable()
    {
        const string json = """
        {"runId":"run","demoSessionId":"session","scenarioId":"scenario","mode":"RecordedGroq",
        "receivedAt":"2026-11-20T00:00:00Z","promptVersion":"v1","schemaVersion":"1.0",
        "finalOutcome":"CannotProceed","commitStatus":"Not committed","createdReturnCaseId":null,
        "proposal":null,"stages":[{"stage":"BusinessValidation","status":"Failed","reasonCodes":["OLD"],
        "ruleReferences":["BR-RET-004"],"safeEvidence":[],"ruleEvaluations":[{"ruleId":"BR-RET-004",
        "status":"Failed","stage":"BusinessValidation","explanation":"Historical","safeFacts":[]}]}]}
        """;

        var trace = JsonSerializer.Deserialize<AiExecutionTrace>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(trace);
        Assert.Null(trace.BusinessRuleRegistrySchemaVersion);
        Assert.Empty(trace.RuleConfiguration);
        Assert.Null(trace.Stages[0].RuleEvaluations[0].RuleVersion);
    }

    [Fact]
    public void Snapshot_distinguishes_saved_child_configuration_from_parent_effective_state()
    {
        var registry = BusinessRuleRegistry.LoadDefault();
        var snapshot = registry.Snapshot(new Dictionary<string, bool>
        {
            ["BR-RET-011"] = false,
            ["SHIP-REFUND-04"] = true,
        });

        var child = snapshot.Single(x => x.RuleId == "SHIP-REFUND-04");
        Assert.True(child.ConfiguredEnabled);
        Assert.False(child.EffectiveEnabled);
        Assert.False(child.Enabled);
        Assert.True(child.Configurable);
    }

    private static Dictionary<string, TrustedFact> Facts(params TrustedFact[] facts) =>
        facts.ToDictionary(x => x.Name, StringComparer.Ordinal);

    private static string PolicyJson(string condition) => $$$"""
    {
      "schemaVersion":"1.0",
      "rules":[
        {"id":"POL-1","name":"Policy","description":"Test policy","type":"DecisionPolicy","version":"1.0.0",
         "status":"Active","enabled":true,"reasonCode":"POLICY","childRuleIds":["CASE-1"],
         "evaluationStrategy":"FirstMatch","defaultResult":{"status":"Passed","effect":"Inform","reasonCode":"DEFAULT"},
         "disabledResult":{"status":"Disabled","effect":"Inform","reasonCode":"POLICY_DISABLED"}},
        {"id":"CASE-1","name":"Case","description":"Test case","type":"DecisionCase","version":"1.0.0",
         "status":"Active","parentId":"POL-1","enabled":true,"priority":10,"condition":{{{condition}}},
         "result":{"status":"Passed","effect":"Allow","reasonCode":"MATCH"},"reasonCode":"MATCH"}
      ]
    }
    """;

    private static string TwoCasePolicyJson(bool enabled) => $$$"""
    {
      "schemaVersion":"1.0",
      "rules":[
        {"id":"POL-1","name":"Policy","description":"Test policy","type":"DecisionPolicy","version":"1.0.0",
         "status":"Active","enabled":{{{enabled.ToString().ToLowerInvariant()}}},"reasonCode":"POLICY","childRuleIds":["CASE-LOW","CASE-HIGH"],
         "evaluationStrategy":"FirstMatch","defaultResult":{"status":"Passed","effect":"Inform","reasonCode":"DEFAULT"},
         "disabledResult":{"status":"Disabled","effect":"Inform","reasonCode":"POLICY_DISABLED"}},
        {"id":"CASE-LOW","name":"Low","description":"Later case","type":"DecisionCase","version":"1.0.0",
         "status":"Active","parentId":"POL-1","enabled":true,"priority":20,
         "condition":{"fact":"quantity","operator":"GreaterThan","value":1},
         "result":{"status":"Passed","effect":"Allow","reasonCode":"LOW"},"reasonCode":"LOW"},
        {"id":"CASE-HIGH","name":"High","description":"First case","type":"DecisionCase","version":"1.0.0",
         "status":"Active","parentId":"POL-1","enabled":true,"priority":10,
         "condition":{"fact":"quantity","operator":"GreaterThan","value":1},
         "result":{"status":"Passed","effect":"Allow","reasonCode":"HIGH"},"reasonCode":"HIGH"}
      ]
    }
    """;
}
