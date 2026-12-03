namespace ReturnFlow.Domain;

public enum OrderLineType { Product, ShippingCharge }

public sealed class OrderItem
{
    private OrderItem()
    {
    }

    public OrderItem(
        string id,
        string orderId,
        string demoSessionId,
        string productCode,
        string productName,
        int purchasedQuantity,
        OrderLineType lineType = OrderLineType.Product,
        int originalChargeMinorUnits = 0,
        int originalPaidUnitPriceMinorUnits = 0,
        string currencyCode = "PLN")
    {
        if (purchasedQuantity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(purchasedQuantity),
                "Purchased quantity must be positive.");
        }
        if (originalChargeMinorUnits < 0
            || (lineType == OrderLineType.Product && originalChargeMinorUnits != 0)
            || (lineType == OrderLineType.ShippingCharge && purchasedQuantity != 1)
            || originalPaidUnitPriceMinorUnits < 0
            || (lineType == OrderLineType.ShippingCharge && originalPaidUnitPriceMinorUnits != 0))
        {
            throw new ArgumentException("Order line type, quantity, and charge must be consistent.");
        }

        Id = DomainText.Required(id, nameof(id));
        OrderId = DomainText.Required(orderId, nameof(orderId));
        DemoSessionId = DomainText.Required(demoSessionId, nameof(demoSessionId));
        ProductCode = DomainText.Required(productCode, nameof(productCode));
        ProductName = DomainText.Required(productName, nameof(productName));
        PurchasedQuantity = purchasedQuantity;
        LineType = lineType;
        OriginalChargeMinorUnits = originalChargeMinorUnits;
        OriginalPaidUnitPriceMinorUnits = originalPaidUnitPriceMinorUnits;
        CurrencyCode = MoneyAmount.ValidateCurrency(currencyCode);
    }

    public string Id { get; private set; } = string.Empty;

    public string OrderId { get; private set; } = string.Empty;

    public string DemoSessionId { get; private set; } = string.Empty;

    public string ProductCode { get; private set; } = string.Empty;

    public string ProductName { get; private set; } = string.Empty;

    public int PurchasedQuantity { get; private set; }
    public OrderLineType LineType { get; private set; }
    public int OriginalChargeMinorUnits { get; private set; }
    public int OriginalPaidUnitPriceMinorUnits { get; private set; }
    public string CurrencyCode { get; private set; } = string.Empty;
}
