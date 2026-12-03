namespace ReturnFlow.Application;

internal sealed class ReturnEligibilityStage(ShippingRefundPolicyEvaluator? shippingRefundEvaluator = null)
    : IFlowStage<VerifiedReturnIntent, ReturnEligibilityDecision>
{
    private readonly ShippingRefundPolicyEvaluator shippingRefundEvaluator = shippingRefundEvaluator
        ?? new ShippingRefundPolicyEvaluator(BusinessRuleRegistry.LoadDefault());

    public Task<StageResult<ReturnEligibilityDecision>> ExecuteAsync(
        VerifiedReturnIntent input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var proposal = input.VerifiedProposal;
        var context = input.InterpretedIntent.OrderContext.Context;
        const bool physicalShippingExclusionEnabled = true;
        var itemDecisions = BuildItemDecisions(input.Scope, proposal, context, physicalShippingExclusionEnabled);
        var shippingRefund = EvaluateShippingRefund(input, itemDecisions);
        var baseVerification = ValidateBusiness(input.Scope, proposal, context, itemDecisions, physicalShippingExclusionEnabled);
        var stage = baseVerification.Stage with
        {
            RuleReferences = baseVerification.Stage.RuleReferences
                .Concat(shippingRefund.RuleEvaluations.Select(x => x.RuleId))
                .Distinct(StringComparer.Ordinal).ToArray(),
            RuleEvaluations = baseVerification.Stage.RuleEvaluations
                .Concat(shippingRefund.RuleEvaluations).ToArray(),
            SafeEvidence = baseVerification.Stage.SafeEvidence.Concat(
            [
                new SafeEvidence("eligibleProductsSubtotalMinor",
                    shippingRefund.EligibleProductsSubtotalMinorUnits.ToString()),
                new SafeEvidence("shippingRefundAmountMinor",
                    shippingRefund.ShippingRefundAmountMinorUnits.ToString()),
                new SafeEvidence("totalSimulatedRefundMinor",
                    shippingRefund.TotalSimulatedRefundMinorUnits.ToString()),
            ]).ToArray(),
        };
        var verification = baseVerification with { Stage = stage };
        var commitProposal = BuildCommitProposal(input.Scope, proposal, itemDecisions);
        var decision = new ReturnEligibilityDecision(input, itemDecisions, commitProposal, shippingRefund);

        return Task.FromResult(verification.Outcome is null
            ? StageResult<ReturnEligibilityDecision>.Continue(decision, verification.Stage)
            : StageResult<ReturnEligibilityDecision>.Stop(
                verification.Stage,
                verification.Outcome,
                decision));
    }

    private ShippingRefundPolicyDecision EvaluateShippingRefund(
        VerifiedReturnIntent input,
        IReadOnlyList<ItemReturnDecision> itemDecisions)
    {
        var context = input.InterpretedIntent.OrderContext.Context;
        var shippingItem = context.Items.SingleOrDefault(x => x.LineType == "ShippingCharge");
        var explicitlyIncluded = input.VerifiedProposal.Items.Any(item =>
            item.CandidateOrderItemId is not null && item.CandidateOrderItemId == shippingItem?.Id);
        var shippingInScope = input.Scope.Kind == VerifiedRequestScopeKind.WholeOrder || explicitlyIncluded;
        var productSubtotal = checked(itemDecisions
            .Where(x => x.LineType == "Product")
            .Sum(x => x.EligibleProductAmountMinorUnits));
        return shippingRefundEvaluator.Evaluate(new ShippingRefundPolicyInput(
            context.Policy?.ShippingRefundPolicyEnabled ?? true,
            shippingInScope,
            productSubtotal,
            context.CurrencyCode,
            context.DestinationCountryCode,
            context.PurchaseCampaignCode,
            shippingItem?.OriginalChargeMinorUnits ?? 0,
            context.ShippingAlreadyRefunded,
            context.Policy?.ShippingRefundBlackFridayEnabled ?? true));
    }

    private static ReturnIntentProposalV1 BuildCommitProposal(
        VerifiedRequestScope scope,
        ReturnIntentProposalV1 proposal,
        IReadOnlyList<ItemReturnDecision> itemDecisions)
    {
        var eligible = itemDecisions
            .Where(x => x.EligibleQuantity > 0)
            .ToArray();
        var items = scope.Kind == VerifiedRequestScopeKind.WholeOrder
            ? eligible.Select(decision => new ProposedReturnItemV1
            {
                CandidateOrderItemId = decision.OrderItemId,
                ProductMention = scope.EvidenceQuote ?? "whole order",
                RequestedQuantity = decision.EligibleQuantity,
                Reason = ReturnReason.Unspecified,
                EvidenceQuotes = scope.EvidenceQuote is null ? [] : [scope.EvidenceQuote],
            }).ToArray()
            : proposal.Items
                .Join(eligible,
                    item => item.CandidateOrderItemId,
                    decision => decision.OrderItemId,
                    (item, decision) => new ProposedReturnItemV1
                    {
                        CandidateOrderItemId = item.CandidateOrderItemId,
                        ProductMention = item.ProductMention,
                        RequestedQuantity = decision.EligibleQuantity,
                        Reason = item.Reason,
                        EvidenceQuotes = item.EvidenceQuotes,
                    })
                .ToArray();

        return new ReturnIntentProposalV1
        {
            SchemaVersion = proposal.SchemaVersion,
            Intent = proposal.Intent,
            Items = items,
            Ambiguities = proposal.Ambiguities,
            AmbiguityIssues = proposal.AmbiguityIssues,
            RequiresClarification = proposal.RequiresClarification,
        };
    }

    private static ReturnInterpretationPipelineStageVerification ValidateBusiness(
        VerifiedRequestScope scope,
        ReturnIntentProposalV1 proposal,
        ReturnInterpretationContext context,
        IReadOnlyList<ItemReturnDecision> itemDecisions,
        bool physicalShippingExclusionEnabled)
    {
        if (proposal.Intent != ReturnIntent.CreateReturn)
        {
            return new ReturnInterpretationPipelineStageVerification(
                Failed("BusinessValidation", "INTENT_NOT_SUPPORTED_IN_V1", "BR-RET-010") with
                {
                    RuleEvaluations =
                    [
                        Evaluated("BR-RET-010", "Failed", "BusinessValidation",
                            "The proposed intent is not an operation this application permits.",
                            new SafeEvidence("proposedIntent", proposal.Intent.ToString())),
                        NotEvaluated("BR-RET-004", "BusinessValidation",
                            "Return capacity does not apply to an unsupported operation."),
                        NotEvaluated("BR-RET-007", "BusinessValidation",
                            "Additional-return permission does not apply to an unsupported operation."),
                    ],
                },
                "CannotProceed");
        }

        if (context.Items.Any(item => item.LineType == "Product"
                && !string.Equals(item.CurrencyCode, context.CurrencyCode, StringComparison.Ordinal)))
        {
            return new ReturnInterpretationPipelineStageVerification(
                Failed("BusinessValidation", "FINANCIAL_CURRENCY_MISMATCH", "BR-RET-002") with
                {
                    RuleEvaluations =
                    [
                        Evaluated("BR-RET-002", "Failed", "BusinessValidation",
                            "Purchase-price currency must match the selected order currency."),
                        NotEvaluated("BR-RET-004", "BusinessValidation",
                            "Capacity was not evaluated because trusted financial currencies disagree."),
                    ],
                },
                "CannotProceed");
        }

        if (scope.Kind == VerifiedRequestScopeKind.WholeOrder)
        {
            var eligibleDecisions = itemDecisions.Where(x => x.EligibleQuantity > 0).ToArray();
            var wholeOrderShippingEvaluations = itemDecisions
                .Where(x => x.LineType == "ShippingCharge")
                .SelectMany(x => x.RuleEvaluations)
                .ToArray();

            if (eligibleDecisions.Length == 0)
            {
                var reasonCodes = physicalShippingExclusionEnabled && wholeOrderShippingEvaluations.Length > 0
                    ? new[] { "NO_ELIGIBLE_PHYSICAL_ITEM", "SHIPMENT_CHARGE_NOT_RETURNABLE" }
                    : new[] { "NO_ELIGIBLE_PHYSICAL_ITEM" };
                return new ReturnInterpretationPipelineStageVerification(Failed("BusinessValidation",
                    "NO_ELIGIBLE_PHYSICAL_ITEM", "BR-RET-004", "BR-RET-012") with
                {
                    ReasonCodes = reasonCodes,
                    RuleEvaluations =
                    [
                        Evaluated("BR-RET-010", "Passed", "BusinessValidation",
                            "The proposal requests the supported CreateReturn operation."),
                        Evaluated("BR-RET-004", "Failed", "BusinessValidation",
                            "No requested line has remaining return capacity.",
                            itemDecisions.Select(decision =>
                            {
                                var item = context.Items.Single(x => x.Id == decision.OrderItemId);
                                return new SafeEvidence("capacityLine",
                                    $"{decision.OrderItemId}: available={item.AvailableQuantity}; requested={decision.RequestedQuantity}");
                            }).ToArray()),
                        NotEvaluated("BR-RET-007", "BusinessValidation",
                            "An additional return is not permitted because no eligible product quantity remains."),
                        .. wholeOrderShippingEvaluations,
                    ],
                }, "CannotProceed");
            }

            return new ReturnInterpretationPipelineStageVerification(
                Passed("BusinessValidation", "PREFLIGHT_ELIGIBLE", "BR-RET-003", "BR-RET-004") with
                {
                    RuleEvaluations =
                    [
                        Evaluated("BR-RET-010", "Passed", "BusinessValidation",
                            "The proposal requests the supported CreateReturn operation."),
                        Evaluated("BR-RET-004", "Passed", "BusinessValidation",
                            "Whole-order evaluation includes all order lines and identified eligible quantities.",
                            itemDecisions.Select(decision =>
                            {
                                var item = context.Items.Single(x => x.Id == decision.OrderItemId);
                                return new SafeEvidence("capacityLine",
                                    $"{decision.OrderItemId}: available={item.AvailableQuantity}; requested={decision.RequestedQuantity}; eligible={decision.EligibleQuantity}");
                            }).ToArray()),
                        Evaluated("BR-RET-007", "Passed", "BusinessValidation",
                            "This independent submission may create another Return Case while capacity remains."),
                        .. wholeOrderShippingEvaluations,
                    ],
                },
                null);
        }

        var shippingLines = proposal.Items.Where(x =>
            context.Items.Single(item => item.Id == x.CandidateOrderItemId).LineType == "ShippingCharge").ToArray();
        var productLines = proposal.Items.Except(shippingLines).ToArray();
        var shippingEvaluations = itemDecisions
            .Where(x => x.LineType == "ShippingCharge")
            .SelectMany(x => x.RuleEvaluations)
            .ToArray();
        if (physicalShippingExclusionEnabled && productLines.Length == 0)
        {
            return new ReturnInterpretationPipelineStageVerification(Failed("BusinessValidation",
                "NO_ELIGIBLE_PHYSICAL_ITEM", "BR-RET-012") with
            {
                ReasonCodes = ["NO_ELIGIBLE_PHYSICAL_ITEM", "SHIPMENT_CHARGE_NOT_RETURNABLE"],
                RuleEvaluations = shippingEvaluations,
            }, "CannotProceed");
        }

        var linesToCapacityCheck = physicalShippingExclusionEnabled ? productLines : proposal.Items;
        foreach (var proposed in linesToCapacityCheck)
        {
            var item = context.Items.Single(x => x.Id == proposed.CandidateOrderItemId);
            if (proposed.RequestedQuantity > item.AvailableQuantity)
            {
                return new ReturnInterpretationPipelineStageVerification(
                    Failed("BusinessValidation", "QUANTITY_EXCEEDS_AVAILABLE", "BR-RET-004") with
                    {
                        RuleEvaluations =
                        [
                            Evaluated("BR-RET-010", "Passed", "BusinessValidation",
                                "The proposal requests the supported CreateReturn operation."),
                            Evaluated("BR-RET-004", "Failed", "BusinessValidation",
                                "Requested return quantity exceeds the currently available quantity.",
                                new SafeEvidence("orderItemId", item.Id),
                                new SafeEvidence("requestedQuantity", proposed.RequestedQuantity!.Value.ToString()),
                                new SafeEvidence("availableQuantity", item.AvailableQuantity.ToString())),
                            NotEvaluated("BR-RET-007", "BusinessValidation",
                                "An additional return is not permitted because capacity is unavailable."),
                        ],
                    },
                    "CannotProceed");
            }
        }

        return new ReturnInterpretationPipelineStageVerification(
            Passed("BusinessValidation", "PREFLIGHT_ELIGIBLE", "BR-RET-003", "BR-RET-004") with
            {
                RuleEvaluations =
                [
                    Evaluated("BR-RET-010", "Passed", "BusinessValidation",
                        "The proposal requests the supported CreateReturn operation."),
                    Evaluated("BR-RET-004", "Passed", "BusinessValidation",
                        "Every requested line fits within its current available quantity.",
                        productLines.Select(proposed =>
                        {
                            var item = context.Items.Single(x => x.Id == proposed.CandidateOrderItemId);
                            return new SafeEvidence("capacityLine",
                                $"{item.Id}: requested={proposed.RequestedQuantity}; available={item.AvailableQuantity}");
                        }).ToArray()),
                    Evaluated("BR-RET-007", "Passed", "BusinessValidation",
                        "This independent submission may create another Return Case while capacity remains."),
                    .. shippingEvaluations,
                ],
            },
            null);
    }

    private static IReadOnlyList<ItemReturnDecision> BuildItemDecisions(
        VerifiedRequestScope scope,
        ReturnIntentProposalV1 proposal,
        ReturnInterpretationContext context,
        bool physicalShippingExclusionEnabled)
    {
        if (scope.Kind == VerifiedRequestScopeKind.WholeOrder)
        {
            return context.Items.Select(item =>
            {
                var shipping = item.LineType == "ShippingCharge";
                var requested = shipping ? 1 : item.AvailableQuantity;
                var eligible = (shipping ? !physicalShippingExclusionEnabled : true) && requested > 0;
                var status = shipping
                    ? physicalShippingExclusionEnabled
                        ? "ExcludedNonReturnable"
                        : eligible
                            ? "Eligible"
                            : "RejectedInsufficientCapacity"
                    : eligible
                        ? "Eligible"
                        : "RejectedInsufficientCapacity";
                var reason = shipping
                    ? physicalShippingExclusionEnabled
                        ? "SHIPMENT_CHARGE_NOT_RETURNABLE"
                        : eligible
                            ? "SHIPPING_CAPACITY_AVAILABLE"
                            : "NO_REMAINING_SHIPPING_RETURN_CAPACITY"
                    : eligible
                        ? "PRODUCT_CAPACITY_AVAILABLE"
                        : "NO_REMAINING_PHYSICAL_RETURN_CAPACITY";
                var ruleEvaluations = shipping
                    ? physicalShippingExclusionEnabled
                        ? new[]
                        {
                            Evaluated("BR-RET-012", "Failed", "BusinessValidation",
                                "Delivery charge excluded from physical item return.",
                                new SafeEvidence("orderItemId", item.Id)),
                        }
                        : new[]
                        {
                            Evaluated("BR-RET-012", "Disabled", "BusinessValidation",
                                "The physical shipping-line exclusion invariant is disabled.",
                                new SafeEvidence("orderItemId", item.Id)),
                            Evaluated("BR-RET-004", eligible ? "Passed" : "Failed", "BusinessValidation",
                                eligible
                                    ? "Whole-order request includes this delivery-charge line with remaining capacity."
                                    : "Whole-order request includes this delivery-charge line, but no capacity remains.",
                                new SafeEvidence("orderItemId", item.Id)),
                        }
                    : new[]
                    {
                        Evaluated("BR-RET-004", eligible ? "Passed" : "Failed",
                            "BusinessValidation",
                            eligible
                                ? "Whole-order request includes this physical product line with remaining capacity."
                                : "Whole-order request includes this line, but no physical return capacity remains.",
                            new SafeEvidence("orderItemId", item.Id)),
                    };

                return new ItemReturnDecision(item.Id, item.LineType, requested,
                    eligible ? requested : 0,
                    status,
                    reason,
                    ruleEvaluations,
                    [new SafeEvidence("orderItemId", item.Id)],
                    ExcludedQuantity: Math.Max(0, requested - (eligible ? requested : 0)),
                    OriginalPaidUnitPriceMinorUnits: item.OriginalPaidUnitPriceMinorUnits,
                    CurrencyCode: item.CurrencyCode,
                    EligibleProductAmountMinorUnits: item.LineType == "Product" && eligible
                        ? checked(requested * item.OriginalPaidUnitPriceMinorUnits) : 0);
            }).ToArray();
        }

        var requested = proposal.Items.GroupBy(x => x.CandidateOrderItemId);
        return requested.Where(group => group.Key is not null).Select(group =>
        {
            var item = context.Items.Single(x => x.Id == group.Key);
            var quantity = group.All(x => x.RequestedQuantity.HasValue)
                ? group.Sum(x => x.RequestedQuantity!.Value) : (int?)null;
            var shipping = item.LineType == "ShippingCharge";
            var available = item.AvailableQuantity;
            var eligible = (shipping ? !physicalShippingExclusionEnabled : true)
                && quantity is > 0
                && quantity <= available;
            var status = shipping && physicalShippingExclusionEnabled ? "ExcludedNonReturnable" : eligible
                ? "Eligible" : "RejectedInsufficientCapacity";
            var reason = shipping
                ? physicalShippingExclusionEnabled
                    ? "SHIPPING_CHARGE_NOT_RETURNABLE"
                    : eligible
                        ? "SHIPPING_CAPACITY_AVAILABLE"
                        : "QUANTITY_EXCEEDS_AVAILABLE"
                : eligible
                    ? "PRODUCT_CAPACITY_AVAILABLE"
                    : "QUANTITY_EXCEEDS_AVAILABLE";
            var ruleEvaluations = shipping
                ? physicalShippingExclusionEnabled
                    ? new[]
                    {
                        Evaluated("BR-RET-012", "Failed", "BusinessValidation",
                            "Delivery charge excluded from physical item return.",
                            new SafeEvidence("orderItemId", item.Id)),
                    }
                    : new[]
                    {
                        Evaluated("BR-RET-012", "Disabled", "BusinessValidation",
                            "The physical shipping-line exclusion invariant is disabled.",
                            new SafeEvidence("orderItemId", item.Id)),
                        Evaluated("BR-RET-004", eligible ? "Passed" : "Failed", "BusinessValidation",
                            eligible
                                ? "Requested quantity fits current capacity."
                                : "Requested quantity deterministically exceeds current capacity.",
                            new SafeEvidence("orderItemId", item.Id)),
                    }
                : new[]
                {
                    Evaluated("BR-RET-004", eligible ? "Passed" : "Failed",
                        "BusinessValidation",
                        eligible ? "Requested quantity fits current capacity."
                            : "Requested quantity deterministically exceeds current capacity.",
                        new SafeEvidence("orderItemId", item.Id)),
                };
            return new ItemReturnDecision(item.Id, item.LineType, quantity,
                eligible ? quantity!.Value : 0, status, reason,
                ruleEvaluations,
                [new SafeEvidence("orderItemId", item.Id)],
                ExcludedQuantity: Math.Max(0, (quantity ?? 0) - (eligible ? quantity!.Value : 0)),
                OriginalPaidUnitPriceMinorUnits: item.OriginalPaidUnitPriceMinorUnits,
                CurrencyCode: item.CurrencyCode,
                EligibleProductAmountMinorUnits: item.LineType == "Product" && eligible
                    ? checked(quantity!.Value * item.OriginalPaidUnitPriceMinorUnits) : 0);
        }).ToArray();
    }

    private static BusinessRuleEvaluation Evaluated(
        string ruleId,
        string status,
        string stage,
        string explanation,
        params SafeEvidence[] safeFacts) =>
        new(
            ruleId,
            status,
            stage,
            explanation,
            safeFacts,
            $"{ruleId.Replace('-', '_')}_{status.ToUpperInvariant()}",
            RuleEffect(ruleId, status));

    private static string RuleEffect(string ruleId, string status)
    {
        if (status is "Passed" or "NotApplicable" or "NotEvaluated" or "Disabled")
        {
            return "Inform";
        }

        return ruleId switch
        {
            "BR-RET-008" => "Clarify",
            "BR-RET-002" => "ManualReview",
            "BR-RET-012" => "ExcludeLine",
            _ => "Block",
        };
    }

    private static BusinessRuleEvaluation NotEvaluated(
        string ruleId,
        string stage,
        string explanation) =>
        Evaluated(ruleId, "NotEvaluated", stage, explanation);

    private static AiStageResult Passed(
        string stage,
        string reasonCode,
        string firstRuleReference,
        string secondRuleReference) =>
        new(
            stage,
            "Passed",
            [reasonCode],
            [firstRuleReference, secondRuleReference],
            []);

    private static AiStageResult Failed(
        string stage,
        string reasonCode,
        params string[] ruleReferences) =>
        new(
            stage,
            "Failed",
            [reasonCode],
            ruleReferences,
            []);
}

internal sealed record ReturnInterpretationPipelineStageVerification(
    AiStageResult Stage,
    string? Outcome);
