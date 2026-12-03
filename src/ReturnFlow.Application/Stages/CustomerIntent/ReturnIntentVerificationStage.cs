using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ReturnFlow.Application;

internal sealed class ReturnIntentVerificationStage
    : IFlowStage<InterpretedReturnIntent, VerifiedReturnIntent>
{
    private const int MaximumItems = 8;
    private const int MaximumEvidenceQuotes = 8;

    private static readonly JsonSerializerOptions StrictJsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public Task<StageResult<VerifiedReturnIntent>> ExecuteAsync(
        InterpretedReturnIntent input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var originalMessage = input.OrderContext.Request.Request.Message;
        var interpreted = input.Interpreted;
        var context = input.OrderContext.Context;
        ReturnIntentProposalV1? proposal = null;
        try
        {
            proposal = JsonSerializer.Deserialize<ReturnIntentProposalV1>(
                interpreted.RawOutput!,
                StrictJsonOptions);
            ValidateSchema(proposal);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            var schemaFailure = Failed("SchemaVerification", "MODEL_OUTPUT_SCHEMA_INVALID", "BR-RET-010") with
            {
                RuleEvaluations = [EvaluatePositiveQuantity(proposal)],
            };
            return Task.FromResult(StageResult<VerifiedReturnIntent>.Stop(
                [schemaFailure],
                "TechnicalFailure"));
        }

        var schemaStage = Passed("SchemaVerification", "MODEL_OUTPUT_SCHEMA_VALID", "BR-RET-003", "BR-RET-010") with
        {
            RuleEvaluations = [EvaluatePositiveQuantity(proposal)],
        };

        var compatibility = interpreted.Mode == AiContractVersions.RecordedMode
            ? ResolveRecordedShipment(proposal!, context)
            : new ProposalResolution(proposal!, []);
        if (compatibility.Transformations.Any(x => x.Status == "Failed"))
        {
            var failedResolution = compatibility.Transformations.First(x => x.Status == "Failed");
            var compatibilityFailure = Failed(
                "GroundingVerification",
                "RECORDED_SHIPMENT_MATCH_AMBIGUOUS",
                "BR-RET-008") with
            {
                SafeEvidence = failedResolution.SafeEvidence,
                RuleEvaluations =
                [
                    NotEvaluated("BR-RET-002", "GroundingVerification",
                        "Item scope was not evaluated because the recorded shipment reference was not uniquely resolved."),
                    Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                        "The historical shipment reference requires clarification because deterministic matching was not unique.",
                        failedResolution.SafeEvidence.ToArray()),
                ],
            };
            var terminal = new VerifiedReturnIntent(
                input,
                proposal!,
                compatibility.Proposal,
                compatibility.Transformations,
                new VerifiedRequestScope(VerifiedRequestScopeKind.SelectedItems));
            return Task.FromResult(StageResult<VerifiedReturnIntent>.Stop(
                [schemaStage, compatibilityFailure],
                "ClarificationRequired",
                terminal));
        }

        var grounding = VerifyGrounding(
            originalMessage,
            compatibility.Proposal,
            context);
        if (grounding.Outcome is not null)
        {
            var terminal = new VerifiedReturnIntent(
                input,
                proposal!,
                compatibility.Proposal,
                compatibility.Transformations,
                grounding.Scope);
            return Task.FromResult(StageResult<VerifiedReturnIntent>.Stop(
                [schemaStage, grounding.Stage],
                grounding.Outcome,
                terminal));
        }

        return Task.FromResult(StageResult<VerifiedReturnIntent>.Continue(
            new VerifiedReturnIntent(
                input,
                proposal!,
                grounding.ResolvedProposal ?? compatibility.Proposal,
                compatibility.Transformations,
                grounding.Scope),
            [schemaStage, grounding.Stage]));
    }

    private static void ValidateSchema(ReturnIntentProposalV1? proposal)
    {
        if (proposal is null
            || (proposal.SchemaVersion != AiContractVersions.Schema
                && proposal.SchemaVersion != AiContractVersions.LegacySchema)
            || proposal.Items is null
            || proposal.Items.Count > MaximumItems
            || proposal.Ambiguities is null
            || proposal.Ambiguities.Count > MaximumItems
            || proposal.Ambiguities.Any(string.IsNullOrWhiteSpace)
            || proposal.AmbiguityIssues.Count > MaximumItems
            || proposal.AmbiguityIssues.Any(issue => string.IsNullOrWhiteSpace(issue.EvidenceQuote)))
        {
            throw new InvalidOperationException("Proposal contract is invalid.");
        }

        foreach (var item in proposal.Items)
        {
            if (item.EvidenceQuotes is null
                || item.EvidenceQuotes.Count > MaximumEvidenceQuotes
                || item.EvidenceQuotes.Any(string.IsNullOrWhiteSpace)
                || item.RequestedQuantity is <= 0)
            {
                throw new InvalidOperationException("Proposal item contract is invalid.");
            }
        }
    }

    private static ProposalResolution ResolveRecordedShipment(
        ReturnIntentProposalV1 proposal,
        ReturnInterpretationContext context)
    {
        var shipping = context.Items.Where(x => x.LineType == "ShippingCharge").ToArray();
        var transformations = new List<ProposalTransformation>();
        var items = proposal.Items.Select((item, index) =>
        {
            if (item.CandidateOrderItemId is not null || item.RequestedQuantity is not null
                || !IsShipmentChargeMention(item.ProductMention))
            {
                return item;
            }

            if (shipping.Length != 1)
            {
                transformations.Add(new ProposalTransformation(
                    "RecordedShipmentIdentityResolution", index, "Failed",
                    "RECORDED_SHIPMENT_UNIQUE_SCOPED_LINE",
                    "The historical null candidate cannot be resolved unless exactly one trusted shipping OrderItem exists.",
                    [
                        new SafeEvidence("originalCandidateIdentifier", "null"),
                        new SafeEvidence("matchingOrderItemCount", shipping.Length.ToString()),
                        new SafeEvidence("productMention", item.ProductMention ?? "null"),
                    ]));
                return item;
            }

            var resolved = shipping[0];
            transformations.Add(new ProposalTransformation(
                "RecordedShipmentIdentityResolution", index, "Resolved",
                "RECORDED_SHIPMENT_UNIQUE_SCOPED_LINE",
                "The literal shipment attempt was deterministically matched to the only trusted shipping OrderItem in the selected order.",
                [
                    new SafeEvidence("originalCandidateIdentifier", "null"),
                    new SafeEvidence("resolvedOrderItemId", resolved.Id),
                    new SafeEvidence("trustedLineType", resolved.LineType),
                    new SafeEvidence("matchingOrderItemCount", "1"),
                    new SafeEvidence("productMention", item.ProductMention ?? "null"),
                    new SafeEvidence("evidenceQuotes", string.Join(" | ", item.EvidenceQuotes)),
                ]));
            transformations.Add(new ProposalTransformation(
                "RecordedShipmentQuantityInference", index, "Resolved",
                "UNIQUE_SHIPPING_LINE_SINGLE_QUANTITY",
                "Quantity 1 was inferred from the uniquely resolved shipping line, whose trusted purchased quantity is exactly one.",
                [
                    new SafeEvidence("originalRequestedQuantity", "null"),
                    new SafeEvidence("resolvedRequestedQuantity", "1"),
                    new SafeEvidence("resolvedOrderItemId", resolved.Id),
                    new SafeEvidence("trustedPurchasedQuantity", resolved.PurchasedQuantity.ToString()),
                ]));
            return new ProposedReturnItemV1
            {
                CandidateOrderItemId = resolved.Id,
                ProductMention = item.ProductMention,
                RequestedQuantity = 1,
                Reason = item.Reason,
                EvidenceQuotes = item.EvidenceQuotes,
            };
        }).ToArray();
        return new ProposalResolution(CopyWithItems(proposal, items), transformations);
    }

    private static VerificationResult VerifyGrounding(
        string originalMessage,
        ReturnIntentProposalV1 proposal,
        ReturnInterpretationContext context)
    {
        var selectedScope = new VerifiedRequestScope(VerifiedRequestScopeKind.SelectedItems);
        var blockingIssues = proposal.AmbiguityIssues
            .Where(issue => issue.Kind is not (AmbiguityKind.WholeOrderReference or AmbiguityKind.Informational))
            .ToArray();
        if (proposal.Ambiguities.Count > 0 || blockingIssues.Length > 0)
        {
            return new VerificationResult(
                Failed("GroundingVerification", "AMBIGUITY_UNRESOLVED", "BR-RET-008") with
                {
                    RuleEvaluations =
                    [
                        NotEvaluated("BR-RET-002", "GroundingVerification",
                            "Item scope was not evaluated because the proposal remained ambiguous."),
                        Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                            "The proposal contains unresolved item, quantity, or evidence ambiguity.",
                            new SafeEvidence("ambiguityCount",
                                (proposal.Ambiguities.Count + blockingIssues.Length).ToString())),
                    ],
                },
                "ClarificationRequired",
                Scope: selectedScope);
        }

        var wholeOrderIssues = proposal.AmbiguityIssues
            .Where(issue => issue.Kind == AmbiguityKind.WholeOrderReference)
            .ToArray();
        var wholeOrderResolved = wholeOrderIssues.Length == 1
            && proposal.Intent == ReturnIntent.CreateReturn
            && originalMessage.Contains(wholeOrderIssues[0].EvidenceQuote,
                StringComparison.OrdinalIgnoreCase)
            && IsWholeOrderPhrase(wholeOrderIssues[0].EvidenceQuote);
        if (wholeOrderIssues.Length > 0 && !wholeOrderResolved)
        {
            return new VerificationResult(
                Failed("GroundingVerification", "WHOLE_ORDER_SCOPE_UNSUPPORTED", "BR-RET-008") with
                {
                    RuleEvaluations =
                    [
                        NotEvaluated("BR-RET-002", "GroundingVerification",
                            "Item scope was not evaluated because the whole-order reference could not be resolved."),
                        Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                            "The proposed whole-order reference is not uniquely supported by literal customer evidence."),
                    ],
                },
                "ClarificationRequired",
                Scope: selectedScope);
        }

        if (wholeOrderResolved)
        {
            var quote = wholeOrderIssues[0].EvidenceQuote;
            return new VerificationResult(
                Passed("GroundingVerification", "WHOLE_ORDER_SCOPE_RESOLVED", "BR-RET-008") with
                {
                    RuleReferences = ["BR-RET-002", "BR-RET-008", "BR-RET-012"],
                    RuleEvaluations =
                    [
                        NotEvaluated("BR-RET-002", "GroundingVerification",
                            "Whole-order scope was verified; per-item scope evaluation is delegated to business validation."),
                        Evaluated("BR-RET-008", "Passed", "GroundingVerification",
                            "The customer explicitly requested the whole order with literal evidence.",
                            new SafeEvidence("wholeOrderEvidence", quote)),
                        NotEvaluated("BR-RET-012", "GroundingVerification",
                            "Shipping-line eligibility is decided by the business guardrail."),
                    ],
                },
                null,
                proposal,
                new VerifiedRequestScope(VerifiedRequestScopeKind.WholeOrder, quote));
        }

        if (proposal.Intent != ReturnIntent.CreateReturn)
        {
            return new VerificationResult(
                Passed("GroundingVerification", "INTENT_GROUNDED_UNSUPPORTED", "BR-RET-010") with
                {
                    RuleEvaluations =
                    [
                        NotEvaluated("BR-RET-002", "GroundingVerification",
                            "No return item was proposed for the unsupported intent."),
                        NotEvaluated("BR-RET-008", "GroundingVerification",
                            "Create-return ambiguity rules do not apply to this unsupported intent."),
                    ],
                },
                null,
                Scope: selectedScope);
        }

        if (proposal.Items.Count == 0)
        {
            return new VerificationResult(
                Failed("GroundingVerification", "ITEM_REQUIRED", "BR-RET-008") with
                {
                    RuleEvaluations =
                    [
                        NotEvaluated("BR-RET-002", "GroundingVerification",
                            "Item scope cannot be checked because no item was proposed."),
                        Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                            "The request cannot be grounded without a proposed return item."),
                    ],
                },
                "ClarificationRequired",
                Scope: selectedScope);
        }

        foreach (var item in proposal.Items)
        {
            if (item.CandidateOrderItemId is null
                || context.Items.All(x => x.Id != item.CandidateOrderItemId))
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "ITEM_ID_NOT_IN_CONTEXT", "BR-RET-002", "BR-RET-008") with
                    {
                        RuleEvaluations =
                        [
                            Evaluated("BR-RET-002", "Failed", "GroundingVerification",
                                "The proposed OrderItem is not part of the selected session-scoped order.",
                                new SafeEvidence("scopedItemMatch", "false")),
                            Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                                "An ungrounded item reference blocks automatic Return Case creation."),
                        ],
                    },
                    "ManualReview",
                    Scope: selectedScope);
            }

            if (string.IsNullOrWhiteSpace(item.ProductMention) || item.RequestedQuantity is null)
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "ITEM_OR_QUANTITY_UNSUPPORTED", "BR-RET-008") with
                    {
                        RuleEvaluations =
                        [
                            Evaluated("BR-RET-002", "Passed", "GroundingVerification",
                                "The proposed OrderItem belongs to the selected session-scoped order.",
                                new SafeEvidence("scopedItemMatch", "true")),
                            Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                                "The proposal does not contain a supported product and quantity."),
                        ],
                    },
                    "ClarificationRequired",
                    Scope: selectedScope);
            }

            if (IsShipmentChargeMention(item.ProductMention)
                && context.Items.Single(x => x.Id == item.CandidateOrderItemId).LineType != "ShippingCharge")
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "ITEM_TYPE_MENTION_CONFLICT", "BR-RET-008"),
                    "ClarificationRequired");
            }

            if (context.Items.Single(x => x.Id == item.CandidateOrderItemId).LineType == "ShippingCharge"
                && item.RequestedQuantity != 1)
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "SHIPPING_QUANTITY_UNSUPPORTED", "BR-RET-008"),
                    "ClarificationRequired");
            }

            if (!originalMessage.Contains(item.ProductMention, StringComparison.OrdinalIgnoreCase))
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "PRODUCT_MENTION_NOT_PRESENT", "BR-RET-008") with
                    {
                        RuleEvaluations =
                        [
                            Evaluated("BR-RET-002", "Passed", "GroundingVerification",
                                "The proposed OrderItem belongs to the selected session-scoped order."),
                            Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                                "The proposed product wording is not present in the customer message.",
                                new SafeEvidence("productMentionPresent", "false")),
                        ],
                    },
                    "ClarificationRequired",
                    Scope: selectedScope);
            }

            var directNameMatches = context.Items
                .Where(x => x.ProductName.Contains(
                    item.ProductMention,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var directMatchIsAmbiguous = directNameMatches.Length > 1;
            var directMatchDisagreesWithCandidate = directNameMatches.Length == 1
                && directNameMatches[0].Id != item.CandidateOrderItemId;
            if (directMatchIsAmbiguous || directMatchDisagreesWithCandidate)
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "PRODUCT_MATCH_NOT_UNIQUE", "BR-RET-008") with
                    {
                        RuleEvaluations =
                        [
                            Evaluated("BR-RET-002", "Passed", "GroundingVerification",
                                "The proposed OrderItem belongs to the selected session-scoped order."),
                            Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                                "The literal catalog matches do not uniquely support the proposed OrderItem.",
                                new SafeEvidence(
                                    "matchingOrderItemCount",
                                    directNameMatches.Length.ToString())),
                        ],
                    },
                    "ClarificationRequired",
                    Scope: selectedScope);
            }

            if (item.EvidenceQuotes.Count == 0
                || item.EvidenceQuotes.Any(quote =>
                    !originalMessage.Contains(quote, StringComparison.OrdinalIgnoreCase)))
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "EVIDENCE_QUOTE_NOT_PRESENT", "BR-RET-008") with
                    {
                        RuleEvaluations =
                        [
                            Evaluated("BR-RET-002", "Passed", "GroundingVerification",
                                "The proposed OrderItem belongs to the selected session-scoped order."),
                            Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                                "The proposal's evidence is not present in the submitted customer message.",
                                new SafeEvidence("evidenceQuoteCount", item.EvidenceQuotes.Count.ToString())),
                        ],
                    },
                    "ClarificationRequired",
                    Scope: selectedScope);
            }

            if (!wholeOrderResolved
                && context.Items.Single(x => x.Id == item.CandidateOrderItemId).LineType != "ShippingCharge"
                && !EvidenceSupportsQuantity(item.EvidenceQuotes, item.RequestedQuantity.Value))
            {
                return new VerificationResult(
                    Failed("GroundingVerification", "QUANTITY_EVIDENCE_CONFLICT", "BR-RET-003", "BR-RET-008") with
                    {
                        RuleEvaluations =
                        [
                            Evaluated("BR-RET-002", "Passed", "GroundingVerification",
                                "The proposed OrderItem belongs to the selected session-scoped order."),
                            Evaluated("BR-RET-008", "Failed", "GroundingVerification",
                                "The requested quantity is not supported by the cited customer evidence.",
                                new SafeEvidence("requestedQuantity", item.RequestedQuantity.Value.ToString())),
                        ],
                    },
                    "ClarificationRequired",
                    Scope: selectedScope);
            }
        }

        return new VerificationResult(
            Passed(
                "GroundingVerification",
                wholeOrderResolved ? "WHOLE_ORDER_SCOPE_RESOLVED" : "ITEM_QUANTITY_EVIDENCE_GROUNDED",
                "BR-RET-002",
                "BR-RET-008") with
            {
                RuleReferences = ["BR-RET-002", "BR-RET-008", "BR-RET-012"],
                RuleEvaluations =
                [
                    Evaluated("BR-RET-002", "Passed", "GroundingVerification",
                        "Every proposed OrderItem belongs to the selected session-scoped order.",
                        new SafeEvidence("groundedItemCount", proposal.Items.Count.ToString())),
                    Evaluated("BR-RET-008", "Passed", "GroundingVerification",
                        "The proposed request targets and evidence are sufficiently grounded for deterministic validation.",
                        new SafeEvidence("groundedItemCount", proposal.Items.Count.ToString())),
                    NotEvaluated("BR-RET-012", "GroundingVerification",
                        "Item return eligibility is decided by the business guardrail."),
                ],
            },
            null,
            proposal,
            selectedScope);
    }

    private static ReturnIntentProposalV1 CopyWithItems(
        ReturnIntentProposalV1 proposal,
        IReadOnlyList<ProposedReturnItemV1> items) =>
        new()
        {
            SchemaVersion = proposal.SchemaVersion,
            Intent = proposal.Intent,
            Items = items,
            Ambiguities = proposal.Ambiguities,
            AmbiguityIssues = proposal.AmbiguityIssues,
            RequiresClarification = proposal.RequiresClarification,
        };

    private static BusinessRuleEvaluation EvaluatePositiveQuantity(ReturnIntentProposalV1? proposal)
    {
        if (proposal?.Items is null || proposal.Items.Count == 0
            || proposal.Items.Any(x => x.RequestedQuantity is null))
        {
            return NotEvaluated("BR-RET-003", "SchemaVerification",
                "No complete requested quantity was available for this rule evaluation.");
        }

        var quantities = proposal.Items.Select(x => x.RequestedQuantity!.Value).ToArray();
        return quantities.All(x => x > 0)
            ? Evaluated("BR-RET-003", "Passed", "SchemaVerification",
                "Every proposed return quantity is a positive integer.",
                new SafeEvidence("requestedLineCount", quantities.Length.ToString()),
                new SafeEvidence("requestedQuantityTotal", quantities.Sum().ToString()))
            : Evaluated("BR-RET-003", "Failed", "SchemaVerification",
                "At least one proposed return quantity is not positive.",
                new SafeEvidence("requestedLineCount", quantities.Length.ToString()));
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
        if (status is "Passed" or "NotApplicable" or "NotEvaluated")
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
        string ruleReference,
        SafeEvidence? evidence = null) =>
        new(
            stage,
            "Passed",
            [reasonCode],
            [ruleReference],
            evidence is null ? [] : [evidence]);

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

    private static bool IsShipmentChargeMention(string? productMention) =>
        !string.IsNullOrWhiteSpace(productMention)
        && Regex.IsMatch(productMention,
            @"\b(?:shipment|shipping|delivery)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsWholeOrderPhrase(string evidenceQuote) =>
        Regex.IsMatch(
            evidenceQuote,
            @"\b(?:all|entire|whole)\b.{0,24}\border\b|\beverything\b.{0,24}\border\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool EvidenceSupportsQuantity(
        IReadOnlyList<string> evidenceQuotes,
        int requestedQuantity)
    {
        var wordValues = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["one"] = 1,
            ["two"] = 2,
            ["three"] = 3,
            ["four"] = 4,
            ["five"] = 5,
            ["six"] = 6,
            ["seven"] = 7,
            ["eight"] = 8,
        };
        var quantities = evidenceQuotes
            .SelectMany(quote => Regex.Matches(
                quote,
                @"\b(?:one|two|three|four|five|six|seven|eight|\d+)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Select(match => int.TryParse(match.Value, out var numeric)
                ? numeric
                : wordValues[match.Value])
            .Distinct()
            .ToArray();
        return quantities.Length == 1 && quantities[0] == requestedQuantity;
    }

    private sealed record VerificationResult(
        AiStageResult Stage,
        string? Outcome,
        ReturnIntentProposalV1? ResolvedProposal = null,
        VerifiedRequestScope Scope = null!);

    private sealed record ProposalResolution(
        ReturnIntentProposalV1 Proposal,
        IReadOnlyList<ProposalTransformation> Transformations);
}
