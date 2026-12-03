using System.Text.Json.Serialization;

namespace ReturnFlow.Application;

public static class AiContractVersions
{
    public const string Schema = "1.1";
    public const string LegacySchema = "1.0";
    public const string LivePrompt = "live-return-intent-v7";
    public const string Prompt = LivePrompt;
    public const string RecordedMode = "RecordedGroq";
    public const string TestAuthoredMode = "TestAuthoredDemonstration";
    public const string LiveMode = "LiveGroq";
    public const string NotExecutedMode = "NotExecuted";
}

public sealed record InterpretReturnMessageRequest(
    string DemoSessionId,
    string SelectedOrderId,
    string SubmissionKey,
    string Message,
    string ClientPartition = "unavailable");

public sealed class ReturnIntentProposalV1
{
    public required string SchemaVersion { get; init; }

    [JsonConverter(typeof(ReturnIntentJsonConverter))]
    public required ReturnIntent Intent { get; init; }

    public required IReadOnlyList<ProposedReturnItemV1> Items { get; init; }

    public IReadOnlyList<string> Ambiguities { get; init; } = [];

    public IReadOnlyList<AmbiguityIssueV1> AmbiguityIssues { get; init; } = [];

    public required bool RequiresClarification { get; init; }
}

public sealed class AmbiguityIssueV1
{
    [JsonConverter(typeof(AmbiguityKindJsonConverter))]
    public required AmbiguityKind Kind { get; init; }

    public required string EvidenceQuote { get; init; }
}

public enum AmbiguityKind
{
    UnknownIntent,
    NonUniqueProductMatch,
    ConflictingEvidence,
    MissingQuantityBasis,
    WholeOrderReference,
    Informational,
}

public sealed class ProposedReturnItemV1
{
    public string? CandidateOrderItemId { get; init; }

    public string? ProductMention { get; init; }

    public int? RequestedQuantity { get; init; }

    [JsonConverter(typeof(ReturnReasonJsonConverter))]
    public required ReturnReason Reason { get; init; }

    public required IReadOnlyList<string> EvidenceQuotes { get; init; }
}

public enum ReturnIntent
{
    CreateReturn,
    CancelReturn,
    AskStatus,
    Other,
    Unknown,
}

public enum ReturnReason
{
    ChangedMind,
    Defective,
    Unspecified,
    Other,
}

public sealed class ReturnIntentJsonConverter()
    : JsonStringEnumConverter<ReturnIntent>(namingPolicy: null, allowIntegerValues: false);

public sealed class ReturnReasonJsonConverter()
    : JsonStringEnumConverter<ReturnReason>(namingPolicy: null, allowIntegerValues: false);

public sealed class AmbiguityKindJsonConverter()
    : JsonStringEnumConverter<AmbiguityKind>(namingPolicy: null, allowIntegerValues: false);

public sealed record ReturnInterpretationContext(
    string DemoSessionId,
    string ScenarioId,
    string OrderId,
    IReadOnlyList<DemoOrderItemSummary> Items,
    int ShipmentChargeMinorUnits = 0,
    string CurrencyCode = "PLN",
    BusinessPolicySnapshot? Policy = null,
    string DestinationCountryCode = "PL",
    string? PurchaseCampaignCode = "REGULAR",
    bool ShippingAlreadyRefunded = false);

public sealed record InterpreterRequest(
    string ScenarioId,
    string Message,
    ReturnInterpretationContext Context,
    string ClientPartition = "unavailable");

public sealed record InterpreterResult(
    bool Matched,
    string? RawOutput,
    string? FailureReasonCode,
    string PromptVersion = AiContractVersions.LivePrompt,
    string Mode = AiContractVersions.TestAuthoredMode)
{
    public string? OriginalOutput { get; init; }
    public string? ResponseSource { get; init; }
}

public interface IReturnIntentInterpreter
{
    Task<InterpreterResult> InterpretAsync(
        InterpreterRequest request,
        CancellationToken cancellationToken);
}

