using ReturnFlow.Application;
using Xunit;

namespace ReturnFlow.UnitTests;

public sealed class ShippingRefundPolicyTests
{
    private readonly ShippingRefundPolicyEvaluator evaluator = new(BusinessRuleRegistry.LoadDefault());

    public static TheoryData<string, string, int, bool, string, string?> Matrix => new()
    {
        { "PL", "REGULAR", 800, false, "SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE", null },
        { "PL", "REGULAR", 1000, false, "SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE", null },
        { "PL", "REGULAR", 1001, true, "POLAND_THRESHOLD_MET", "SHIP-REFUND-02" },
        { "PL", "REGULAR", 1500, true, "POLAND_THRESHOLD_MET", "SHIP-REFUND-02" },
        { "PL", "BLACK_FRIDAY", 500, true, "BLACK_FRIDAY_EXCEPTION", "SHIP-REFUND-04" },
        { "DE", "REGULAR", 1500, false, "SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE", null },
        { "DE", "REGULAR", 2000, false, "SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE", null },
        { "DE", "REGULAR", 2001, true, "STANDARD_THRESHOLD_MET", "SHIP-REFUND-03" },
        { "DE", "BLACK_FRIDAY", 500, true, "BLACK_FRIDAY_EXCEPTION", "SHIP-REFUND-04" },
        { "GB", "REGULAR", 10000, false, "UK_SHIPPING_REFUND_EXCLUDED", "SHIP-REFUND-01" },
        { "GB", "BLACK_FRIDAY", 10000, false, "UK_SHIPPING_REFUND_EXCLUDED", "SHIP-REFUND-01" },
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Required_country_campaign_threshold_matrix_uses_strict_greater_than(
        string country, string campaign, int subtotal, bool refundable,
        string reason, string? matchedRule)
    {
        var result = Evaluate(country, campaign, subtotal);

        Assert.Equal(refundable ? 1499 : 0, result.ShippingRefundAmountMinorUnits);
        Assert.Equal(reason, result.ReasonCode);
        Assert.Equal(matchedRule, result.MatchedRuleId);
        Assert.Equal(subtotal + (refundable ? 1499 : 0), result.TotalSimulatedRefundMinorUnits);
    }

    [Fact]
    public void Black_friday_poland_selects_priority_20_and_skips_later_matching_threshold()
    {
        var result = Evaluate("PL", "BLACK_FRIDAY", 1500);

        Assert.Equal("NotApplicable", Child(result, "SHIP-REFUND-01").Status);
        Assert.Equal(10, Child(result, "SHIP-REFUND-01").EvaluationOrder);
        Assert.Equal("Passed", Child(result, "SHIP-REFUND-04").Status);
        Assert.Equal(20, Child(result, "SHIP-REFUND-04").EvaluationOrder);
        Assert.Equal("NotEvaluated", Child(result, "SHIP-REFUND-02").Status);
        Assert.Equal(30, Child(result, "SHIP-REFUND-02").EvaluationOrder);
        Assert.Equal("FIRST_MATCH_SELECTED", Child(result, "SHIP-REFUND-02").SkipReason);
        Assert.Equal("NotEvaluated", Child(result, "SHIP-REFUND-03").Status);
        Assert.Equal(40, Child(result, "SHIP-REFUND-03").EvaluationOrder);
    }

    [Fact]
    public void Uk_black_friday_selects_exclusion_and_skips_all_later_cases()
    {
        var result = Evaluate("GB", "BLACK_FRIDAY", 10000);

        Assert.Equal("Passed", Child(result, "SHIP-REFUND-01").Status);
        Assert.All(result.RuleEvaluations.Where(x => x.RuleId != "SHIP-REFUND-01" && x.ParentPolicyId == "BR-RET-011"),
            evaluation => Assert.Equal("NotEvaluated", evaluation.Status));
        Assert.Equal(0, result.ShippingRefundAmountMinorUnits);
    }

    [Fact]
    public void Disabled_parent_skips_every_child_even_for_black_friday()
    {
        var result = Evaluate("PL", "BLACK_FRIDAY", 500, enabled: false);

        Assert.Equal("Disabled", result.RuleEvaluations[0].Status);
        Assert.Equal("SHIPPING_REFUND_POLICY_DISABLED", result.ReasonCode);
        Assert.All(result.RuleEvaluations.Skip(1), x =>
        {
            Assert.Equal("NotEvaluated", x.Status);
            Assert.Equal("PARENT_POLICY_DISABLED", x.SkipReason);
            Assert.Empty(x.MatchedConditions);
            Assert.Empty(x.TrustedFacts);
        });
        Assert.Equal(0, result.ShippingRefundAmountMinorUnits);
    }

    [Fact]
    public void Disabled_black_friday_case_is_skipped_and_poland_threshold_continues()
    {
        var result = evaluator.Evaluate(new ShippingRefundPolicyInput(
            true, true, 1500, "PLN", "PL", "BLACK_FRIDAY", 1499, false,
            BlackFridayConfiguredEnabled: false));

        Assert.Equal("NotEvaluated", Child(result, "SHIP-REFUND-04").Status);
        Assert.Equal("RULE_DISABLED", Child(result, "SHIP-REFUND-04").SkipReason);
        Assert.Equal("Passed", Child(result, "SHIP-REFUND-02").Status);
        Assert.Equal("SHIP-REFUND-02", result.MatchedRuleId);
        Assert.True(result.ShippingRefundAmountMinorUnits > 0);
    }

    [Fact]
    public void Disabled_black_friday_case_uses_default_for_below_threshold_germany()
    {
        var result = evaluator.Evaluate(new ShippingRefundPolicyInput(
            true, true, 500, "PLN", "DE", "BLACK_FRIDAY", 1499, false,
            BlackFridayConfiguredEnabled: false));

        Assert.Equal("SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE", result.ReasonCode);
        Assert.Null(result.MatchedRuleId);
        Assert.Equal(0, result.ShippingRefundAmountMinorUnits);
    }

    [Theory]
    [InlineData(false, 1500, 1499, false, "SHIPPING_NOT_IN_VERIFIED_SCOPE")]
    [InlineData(true, 0, 1499, false, "NO_ELIGIBLE_PHYSICAL_PRODUCTS")]
    [InlineData(true, 1500, 0, false, "ORIGINAL_SHIPPING_CHARGE_UNAVAILABLE")]
    [InlineData(true, 1500, 1499, true, "SHIPPING_ALREADY_REFUNDED")]
    public void Shared_prerequisites_fail_closed_and_skip_children(
        bool inScope, int subtotal, int charge, bool alreadyRefunded, string reason)
    {
        var result = evaluator.Evaluate(new ShippingRefundPolicyInput(
            true, inScope, subtotal, "PLN", "PL", "BLACK_FRIDAY", charge, alreadyRefunded));

        Assert.Equal(reason, result.ReasonCode);
        Assert.Equal(0, result.ShippingRefundAmountMinorUnits);
        Assert.All(result.RuleEvaluations.Skip(1), x => Assert.Equal("NotEvaluated", x.Status));
    }

    [Theory]
    [InlineData(null, "BLACK_FRIDAY", "PLN")]
    [InlineData("PL", null, "PLN")]
    [InlineData("PL", "REGULAR", null)]
    public void Missing_required_facts_never_refund(string? country, string? campaign, string? currency)
    {
        var result = evaluator.Evaluate(new ShippingRefundPolicyInput(
            true, true, 5000, currency, country, campaign, 1499, false));

        Assert.Equal("SHIPPING_POLICY_FACTS_MISSING", result.ReasonCode);
        Assert.Equal(0, result.ShippingRefundAmountMinorUnits);
    }

    [Fact]
    public void Currency_mismatch_fails_policy_without_refund()
    {
        var result = evaluator.Evaluate(new ShippingRefundPolicyInput(
            true, true, 5000, "EUR", "PL", "REGULAR", 1499, false));

        Assert.Equal("Failed", result.Result);
        Assert.Equal("CURRENCY_MISMATCH", result.ReasonCode);
        Assert.Equal(0, result.ShippingRefundAmountMinorUnits);
    }

    private ShippingRefundPolicyDecision Evaluate(
        string country, string campaign, int subtotal, bool enabled = true) =>
        evaluator.Evaluate(new ShippingRefundPolicyInput(
            enabled, true, subtotal, "PLN", country, campaign, 1499, false));

    private static BusinessRuleEvaluation Child(ShippingRefundPolicyDecision result, string id) =>
        result.RuleEvaluations.Single(x => x.RuleId == id);
}
