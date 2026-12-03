namespace ReturnFlow.Application;

internal sealed class OrderResultProjector
{
    public IReadOnlyList<OrderItemReturnOutcome> BuildOrderOutcome(
        ReturnInterpretationContext context,
        IReadOnlyList<ItemReturnDecision> decisions) =>
        context.Items.Select(item =>
        {
            var decision = decisions.FirstOrDefault(x => x.OrderItemId == item.Id);
            return new OrderItemReturnOutcome(item.Id, item.ProductName, item.LineType,
                item.PurchasedQuantity, item.CompletedConsumedQuantity,
                item.ActiveAllocatedQuantity, 0,
                item.AvailableQuantity,
                item.ReturnEligibility, decision?.Status ?? "NotRequested",
                item.OriginalPaidUnitPriceMinorUnits,
                item.CurrencyCode,
                checked(item.PurchasedQuantity * item.OriginalPaidUnitPriceMinorUnits));
        }).ToArray();
}
