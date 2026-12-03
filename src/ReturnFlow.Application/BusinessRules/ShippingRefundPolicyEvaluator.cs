namespace ReturnFlow.Application;

public sealed record ShippingRefundPolicyInput(
    bool PolicyEnabled,
    bool ShippingIncludedInScope,
    int EligibleProductsSubtotalMinorUnits,
    string? CurrencyCode,
    string? DestinationCountryCode,
    string? CampaignCode,
    int OriginalShippingChargeMinorUnits,
    bool ShippingAlreadyRefunded,
    bool BlackFridayConfiguredEnabled = true);

public sealed record ShippingRefundPolicyDecision(
    string PolicyId,
    string PolicyVersion,
    bool PolicyEnabled,
    bool ShippingIncludedInScope,
    string Result,
    string ReasonCode,
    string? MatchedRuleId,
    int EligibleProductsSubtotalMinorUnits,
    int OriginalShippingChargeMinorUnits,
    int ShippingRefundAmountMinorUnits,
    int TotalSimulatedRefundMinorUnits,
    IReadOnlyList<BusinessRuleEvaluation> RuleEvaluations)
{
    public bool BlackFridayConfiguredEnabled { get; init; } = true;
    public bool BlackFridayEffectiveEnabled => PolicyEnabled && BlackFridayConfiguredEnabled;
}

