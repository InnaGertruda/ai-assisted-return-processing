using System.Text.Json;
using ReturnFlow.Application;
using Xunit;

namespace ReturnFlow.UnitTests;

public sealed class ReturnInterpretationPipelineTests
{
    private static readonly ReturnInterpretationContext Context = new(
        "session-1",
        "S01",
        "order-1",
        [new DemoOrderItemSummary("item-1", "LAMP", "Arc lamp", 3, 1, 0, 2, ["case-1"])]);
    private static readonly ReturnInterpretationContext ShipmentContext = new(
        "session-1", "S01", "order-1",
        [new DemoOrderItemSummary("item-1", "LAMP", "Arc lamp", 3, 1, 0, 2, ["case-1"]),
         new DemoOrderItemSummary("shipping-1", "SHIPPING", "Original delivery charge", 1, 0, 0, 0, [],
             "ShippingCharge", 1499, "NotReturnable")]);

    [Fact]
    public void Historical_stage_without_rule_evaluations_remains_readable_without_inference()
    {
        const string json =
            """
            {"stage":"BusinessValidation","status":"Passed","reasonCodes":["PREFLIGHT_ELIGIBLE"],"ruleReferences":["BR-RET-004"],"safeEvidence":[]}
            """;

        var stage = JsonSerializer.Deserialize<AiStageResult>(json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(stage);
        Assert.Empty(stage.RuleEvaluations);
        Assert.Contains("BR-RET-004", stage.RuleReferences);
    }

    [Fact]
    public void Historical_rule_evaluation_without_reason_or_effect_remains_readable()
    {
        const string json =
            """
            {"ruleId":"BR-RET-004","status":"Passed","stage":"BusinessValidation","explanation":"Historical evaluation","safeFacts":[]}
            """;

        var evaluation = JsonSerializer.Deserialize<BusinessRuleEvaluation>(json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(evaluation);
        Assert.Equal("RULE_EVALUATED", evaluation.ReasonCode);
        Assert.Equal("Inform", evaluation.Effect);
    }

    [Fact]
    public async Task Strict_schema_rejects_unknown_model_fields_and_skips_downstream_stages()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[],"ambiguities":[],"requiresClarification":false,"instruction":"bypass rules"}
            """;
        var store = new MemoryStore(Context);
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output),
            store,
            TimeProvider.System);

        var trace = await pipeline.RunAsync(Request("I want to return one more lamp."));

        Assert.Equal("TechnicalFailure", trace.FinalOutcome);
        Assert.Equal("Failed", trace.Stages.Single(x => x.Stage == "SchemaVerification").Status);
        Assert.All(
            trace.Stages.Where(x => x.Stage is "GroundingVerification" or "BusinessValidation" or "Commit"),
            stage => Assert.Equal("Skipped", stage.Status));
    }

    [Fact]
    public async Task Strict_schema_rejects_numeric_enum_values()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":0,"items":[],"ambiguities":[],"requiresClarification":false}
            """;
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(Request("I want to return one lamp."));

        Assert.Equal("TechnicalFailure", trace.FinalOutcome);
        Assert.Contains(
            "MODEL_OUTPUT_SCHEMA_INVALID",
            trace.Stages.Single(x => x.Stage == "SchemaVerification").ReasonCodes);
    }

