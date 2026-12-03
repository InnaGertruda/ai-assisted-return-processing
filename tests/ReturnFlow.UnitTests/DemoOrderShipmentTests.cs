using ReturnFlow.Domain;
using Xunit;

namespace ReturnFlow.UnitTests;

public sealed class DemoOrderShipmentTests
{
    [Fact]
    public void Shipping_charge_is_a_typed_scoped_order_item()
    {
        var line = new OrderItem("shipping-1", "order-1", "session-1", "SHIPPING",
            "Original delivery charge", 1, OrderLineType.ShippingCharge, 1499);

        Assert.Equal("shipping-1", line.Id);
        Assert.Equal("order-1", line.OrderId);
        Assert.Equal(OrderLineType.ShippingCharge, line.LineType);
        Assert.Equal(1499, line.OriginalChargeMinorUnits);
        Assert.Throws<ArgumentException>(() => new OrderItem("bad", "order-1", "session-1",
            "SHIPPING", "Charge", 2, OrderLineType.ShippingCharge, 1499));
    }

    [Fact]
    public void Shipment_charge_must_be_non_negative()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DemoOrder("order", "session", "RF-1", "S01", -1, "PLN"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("pln")]
    [InlineData("PLNN")]
    public void Currency_code_must_be_three_uppercase_letters(string currencyCode)
    {
        Assert.Throws<ArgumentException>(() =>
            new DemoOrder("order", "session", "RF-1", "S01", 100, currencyCode));
    }
}