public sealed class ShippingRefundPolicyEvaluator(
    IBusinessRuleRegistry registry,
    BusinessRuleEvaluator? evaluator = null)
{
    public const string PolicyId = "BR-RET-011";
    private readonly BusinessRuleEvaluator evaluator = evaluator ?? new BusinessRuleEvaluator(registry);

    public ShippingRefundPolicyDecision Evaluate(ShippingRefundPolicyInput input)
    {
        var policy = registry.GetRequired(PolicyId);
        var prerequisite = PrerequisiteFailure(input);
        if (input.PolicyEnabled && prerequisite is not null)
            return NotApplicable(policy, input, prerequisite);

        var facts = Facts(input);
        var result = evaluator.EvaluatePolicy(PolicyId, facts,
            new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                [PolicyId] = input.PolicyEnabled,
                ["SHIP-REFUND-04"] = input.BlackFridayConfiguredEnabled,
            });
        var refundable = result.Decision.Status == "Refundable";
        var amount = refundable ? input.OriginalShippingChargeMinorUnits : 0;
        var parentStatus = input.PolicyEnabled ? "Passed" : "Disabled";
        var parent = new BusinessRuleEvaluation(
            PolicyId, parentStatus, "BusinessValidation",
            input.PolicyEnabled
                ? "Shipping refund policy evaluated from trusted purchase and return facts."
                : "Shipping refund policy is disabled for this session.",
            SafeFacts(input), result.Decision.ReasonCode,
            refundable ? "AddShippingRefund" : "NoShippingRefund")
        {
            RuleVersion = policy.Version,
            TrustedFacts = facts.Values.ToArray(),
        };
        var children = result.Evaluations.Select(ToBusinessEvaluation).ToArray();
        return new ShippingRefundPolicyDecision(
            PolicyId, policy.Version, input.PolicyEnabled, input.ShippingIncludedInScope,
            result.Decision.Status, result.Decision.ReasonCode, result.SelectedRuleId,
            input.EligibleProductsSubtotalMinorUnits, input.OriginalShippingChargeMinorUnits,
            amount, checked(input.EligibleProductsSubtotalMinorUnits + amount),
            [parent, .. children])
        {
            BlackFridayConfiguredEnabled = input.BlackFridayConfiguredEnabled,
        };
    }

    private ShippingRefundPolicyDecision NotApplicable(
        BusinessRuleDefinition policy,
        ShippingRefundPolicyInput input,
        string reason)
    {
        var parent = new BusinessRuleEvaluation(
            PolicyId, "NotApplicable", "BusinessValidation",
            "Shared shipping-refund prerequisites were not satisfied.",
            SafeFacts(input), reason, "NoShippingRefund")
        {
            RuleVersion = policy.Version,
        };
        var children = policy.ChildRuleIds.Select(id =>
        {
            var child = registry.GetRequired(id);
            return new BusinessRuleEvaluation(
                child.Id, "NotEvaluated", "BusinessValidation",
                "The parent policy prerequisites were not satisfied.", [], reason, "Inform")
            {
                RuleVersion = child.Version,
                ParentPolicyId = PolicyId,
                EvaluationOrder = child.Priority,
                Skipped = true,
                SkipReason = reason,
            };
        }).ToArray();
        return new ShippingRefundPolicyDecision(
            PolicyId, policy.Version, input.PolicyEnabled, input.ShippingIncludedInScope,
            "NotRefundable", reason, null,
            input.EligibleProductsSubtotalMinorUnits, input.OriginalShippingChargeMinorUnits,
            0, input.EligibleProductsSubtotalMinorUnits, [parent, .. children])
        {
            BlackFridayConfiguredEnabled = input.BlackFridayConfiguredEnabled,
        };
    }

    private static string? PrerequisiteFailure(ShippingRefundPolicyInput input)
    {
        if (!input.ShippingIncludedInScope) return "SHIPPING_NOT_IN_VERIFIED_SCOPE";
        if (input.EligibleProductsSubtotalMinorUnits <= 0) return "NO_ELIGIBLE_PHYSICAL_PRODUCTS";
        if (input.OriginalShippingChargeMinorUnits <= 0) return "ORIGINAL_SHIPPING_CHARGE_UNAVAILABLE";
        if (input.ShippingAlreadyRefunded) return "SHIPPING_ALREADY_REFUNDED";
        if (string.IsNullOrWhiteSpace(input.CurrencyCode)
            || string.IsNullOrWhiteSpace(input.DestinationCountryCode)
            || string.IsNullOrWhiteSpace(input.CampaignCode))
            return "SHIPPING_POLICY_FACTS_MISSING";
        return null;
    }

    private static IReadOnlyDictionary<string, TrustedFact> Facts(ShippingRefundPolicyInput input) =>
        new Dictionary<string, TrustedFact>(StringComparer.Ordinal)
        {
            ["shipping.destinationCountry"] = TrustedFact.String(
                "shipping.destinationCountry", input.DestinationCountryCode ?? string.Empty),
            ["order.campaignCode"] = TrustedFact.String(
                "order.campaignCode", input.CampaignCode ?? string.Empty),
            ["eligibleProductsSubtotalMinor"] = TrustedFact.Money(
                "eligibleProductsSubtotalMinor", input.EligibleProductsSubtotalMinorUnits,
                input.CurrencyCode ?? string.Empty),
        };

    private static BusinessRuleEvaluation ToBusinessEvaluation(RuleEngineEvaluation evaluation) =>
        new(evaluation.RuleId, evaluation.Status, "BusinessValidation",
            evaluation.Status switch
            {
                "Passed" => "Decision case matched trusted facts.",
                "NotApplicable" => "Decision case did not match trusted facts.",
                "NotEvaluated" when evaluation.SkipReason == "RULE_DISABLED" =>
                    "Decision case was skipped because its saved configuration is disabled.",
                "NotEvaluated" when evaluation.SkipReason == "PARENT_POLICY_DISABLED" =>
                    "Decision case was not evaluated because its parent policy is disabled.",
                "NotEvaluated" => "Decision case was skipped because FirstMatch already resolved the policy.",
                _ => "Decision case could not be evaluated safely.",
            }, evaluation.TrustedFacts.Select(x => new SafeEvidence(x.Name, Display(x))).ToArray(),
            evaluation.ReasonCode, evaluation.Effect)
        {
            RuleVersion = evaluation.RuleVersion,
            ParentPolicyId = evaluation.ParentPolicyId,
            EvaluationOrder = evaluation.EvaluationOrder,
            MatchedConditions = evaluation.Conditions,
            TrustedFacts = evaluation.TrustedFacts,
            Skipped = evaluation.Skipped,
            SkipReason = evaluation.SkipReason,
        };

    private static IReadOnlyList<SafeEvidence> SafeFacts(ShippingRefundPolicyInput input) =>
    [
        new("shippingIncludedInScope", input.ShippingIncludedInScope.ToString()),
        new("eligibleProductsSubtotalMinor", input.EligibleProductsSubtotalMinorUnits.ToString()),
        new("shippingChargeMinor", input.OriginalShippingChargeMinorUnits.ToString()),
        new("shippingAlreadyRefunded", input.ShippingAlreadyRefunded.ToString()),
    ];

    private static string Display(TrustedFact fact) => fact.Type switch
    {
        TrustedFactType.String => fact.StringValue ?? string.Empty,
        TrustedFactType.Money => $"{fact.IntegerValue} {fact.Currency} minor units",
        TrustedFactType.Boolean => fact.BooleanValue?.ToString() ?? string.Empty,
        _ => fact.IntegerValue?.ToString() ?? string.Empty,
    };
}