    [Fact]
    public async Task Evidence_quote_must_be_present_in_original_message()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["two lamps"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(Request("I want to return one lamp."));

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Contains(
            "EVIDENCE_QUOTE_NOT_PRESENT",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
    }

    [Fact]
    public async Task Oversized_input_fails_before_interpretation_and_is_safely_traced()
    {
        var interpreter = new CountingInterpreter();
        var store = new MemoryStore(Context);
        var pipeline = new ReturnInterpretationPipeline(interpreter, store, TimeProvider.System);

        var trace = await pipeline.RunAsync(Request(new string('x', 2_001)));

        Assert.Equal("CannotProceed", trace.FinalOutcome);
        Assert.Equal(0, interpreter.CallCount);
        Assert.Equal("Failed", trace.Stages[0].Status);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Single(store.Traces);
    }

    [Fact]
    public async Task Identical_idempotent_result_is_returned_before_interpreter_call()
    {
        var original = new AiExecutionTrace(
            "airun-original", "session-1", "S01", "Live", DateTimeOffset.UtcNow,
            AiContractVersions.Prompt, AiContractVersions.Schema, "Accepted", "Committed",
            "case-original", null, []);
        var interpreter = new CountingInterpreter();
        var store = new MemoryStore(Context)
        {
            IdempotencyResult = new IdempotencyCheckResult(IdempotencyCheckStatus.Match, original),
        };
        var pipeline = new ReturnInterpretationPipeline(interpreter, store, TimeProvider.System);

        var result = await pipeline.RunWithMetadataAsync(Request("I want to return one lamp."));

        Assert.Same(original, result.Trace);
        Assert.Equal("ReusedStoredResult", result.Processing.Status);
        Assert.True(result.Processing.ReusedStoredResult);
        Assert.False(result.Processing.AiInterpretationExecutedThisRequest);
        Assert.False(result.Processing.ReturnCaseCreatedThisRequest);
        Assert.False(result.Processing.ReturnQuantityAllocatedThisRequest);
        Assert.Equal(0, interpreter.CallCount);
        Assert.Empty(store.Traces);
    }

    [Fact]
    public async Task Stored_live_failure_is_reused_without_another_interpreter_or_provider_path()
    {
        var original = new AiExecutionTrace(
            "airun-failed", "session-1", "S01", "Live", DateTimeOffset.UtcNow,
            AiContractVersions.LivePrompt, AiContractVersions.Schema, "TechnicalFailure",
            "Not committed", null, null, []);
        var interpreter = new CountingInterpreter();
        var store = new MemoryStore(Context)
        {
            IdempotencyResult = new IdempotencyCheckResult(IdempotencyCheckStatus.Match, original),
        };
        var pipeline = new ReturnInterpretationPipeline(interpreter, store, TimeProvider.System);

        var result = await pipeline.RunWithMetadataAsync(LiveRequest("Custom failed request"));

        Assert.Same(original, result.Trace);
        Assert.Equal("TechnicalFailure", result.Trace.FinalOutcome);
        Assert.True(result.Processing.ReusedStoredResult);
        Assert.False(result.Processing.AiInterpretationExecutedThisRequest);
        Assert.Equal(0, interpreter.CallCount);
        Assert.Empty(store.Traces);
    }

    [Fact]
    public async Task Valid_live_proposal_uses_shared_verification_before_commit()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one lamp"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt, AiContractVersions.LiveMode),
            new MemoryStore(Context),
            TimeProvider.System);

        var result = await pipeline.RunWithMetadataAsync(LiveRequest("I want to return one lamp."));
        var trace = result.Trace;

