namespace ReturnFlow.Application;

public sealed record DemoScenarioSummary(
    string Id,
    string Name,
    string Description,
    string FixtureVersion,
    string Message,
    string ExpectedOutcome,
    string ExpectedExplanation,
    DemoScenarioOrderPreview Order);

public sealed record DemoScenarioOrderPreview(
    string DisplayNumber,
    int ShipmentChargeMinorUnits,
    string CurrencyCode,
    IReadOnlyList<DemoScenarioOrderItemPreview> Items,
    string DestinationCountryCode = "PL",
    string? PurchaseCampaignCode = null,
    int ProductsSubtotalMinorUnits = 0);

public sealed record DemoScenarioOrderItemPreview(
    string ProductCode,
    string ProductName,
    int PurchasedQuantity,
    int ActiveAllocatedQuantity,
    int CompletedConsumedQuantity,
    int AvailableQuantity,
    string LineType = "Product",
    int OriginalPaidUnitPriceMinorUnits = 0,
    string CurrencyCode = "PLN",
    int ProductAmountMinorUnits = 0);

public sealed record DemoSessionSnapshot(
    string SessionId,
    string ScenarioId,
    DateTimeOffset ExpiresAt,
    DemoOrderSummary Order);

public sealed record DemoOrderWorkspaceSnapshot(
    string SessionId,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<DemoOrderWorkspaceSummary> Orders);

public sealed record DemoOrderWorkspaceSummary(
    DemoOrderSummary Order,
    string EvaluationScenarioId,
    IReadOnlyList<DemoMessageExample> MessageExamples);

public sealed record DemoMessageExample(
    string Label,
    string Message,
    string Source = AiContractVersions.RecordedMode);

public sealed record DemoPolicySnapshot(
    string SessionId,
    bool BrRet011Enabled,
    bool DeliveryChargeReturnsAllowed,
    bool ShippingRefundPolicyEnabled,
    bool ShippingRefundBlackFridayEnabled,
    bool ShippingRefundBlackFridayEffectiveEnabled,
    bool UpdateBlockedByInFlightExecution,
    IReadOnlyList<BusinessRuleConfigurationSnapshot>? RuleConfiguration = null);

public sealed record DemoOrderSummary(
    string Id,
    string DisplayNumber,
    int ShipmentChargeMinorUnits,
    string CurrencyCode,
    IReadOnlyList<DemoOrderItemSummary> Items,
    string DestinationCountryCode = "PL",
    string? PurchaseCampaignCode = null,
    int ProductsSubtotalMinorUnits = 0);

public sealed record DemoOrderItemSummary(
    string Id,
    string ProductCode,
    string ProductName,
    int PurchasedQuantity,
    int ActiveAllocatedQuantity,
    int CompletedConsumedQuantity,
    int AvailableQuantity,
    IReadOnlyList<string> RelatedReturnCaseIds,
    string LineType = "Product",
    int OriginalChargeMinorUnits = 0,
    string ReturnEligibility = "Returnable",
    int OriginalPaidUnitPriceMinorUnits = 0,
    string CurrencyCode = "PLN",
    int ProductAmountMinorUnits = 0);

public sealed record DemoReturnCaseSummary(
    string Id,
    string OrderId,
    string Origin,
    DateTimeOffset CreatedAt,
    IReadOnlyList<DemoReturnItemSummary> Items,
    string CurrencyCode = "PLN",
    int ProductsSubtotalMinorUnits = 0,
    int ShippingRefundAmountMinorUnits = 0,
    int TotalSimulatedRefundMinorUnits = 0,
    string? ShippingRefundPolicyId = null,
    string? ShippingRefundPolicyVersion = null,
    string? ShippingRefundMatchedRuleId = null,
    string? ShippingRefundReasonCode = null);

public sealed record DemoReturnItemSummary(
    string Id,
    string OrderItemId,
    int Quantity,
    string State,
    int OriginalPaidUnitPriceMinorUnits = 0,
    string CurrencyCode = "PLN",
    int ProductAmountMinorUnits = 0);
