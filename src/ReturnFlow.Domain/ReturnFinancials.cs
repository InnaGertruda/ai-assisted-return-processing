namespace ReturnFlow.Domain;

public readonly record struct MoneyAmount
{
    public MoneyAmount(int minorUnits, string currencyCode)
    {
        if (minorUnits < 0) throw new ArgumentOutOfRangeException(nameof(minorUnits));
        CurrencyCode = ValidateCurrency(currencyCode);
        MinorUnits = minorUnits;
    }

    public int MinorUnits { get; }
    public string CurrencyCode { get; }

    public MoneyAmount Add(MoneyAmount other)
    {
        EnsureSameCurrency(other);
        return new MoneyAmount(checked(MinorUnits + other.MinorUnits), CurrencyCode);
    }

    public MoneyAmount Multiply(AcceptedReturnQuantity quantity) =>
        new(checked(MinorUnits * quantity.Value), CurrencyCode);

    public void EnsureSameCurrency(MoneyAmount other)
    {
        if (!string.Equals(CurrencyCode, other.CurrencyCode, StringComparison.Ordinal))
            throw new InvalidOperationException("Money currencies must match.");
    }

    public static string ValidateCurrency(string currencyCode)
    {
        if (currencyCode is null || currencyCode.Length != 3
            || currencyCode.Any(c => c is < 'A' or > 'Z'))
            throw new ArgumentException("Currency code must contain three uppercase letters.", nameof(currencyCode));
        return currencyCode;
    }
}

public readonly record struct AcceptedReturnQuantity
{
    public AcceptedReturnQuantity(int value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        Value = value;
    }
    public int Value { get; }
}

public readonly record struct ReturnItemUnitPrice
{
    public ReturnItemUnitPrice(MoneyAmount amount) => Amount = amount;
    public MoneyAmount Amount { get; }
}

public readonly record struct ReturnItemSubtotal
{
    public ReturnItemSubtotal(MoneyAmount amount) => Amount = amount;
    public MoneyAmount Amount { get; }
}

public readonly record struct EligiblePhysicalProductsSubtotal
{
    public EligiblePhysicalProductsSubtotal(MoneyAmount amount) => Amount = amount;
    public MoneyAmount Amount { get; }
}

public readonly record struct ShippingRefundAdjustment
{
    public ShippingRefundAdjustment(MoneyAmount amount) => Amount = amount;
    public MoneyAmount Amount { get; }
}

public readonly record struct TotalSimulatedRefund
{
    public TotalSimulatedRefund(MoneyAmount amount) => Amount = amount;
    public MoneyAmount Amount { get; }
}

public sealed record ReturnFinancialLine(
    string OrderItemId,
    ReturnItemUnitPrice UnitPrice,
    AcceptedReturnQuantity AcceptedQuantity,
    ReturnItemSubtotal Subtotal);

public sealed record ReturnFinancialCalculation(
    string CurrencyCode,
    IReadOnlyList<ReturnFinancialLine> Lines,
    EligiblePhysicalProductsSubtotal ProductsSubtotal,
    ShippingRefundAdjustment ShippingAdjustment,
    TotalSimulatedRefund Total);

public static class ReturnFinancialCalculator
{
    public static ReturnFinancialCalculation Calculate(
        string currencyCode,
        IEnumerable<(string OrderItemId, int AcceptedQuantity, int UnitPriceMinorUnits)> lines)
    {
        var currency = MoneyAmount.ValidateCurrency(currencyCode);
        var calculated = lines.Select(line =>
        {
            var quantity = new AcceptedReturnQuantity(line.AcceptedQuantity);
            var unitPrice = new ReturnItemUnitPrice(new MoneyAmount(line.UnitPriceMinorUnits, currency));
            return new ReturnFinancialLine(
                DomainText.Required(line.OrderItemId, nameof(line.OrderItemId)),
                unitPrice,
                quantity,
                new ReturnItemSubtotal(unitPrice.Amount.Multiply(quantity)));
        }).ToArray();
        var productAmount = calculated.Aggregate(
            new MoneyAmount(0, currency),
            (total, line) => total.Add(line.Subtotal.Amount));
        var shipping = new ShippingRefundAdjustment(new MoneyAmount(0, currency));
        return new ReturnFinancialCalculation(
            currency,
            calculated,
            new EligiblePhysicalProductsSubtotal(productAmount),
            shipping,
            new TotalSimulatedRefund(productAmount.Add(shipping.Amount)));
    }
}