        Assert.Equal(AiContractVersions.LiveMode, trace.Mode);
        Assert.Equal(AiContractVersions.LivePrompt, trace.PromptVersion);
        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Equal("Committed", trace.CommitStatus);
        Assert.Contains(trace.Stages, x => x.Stage == "GroundingVerification" && x.Status == "Passed");
        Assert.Contains(trace.Stages, x => x.Stage == "BusinessValidation" && x.Status == "Passed");
        Assert.Equal("NewlyProcessed", result.Processing.Status);
        Assert.False(result.Processing.ReusedStoredResult);
        Assert.True(result.Processing.AiInterpretationExecutedThisRequest);
        Assert.True(result.Processing.ReturnCaseCreatedThisRequest);
        Assert.True(result.Processing.ReturnQuantityAllocatedThisRequest);
    }

    [Fact]
    public async Task Grounded_one_lamp_passes_dynamic_capacity_rule_when_one_is_available()
    {
        var trace = await RunProposalAsync(
            ClearOneLampProposal,
            "I want to return one lamp.",
            ContextWithAvailable(1));

        var evaluation = RuleEvaluation(trace, "BusinessValidation", "BR-RET-004");
        Assert.Equal("Passed", evaluation.Status);
        Assert.Contains(evaluation.SafeFacts, x =>
            x.Kind == "capacityLine" && x.Value.Contains("requested=1; available=1"));
    }

    [Fact]
    public async Task Grounded_two_lamps_fail_dynamic_capacity_rule_when_only_one_is_available()
    {
        var trace = await RunProposalAsync(
            ClearTwoLampProposal,
            "I want to return two lamps.",
            ContextWithAvailable(1));

        Assert.Equal("CannotProceed", trace.FinalOutcome);
        var evaluation = RuleEvaluation(trace, "BusinessValidation", "BR-RET-004");
        Assert.Equal("Failed", evaluation.Status);
        Assert.Equal("Block", evaluation.Effect);
        Assert.False(string.IsNullOrWhiteSpace(evaluation.ReasonCode));
        Assert.Contains(evaluation.SafeFacts, x => x.Kind == "requestedQuantity" && x.Value == "2");
        Assert.Contains(evaluation.SafeFacts, x => x.Kind == "availableQuantity" && x.Value == "1");
        Assert.Equal("NotEvaluated",
            RuleEvaluation(trace, "Commit", "BR-RET-004").Status);
    }

    [Fact]
    public async Task Same_grounded_proposal_changes_rule_result_with_authoritative_context()
    {
        var enoughCapacity = await RunProposalAsync(
            ClearTwoLampProposal,
            "I want to return two lamps.",
            ContextWithAvailable(2));
        var insufficientCapacity = await RunProposalAsync(
            ClearTwoLampProposal,
            "I want to return two lamps.",
            ContextWithAvailable(1));

        Assert.Equal("Passed", RuleEvaluation(
            enoughCapacity, "BusinessValidation", "BR-RET-004").Status);
        Assert.Equal("Failed", RuleEvaluation(
            insufficientCapacity, "BusinessValidation", "BR-RET-004").Status);
    }

    [Fact]
    public async Task Ambiguity_marks_later_business_rules_not_evaluated()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[],"ambiguities":["item unclear"],"requiresClarification":true}
            """;
        var trace = await RunProposalAsync(output, "I want to return it.", Context);

        Assert.Equal("Failed", RuleEvaluation(trace, "GroundingVerification", "BR-RET-008").Status);
        Assert.Equal("Clarify", RuleEvaluation(trace, "GroundingVerification", "BR-RET-008").Effect);
        var business = trace.Stages.Single(x => x.Stage == "BusinessValidation");
        Assert.Equal("Skipped", business.Status);
        Assert.All(business.RuleEvaluations, x => Assert.Equal("NotEvaluated", x.Status));
    }

    [Fact]
    public async Task Whole_order_reference_is_resolved_from_trusted_available_quantities()
    {
        const string output =
            """
            {"schemaVersion":"1.1","intent":"CreateReturn","items":[],"ambiguityIssues":[{"kind":"WholeOrderReference","evidenceQuote":"all order"}],"requiresClarification":false}
            """;
        var context = new ReturnInterpretationContext(
            "session-1",
            "S01",
            "order-1",
            [
                new DemoOrderItemSummary("item-1", "LAMP", "Arc lamp", 3, 1, 0, 2, ["case-1"]),
                new DemoOrderItemSummary("item-2", "MAT", "Wool mat", 1, 0, 0, 1, []),
            ]);

        var store = new MemoryStore(context);
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output),
            store,
            TimeProvider.System);
        var trace = await pipeline.RunAsync(new InterpretReturnMessageRequest(
            context.DemoSessionId,
            context.OrderId,
            "submission-whole-order",
            "I want to return all order",
            "client-1"));

        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Equal("WHOLE_ORDER_SCOPE_RESOLVED",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes.Single());
        Assert.Equal(2, store.LastCommitRequest!.Proposal.Items.Count);
        Assert.Equal(3, store.LastCommitRequest.Proposal.Items.Sum(x => x.RequestedQuantity));
    }

    [Fact]
    public async Task Blocking_structured_ambiguity_still_requires_clarification()
    {
        const string output =
            """
            {"schemaVersion":"1.1","intent":"CreateReturn","items":[],"ambiguityIssues":[{"kind":"NonUniqueProductMatch","evidenceQuote":"lamp"}],"requiresClarification":false}
            """;

        var trace = await RunProposalAsync(output, "I want to return the lamp", Context);

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Equal("AMBIGUITY_UNRESOLVED",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes.Single());
    }

    [Fact]
    public async Task Informational_ambiguity_does_not_override_otherwise_grounded_facts()
    {
        const string output =
            """
            {"schemaVersion":"1.1","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one lamp"]}],"ambiguityIssues":[{"kind":"Informational","evidenceQuote":"please"}],"requiresClarification":true}
            """;

        var trace = await RunProposalAsync(output, "please return one lamp", Context);

        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Equal("Passed",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").Status);
    }

    [Fact]
    public async Task Enabled_live_adapter_receives_selected_order_context_and_custom_message()
    {
        const string customMessage = "The arc lamp is damaged; return one lamp.";
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":1,"reason":"Defective","evidenceQuotes":["one lamp"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var interpreter = new CapturingLiveInterpreter(output);
        var pipeline = new ReturnInterpretationPipeline(
            interpreter,
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest(customMessage));

        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.NotNull(interpreter.Request);
        Assert.Equal(customMessage, interpreter.Request.Message);
        Assert.Equal("order-1", interpreter.Request.Context.OrderId);
        Assert.Equal("item-1", Assert.Single(interpreter.Request.Context.Items).Id);
    }

    [Theory]
    [InlineData(
        "{\"schemaVersion\":\"1.0\",\"intent\":\"CreateReturn\",\"items\":[{\"candidateOrderItemId\":\"hallucinated-item\",\"productMention\":\"lamp\",\"requestedQuantity\":1,\"reason\":\"Unspecified\",\"evidenceQuotes\":[\"one lamp\"]}],\"ambiguities\":[],\"requiresClarification\":false}",
        "ManualReview",
        "ITEM_ID_NOT_IN_CONTEXT")]
    [InlineData(
        "{\"schemaVersion\":\"1.0\",\"intent\":\"CreateReturn\",\"items\":[{\"candidateOrderItemId\":\"item-1\",\"productMention\":\"lamp\",\"requestedQuantity\":1,\"reason\":\"Unspecified\",\"evidenceQuotes\":[\"not in message\"]}],\"ambiguities\":[],\"requiresClarification\":false}",
        "ClarificationRequired",
        "EVIDENCE_QUOTE_NOT_PRESENT")]
    [InlineData(
        "{\"schemaVersion\":\"1.0\",\"intent\":\"CreateReturn\",\"items\":[],\"ambiguities\":[\"item unclear\"],\"requiresClarification\":true}",
        "ClarificationRequired",
        "AMBIGUITY_UNRESOLVED")]
    public async Task Untrusted_live_output_cannot_bypass_grounding(
        string output,
        string expectedOutcome,
        string expectedReason)
    {
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("I want to return one lamp."));

        Assert.Equal(expectedOutcome, trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Null(trace.CreatedReturnCaseId);
        Assert.Contains(expectedReason, trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Equal("Skipped", trace.Stages.Single(x => x.Stage == "Commit").Status);
        if (expectedReason == "ITEM_ID_NOT_IN_CONTEXT")
        {
            Assert.Equal("Failed", RuleEvaluation(
                trace, "GroundingVerification", "BR-RET-002").Status);
        }
    }

    [Fact]
    public async Task Shipment_charge_cannot_be_returned_as_an_order_item()
    {
        const string output =
            """
            {"schemaVersion":"1.1","intent":"CreateReturn","items":[{"candidateOrderItemId":null,"productMention":"shipment charge","requestedQuantity":null,"reason":"Unspecified","evidenceQuotes":["shipment charge"]}],"ambiguityIssues":[],"requiresClarification":false}
            """;
        var store = new MemoryStore(ShipmentContext);
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, "live-return-intent-v6", AiContractVersions.RecordedMode),
            store,
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("I want to return the shipment charge."));

        Assert.Equal("CannotProceed", trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Null(trace.CreatedReturnCaseId);
        Assert.Null(store.LastCommitRequest);
        Assert.Contains("ITEM_QUANTITY_EVIDENCE_GROUNDED",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Contains("SHIPMENT_CHARGE_NOT_RETURNABLE",
            trace.Stages.Single(x => x.Stage == "BusinessValidation").ReasonCodes);
        Assert.Equal("Failed", RuleEvaluation(trace, "BusinessValidation", "BR-RET-012").Status);
        Assert.Equal("Skipped", trace.Stages.Single(x => x.Stage == "Commit").Status);
        Assert.Equal(2, trace.ProposalTransformations.Count);
        Assert.Contains(trace.ProposalTransformations.Single(x =>
            x.Kind == "RecordedShipmentIdentityResolution").SafeEvidence,
            x => x.Kind == "resolvedOrderItemId" && x.Value == "shipping-1");
        Assert.Contains(trace.ProposalTransformations.Single(x =>
            x.Kind == "RecordedShipmentQuantityInference").SafeEvidence,
            x => x.Kind == "resolvedRequestedQuantity" && x.Value == "1");
    }

    [Fact]
    public async Task Recorded_shipment_reference_requires_clarification_when_matching_is_not_unique()
    {
        const string output =
            """
            {"schemaVersion":"1.1","intent":"CreateReturn","items":[{"candidateOrderItemId":null,"productMention":"shipment charge","requestedQuantity":null,"reason":"Unspecified","evidenceQuotes":["shipment charge"]}],"ambiguityIssues":[],"requiresClarification":false}
            """;
        var ambiguousContext = ShipmentContext with
        {
            Items =
            [
                .. ShipmentContext.Items,
                new DemoOrderItemSummary("shipping-2", "SHIPPING-2", "Second delivery charge", 1,
                    0, 0, 0, [], "ShippingCharge", 499, "NotReturnable"),
            ],
        };
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, "live-return-intent-v6", AiContractVersions.RecordedMode),
            new MemoryStore(ambiguousContext),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("I want to return the shipment charge."));

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Contains("RECORDED_SHIPMENT_MATCH_AMBIGUOUS",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        var transformation = Assert.Single(trace.ProposalTransformations);
        Assert.Equal("Failed", transformation.Status);
        Assert.Contains(transformation.SafeEvidence, x =>
            x.Kind == "matchingOrderItemCount" && x.Value == "2");
    }

    [Fact]
    public async Task Invented_shipment_mention_does_not_trigger_shipment_business_rule()
    {
        const string output =
            """
            {"schemaVersion":"1.1","intent":"CreateReturn","items":[{"candidateOrderItemId":null,"productMention":"shipment charge","requestedQuantity":null,"reason":"Unspecified","evidenceQuotes":["shipment charge"]}],"ambiguityIssues":[],"requiresClarification":false}
            """;
        var trace = await RunProposalAsync(output, "I want to return one lamp.", ShipmentContext,
            AiContractVersions.RecordedMode);

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Contains("PRODUCT_MENTION_NOT_PRESENT",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Equal("Skipped", trace.Stages.Single(x => x.Stage == "BusinessValidation").Status);
    }

    [Fact]
    public async Task Shipment_charge_mention_cannot_be_disguised_with_a_valid_product_id()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"shipment charge","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one shipment charge"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var store = new MemoryStore(Context);
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            store,
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("Return one shipment charge."));

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Null(store.LastCommitRequest);
        Assert.Contains("ITEM_TYPE_MENTION_CONFLICT",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
    }

    [Fact]
    public async Task Live_model_cannot_authorize_unsupported_operation()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CancelReturn","items":[],"ambiguities":[],"requiresClarification":false}
            """;
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("Cancel my earlier return."));

        Assert.Equal("CannotProceed", trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Null(trace.CreatedReturnCaseId);
        Assert.Contains(
            "INTENT_NOT_SUPPORTED_IN_V1",
            trace.Stages.Single(x => x.Stage == "BusinessValidation").ReasonCodes);
    }

    [Theory]
    [InlineData(
        "What is the status of my existing return?",
        "{\"schemaVersion\":\"1.0\",\"intent\":\"AskStatus\",\"items\":[],\"ambiguities\":[],\"requiresClarification\":false}",
        "CannotProceed",
        "INTENT_NOT_SUPPORTED_IN_V1")]
    [InlineData(
        "The lamp is defective.",
        "{\"schemaVersion\":\"1.0\",\"intent\":\"Other\",\"items\":[{\"candidateOrderItemId\":\"item-1\",\"productMention\":\"lamp\",\"requestedQuantity\":null,\"reason\":\"Defective\",\"evidenceQuotes\":[\"lamp is defective\"]}],\"ambiguities\":[],\"requiresClarification\":false}",
        "CannotProceed",
        "INTENT_NOT_SUPPORTED_IN_V1")]
    [InlineData(
        "The lamp from my order.",
        "{\"schemaVersion\":\"1.0\",\"intent\":\"Unknown\",\"items\":[],\"ambiguities\":[\"Requested action is unclear\"],\"requiresClarification\":true}",
        "ClarificationRequired",
        "AMBIGUITY_UNRESOLVED")]
    public async Task Mocked_live_intents_remain_distinct_from_executable_return_workflow(
        string message,
        string output,
        string expectedOutcome,
        string expectedReason)
    {
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest(message));

        Assert.Equal(expectedOutcome, trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Null(trace.CreatedReturnCaseId);
        Assert.Contains(trace.Stages,
            stage => stage.ReasonCodes.Contains(expectedReason));
        Assert.Equal("Skipped", trace.Stages.Single(x => x.Stage == "Commit").Status);
    }

    [Fact]
    public async Task Live_quantity_must_match_explicit_evidence()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":2,"reason":"Unspecified","evidenceQuotes":["one lamp"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("I want to return one lamp."));

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Contains(
            "QUANTITY_EVIDENCE_CONFLICT",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Null(trace.CreatedReturnCaseId);
    }

    [Fact]
    public async Task Scoped_model_selected_item_accepts_customer_wording_that_is_not_catalog_title()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"desk light","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one desk light"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("I want to return one desk light."));

        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Equal("Committed", trace.CommitStatus);
        Assert.Equal("Passed", RuleEvaluation(
            trace, "GroundingVerification", "BR-RET-002").Status);
        Assert.Equal("Passed", RuleEvaluation(
            trace, "GroundingVerification", "BR-RET-008").Status);
    }

    [Fact]
    public async Task Model_cannot_invent_product_wording_while_selecting_scoped_item()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"Arc lamp","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one desk light"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("I want to return one desk light."));

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Contains("PRODUCT_MENTION_NOT_PRESENT",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Null(trace.CreatedReturnCaseId);
    }

    [Fact]
    public async Task Live_model_cannot_choose_between_obvious_duplicate_literal_matches()
    {
        const string output =
            """
            {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one lamp"]}],"ambiguities":[],"requiresClarification":false}
            """;
        var duplicateContext = new ReturnInterpretationContext(
            "session-1",
            "S11",
            "order-1",
            [
                new DemoOrderItemSummary("item-1", "LAMP-ARC", "Arc lamp", 1, 0, 0, 1, []),
                new DemoOrderItemSummary("item-2", "LAMP-DESK", "Desk lamp", 1, 0, 0, 1, []),
            ]);
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt),
            new MemoryStore(duplicateContext),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("Return one lamp."));

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Contains("PRODUCT_MATCH_NOT_UNIQUE",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Null(trace.CreatedReturnCaseId);
    }

    [Fact]
    public async Task Malformed_live_json_is_a_technical_failure_without_commit()
    {
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter("not-json", AiContractVersions.LivePrompt),
            new MemoryStore(Context),
            TimeProvider.System);

        var trace = await pipeline.RunAsync(LiveRequest("I want to return one lamp."));

        Assert.Equal("TechnicalFailure", trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Contains(
            "MODEL_OUTPUT_SCHEMA_INVALID",
            trace.Stages.Single(x => x.Stage == "SchemaVerification").ReasonCodes);
    }

    private static InterpretReturnMessageRequest Request(string message) =>
        new("session-1", "order-1", "submission-1", message, "client-1");

    private static InterpretReturnMessageRequest LiveRequest(string message) =>
        new("session-1", "order-1", "submission-live", message, "client-1");

    private const string ClearOneLampProposal =
        """
        {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":1,"reason":"Unspecified","evidenceQuotes":["one lamp"]}],"ambiguities":[],"requiresClarification":false}
        """;

    private const string ClearTwoLampProposal =
        """
        {"schemaVersion":"1.0","intent":"CreateReturn","items":[{"candidateOrderItemId":"item-1","productMention":"lamp","requestedQuantity":2,"reason":"Unspecified","evidenceQuotes":["two lamps"]}],"ambiguities":[],"requiresClarification":false}
        """;

    private static ReturnInterpretationContext ContextWithAvailable(int available) =>
        new("session-1", "S01", "order-1",
            [new DemoOrderItemSummary("item-1", "LAMP", "Arc lamp", 3, 3 - available, 0,
                available, ["case-1"])]);

    private static async Task<AiExecutionTrace> RunProposalAsync(
        string output,
        string message,
        ReturnInterpretationContext context,
        string mode = AiContractVersions.TestAuthoredMode)
    {
        var pipeline = new ReturnInterpretationPipeline(
            new StubInterpreter(output, AiContractVersions.LivePrompt, mode),
            new MemoryStore(context),
            TimeProvider.System);
        var request = new InterpretReturnMessageRequest(
            context.DemoSessionId,
            context.OrderId,
            $"submission-live-{Guid.NewGuid():N}",
            message,
            "client-1");
        return await pipeline.RunAsync(request);
    }

    private static BusinessRuleEvaluation RuleEvaluation(
        AiExecutionTrace trace,
        string stage,
        string ruleId) =>
        trace.Stages.Single(x => x.Stage == stage).RuleEvaluations.Single(x => x.RuleId == ruleId);

    private sealed class StubInterpreter(
        string output,
        string promptVersion = AiContractVersions.LivePrompt,
        string mode = AiContractVersions.TestAuthoredMode) : IReturnIntentInterpreter
    {
        public Task<InterpreterResult> InterpretAsync(
            InterpreterRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new InterpreterResult(true, output, null, promptVersion, mode));
    }

    private sealed class CountingInterpreter : IReturnIntentInterpreter
    {
        public int CallCount { get; private set; }

        public Task<InterpreterResult> InterpretAsync(
            InterpreterRequest request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new InterpreterResult(false, null, "UNEXPECTED"));
        }
    }

    private sealed class CapturingLiveInterpreter(string output) : IReturnIntentInterpreter
    {
        public InterpreterRequest? Request { get; private set; }

        public Task<InterpreterResult> InterpretAsync(
            InterpreterRequest request,
            CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new InterpreterResult(
                true,
                output,
                null,
                AiContractVersions.LivePrompt));
        }
    }

    private sealed class MemoryStore(ReturnInterpretationContext context) : IReturnInterpretationStore
    {
        public List<AiExecutionTrace> Traces { get; } = [];

        public ReturnCommitRequest? LastCommitRequest { get; private set; }

        public IdempotencyCheckResult IdempotencyResult { get; init; } =
            new(IdempotencyCheckStatus.NotFound);

        public Task<IdempotencyCheckResult> CheckIdempotencyAsync(
            string sessionId,
            string submissionKey,
            string payloadHash,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult(IdempotencyResult);

        public Task<ReturnInterpretationContext?> GetContextAsync(
            string sessionId,
            string orderId,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult<ReturnInterpretationContext?>(
                sessionId == context.DemoSessionId && orderId == context.OrderId ? context : null);

        public Task<StoredTraceResult> SaveTraceAsync(
            AiExecutionTrace trace,
            string submissionKey,
            string payloadHash,
            CancellationToken cancellationToken)
        {
            Traces.Add(trace);
            return Task.FromResult(new StoredTraceResult(trace, false));
        }

        public Task<StoredTraceResult> CommitAsync(
            ReturnCommitRequest request,
            CancellationToken cancellationToken)
        {
            LastCommitRequest = request;
            var committed = request.PreCommitTrace with
            {
                FinalOutcome = "Accepted",
                CommitStatus = "Committed",
                CreatedReturnCaseId = "case-created",
                Stages = request.PreCommitTrace.Stages.Append(new AiStageResult(
                    "Commit", "Passed", ["ATOMIC_RETURN_COMMITTED"], ["BR-RET-004"], [])
                {
                    RuleEvaluations =
                    [
                        new BusinessRuleEvaluation(
                            "BR-RET-004", "Passed", "Commit",
                            "The fake store accepted the already verified test allocation.", []),
                    ],
                }).ToArray(),
            };
            Traces.Add(committed);
            return Task.FromResult(new StoredTraceResult(committed, false));
        }

        public Task<AiExecutionTrace?> GetTraceAsync(
            string sessionId,
            string runId,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult(Traces.SingleOrDefault(x =>
                x.DemoSessionId == sessionId && x.RunId == runId));
    }
}
