namespace ReturnFlow.Application;

public static class ReturnFinancialProjection
{
    public static ReturnFinancialSnapshot FromDecisions(
        IReadOnlyList<ItemReturnDecision> decisions,
        string currencyCode,
        int shippingChargeMinorUnits,
        ShippingRefundPolicyDecision? shippingPolicy = null)
    {
        var productLines = decisions.Where(x => x.LineType == "Product").Select(x =>
            new ReturnFinancialLineSnapshot(
                x.OrderItemId,
                Math.Max(0, x.RequestedQuantity ?? 0),
                x.EligibleQuantity,
                x.AcceptedQuantity,
                x.ExcludedQuantity,
                x.OriginalPaidUnitPriceMinorUnits,
                x.EligibleProductAmountMinorUnits,
                x.CommittedProductAmountMinorUnits)).ToArray();
        var shippingRefund = shippingPolicy?.ShippingRefundAmountMinorUnits ?? 0;
        var authoritativeShippingCharge = shippingPolicy?.OriginalShippingChargeMinorUnits
            ?? shippingChargeMinorUnits;
        return new ReturnFinancialSnapshot(
            currencyCode,
            productLines,
            checked(productLines.Sum(x => x.EligibleProductAmountMinorUnits)),
            checked(productLines.Sum(x => x.RefundableLineAmountMinorUnits)),
            authoritativeShippingCharge,
            shippingRefund,
            checked(productLines.Sum(x => x.RefundableLineAmountMinorUnits) + shippingRefund),
            shippingPolicy?.PolicyId,
            shippingPolicy?.MatchedRuleId,
            shippingPolicy?.ReasonCode);
    }
}