public interface IReturnInterpretationStore
{
    Task<ReturnInterpretationContext?> GetContextAsync(
        string sessionId,
        string orderId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<IdempotencyCheckResult> CheckIdempotencyAsync(
        string sessionId,
        string submissionKey,
        string payloadHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<StoredTraceResult> SaveTraceAsync(
        AiExecutionTrace trace,
        string submissionKey,
        string payloadHash,
        CancellationToken cancellationToken);

    Task<StoredTraceResult> CommitAsync(
        ReturnCommitRequest request,
        CancellationToken cancellationToken);

    Task<AiExecutionTrace?> GetTraceAsync(
        string sessionId,
        string runId,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

public sealed record AiExecutionTrace(
    string RunId,
    string DemoSessionId,
    string ScenarioId,
    string Mode,
    DateTimeOffset ReceivedAt,
    string PromptVersion,
    string SchemaVersion,
    string FinalOutcome,
    string CommitStatus,
    string? CreatedReturnCaseId,
    ReturnIntentProposalV1? Proposal,
    IReadOnlyList<AiStageResult> Stages)
{
    public string? OriginalLlmResponse { get; init; }
    public string? OriginalResponseSource { get; init; }
    public BusinessPolicySnapshot? Policy { get; init; }
    public IReadOnlyList<ProposalTransformation> ProposalTransformations { get; init; } = [];
    public IReadOnlyList<ItemReturnDecision> ItemDecisions { get; init; } = [];
    public IReadOnlyList<OrderItemReturnOutcome> OrderItems { get; init; } = [];
    public string? BusinessRuleRegistrySchemaVersion { get; init; }
    public IReadOnlyList<BusinessRuleConfigurationSnapshot> RuleConfiguration { get; init; } = [];
    public ReturnFinancialSnapshot? Financials { get; init; }
    public ShippingRefundPolicyDecision? ShippingRefundPolicy { get; init; }
}

public sealed record BusinessPolicySnapshot(
    bool BrRet011Enabled = true,
    bool ShippingRefundBlackFridayEnabled = true)
{
    public static readonly BusinessPolicySnapshot Default = new();

    // Compatibility alias for stored v1 traces and older clients. New configuration uses BR-RET-011.
    public bool ShippingRefundPolicyEnabled => BrRet011Enabled;
    public bool DeliveryChargeReturnsAllowed => false;
}

public sealed record ProposalTransformation(
    string Kind,
    int ProposalItemIndex,
    string Status,
    string MatchingRule,
    string Explanation,
    IReadOnlyList<SafeEvidence> SafeEvidence);

public sealed record ItemReturnDecision(
    string OrderItemId, string LineType, int? RequestedQuantity,
    int EligibleQuantity, string Status, string ReasonCode,
    IReadOnlyList<BusinessRuleEvaluation> RuleEvaluations,
    IReadOnlyList<SafeEvidence> SafeEvidence, int CommittedQuantity = 0,
    int ExcludedQuantity = 0,
    int OriginalPaidUnitPriceMinorUnits = 0,
    string CurrencyCode = "PLN",
    int EligibleProductAmountMinorUnits = 0,
    int CommittedProductAmountMinorUnits = 0)
{
    public int AcceptedQuantity => CommittedQuantity;
}

public sealed record OrderItemReturnOutcome(
    string OrderItemId, string ProductName, string LineType, int PurchasedQuantity,
    int PreviouslyCompletedQuantity, int PreviouslyReservedQuantity,
    int NewlyAllocatedQuantity, int StillAvailableQuantity,
    string ReturnEligibility, string CurrentRequestStatus,
    int OriginalPaidUnitPriceMinorUnits = 0,
    string CurrencyCode = "PLN",
    int ProductAmountMinorUnits = 0);

public sealed record ReturnFinancialLineSnapshot(
    string OrderItemId,
    int RequestedQuantity,
    int EligibleQuantity,
    int AcceptedQuantity,
    int ExcludedQuantity,
    int OriginalPaidUnitPriceMinorUnits,
    int EligibleProductAmountMinorUnits,
    int RefundableLineAmountMinorUnits);

public sealed record ReturnFinancialSnapshot(
    string CurrencyCode,
    IReadOnlyList<ReturnFinancialLineSnapshot> Lines,
    int EligibleProductsSubtotalMinorUnits,
    int ProductsSubtotalMinorUnits,
    int ShippingChargeMinorUnits,
    int ShippingRefundAmountMinorUnits,
    int TotalSimulatedRefundMinorUnits,
    string? ShippingRefundPolicyId = null,
    string? ShippingRefundMatchedRuleId = null,
    string? ShippingRefundReasonCode = null);

public enum IdempotencyCheckStatus
{
    NotFound,
    Match,
    Conflict,
}

public sealed record IdempotencyCheckResult(
    IdempotencyCheckStatus Status,
    AiExecutionTrace? Trace = null);

public sealed record StoredTraceResult(
    AiExecutionTrace Trace,
    bool ReusedStoredResult);

public sealed record InterpretReturnMessageResult(
    AiExecutionTrace Trace,
    AiRunProcessingMetadata Processing);

public sealed record AiRunProcessingMetadata(
    string Status,
    bool ReusedStoredResult,
    bool AiInterpretationExecutedThisRequest,
    bool ReturnCaseCreatedThisRequest,
    bool ReturnQuantityAllocatedThisRequest);

public sealed record ReturnCommitRequest(
    InterpretReturnMessageRequest Intake,
    string PayloadHash,
    ReturnIntentProposalV1 Proposal,
    AiExecutionTrace PreCommitTrace)
{
    public BusinessPolicySnapshot? Policy { get; init; }
    public ShippingRefundPolicyDecision? ShippingRefundPolicy { get; init; }
}

public sealed record AiStageResult(
    string Stage,
    string Status,
    IReadOnlyList<string> ReasonCodes,
    IReadOnlyList<string> RuleReferences,
    IReadOnlyList<SafeEvidence> SafeEvidence)
{
    public IReadOnlyList<BusinessRuleEvaluation> RuleEvaluations { get; init; } = [];
}

public sealed record BusinessRuleEvaluation(
    string RuleId,
    string Status,
    string Stage,
    string Explanation,
    IReadOnlyList<SafeEvidence> SafeFacts,
    string ReasonCode = "RULE_EVALUATED",
    string Effect = "Inform")
{
    public string? RuleVersion { get; init; }
    public string? ParentPolicyId { get; init; }
    public int? EvaluationOrder { get; init; }
    public IReadOnlyList<ConditionEvaluationDetail> MatchedConditions { get; init; } = [];
    public IReadOnlyList<TrustedFact> TrustedFacts { get; init; } = [];
    public bool Skipped { get; init; }
    public string? SkipReason { get; init; }
}

public sealed record SafeEvidence(string Kind, string Value);

public sealed class AiResourceNotFoundException : Exception;

public sealed class AiSubmissionConflictException : Exception
{
    public const string SafeReasonCode = "SUBMISSION_KEY_PAYLOAD_CONFLICT";
}
