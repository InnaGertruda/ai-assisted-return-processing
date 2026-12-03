namespace ReturnFlow.Domain;

public sealed class ReturnCase
{
    private ReturnCase()
    {
    }

    public ReturnCase(
        string id,
        string orderId,
        string demoSessionId,
        string returnSubmissionId,
        ReturnCaseOrigin origin,
        DateTimeOffset createdAt,
        string currencyCode = "PLN",
        int eligibleProductsSubtotalMinorUnits = 0,
        int shippingRefundAdjustmentMinorUnits = 0,
        int totalSimulatedRefundMinorUnits = 0,
        string? shippingRefundPolicyId = null,
        string? shippingRefundPolicyVersion = null,
        string? shippingRefundMatchedRuleId = null,
        string? shippingRefundReasonCode = null)
    {
        Id = DomainText.Required(id, nameof(id));
        OrderId = DomainText.Required(orderId, nameof(orderId));
        DemoSessionId = DomainText.Required(demoSessionId, nameof(demoSessionId));
        ReturnSubmissionId = DomainText.Required(returnSubmissionId, nameof(returnSubmissionId));
        Origin = origin;
        CreatedAt = createdAt;
        if (eligibleProductsSubtotalMinorUnits < 0 || shippingRefundAdjustmentMinorUnits < 0
            || totalSimulatedRefundMinorUnits < 0)
            throw new ArgumentOutOfRangeException(nameof(eligibleProductsSubtotalMinorUnits));
        if (totalSimulatedRefundMinorUnits != checked(
                eligibleProductsSubtotalMinorUnits + shippingRefundAdjustmentMinorUnits))
            throw new ArgumentException("Total simulated refund must equal products plus shipping adjustment.");
        CurrencyCode = MoneyAmount.ValidateCurrency(currencyCode);
        EligibleProductsSubtotalMinorUnits = eligibleProductsSubtotalMinorUnits;
        ShippingRefundAdjustmentMinorUnits = shippingRefundAdjustmentMinorUnits;
        TotalSimulatedRefundMinorUnits = totalSimulatedRefundMinorUnits;
        if (shippingRefundAdjustmentMinorUnits > 0
            && (string.IsNullOrWhiteSpace(shippingRefundPolicyId)
                || string.IsNullOrWhiteSpace(shippingRefundPolicyVersion)
                || string.IsNullOrWhiteSpace(shippingRefundMatchedRuleId)
                || string.IsNullOrWhiteSpace(shippingRefundReasonCode)))
            throw new ArgumentException("A positive shipping refund requires policy decision evidence.");
        ShippingRefundPolicyId = shippingRefundPolicyId;
        ShippingRefundPolicyVersion = shippingRefundPolicyVersion;
        ShippingRefundMatchedRuleId = shippingRefundMatchedRuleId;
        ShippingRefundReasonCode = shippingRefundReasonCode;
    }

    public string Id { get; private set; } = string.Empty;

    public string OrderId { get; private set; } = string.Empty;

    public string DemoSessionId { get; private set; } = string.Empty;

    public string ReturnSubmissionId { get; private set; } = string.Empty;

    public ReturnCaseOrigin Origin { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public string CurrencyCode { get; private set; } = string.Empty;
    public int EligibleProductsSubtotalMinorUnits { get; private set; }
    public int ShippingRefundAdjustmentMinorUnits { get; private set; }
    public int TotalSimulatedRefundMinorUnits { get; private set; }
    public string? ShippingRefundPolicyId { get; private set; }
    public string? ShippingRefundPolicyVersion { get; private set; }
    public string? ShippingRefundMatchedRuleId { get; private set; }
    public string? ShippingRefundReasonCode { get; private set; }
}

public enum ReturnCaseOrigin
{
    SeedFixture = 0,
    VerifiedSubmission = 1,
}
