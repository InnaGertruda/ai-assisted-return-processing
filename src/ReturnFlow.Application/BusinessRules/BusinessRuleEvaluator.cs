using System.Text.Json;

namespace ReturnFlow.Application;

public sealed record TrustedFact(
    string Name,
    TrustedFactType Type,
    string? StringValue = null,
    long? IntegerValue = null,
    bool? BooleanValue = null,
    string? Currency = null)
{
    public static TrustedFact String(string name, string value) =>
        new(name, TrustedFactType.String, StringValue: value);
    public static TrustedFact Integer(string name, long value) =>
        new(name, TrustedFactType.Integer, IntegerValue: value);
    public static TrustedFact Boolean(string name, bool value) =>
        new(name, TrustedFactType.Boolean, BooleanValue: value);
    public static TrustedFact Money(string name, long minorUnits, string currency) =>
        new(name, TrustedFactType.Money, IntegerValue: minorUnits, Currency: currency);
}

public sealed record ConditionEvaluationDetail(
    string Fact,
    string Operator,
    string Expected,
    string? Actual,
    bool Matched,
    string? FailureReasonCode = null);

public sealed record RuleEngineEvaluation(
    string RuleId,
    string RuleVersion,
    string Status,
    string Effect,
    string ReasonCode,
    string? ParentPolicyId,
    int? EvaluationOrder,
    IReadOnlyList<ConditionEvaluationDetail> Conditions,
    IReadOnlyList<TrustedFact> TrustedFacts,
    bool Skipped,
    string? SkipReason);

public sealed record PolicyEvaluationResult(
    RuleDecision Decision,
    IReadOnlyList<RuleEngineEvaluation> Evaluations,
    string? SelectedRuleId);

public sealed class BusinessRuleEvaluator(IBusinessRuleRegistry registry)
{
    public PolicyEvaluationResult EvaluatePolicy(
        string policyId,
        IReadOnlyDictionary<string, TrustedFact> trustedFacts,
        IReadOnlyDictionary<string, bool>? enabledOverrides = null)
    {
        var policy = registry.GetRequired(policyId);
        if (policy.Type != BusinessRuleType.DecisionPolicy)
            throw new ArgumentException($"Rule '{policyId}' is not a DecisionPolicy.", nameof(policyId));

        var enabled = enabledOverrides?.TryGetValue(policy.Id, out var overridden) == true
            ? overridden : policy.Enabled;
        var children = policy.ChildRuleIds.Select(registry.GetRequired)
            .OrderBy(x => x.Priority).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        var evaluations = new List<RuleEngineEvaluation>();
        if (!enabled)
        {
            evaluations.AddRange(children.Select((child, index) => Skipped(child, policy.Id, child.Priority ?? index + 1,
                "PARENT_POLICY_DISABLED")));
            return new PolicyEvaluationResult(policy.DisabledResult!, evaluations, null);
        }

        for (var index = 0; index < children.Length; index++)
        {
            var child = children[index];
            var childEnabled = enabledOverrides?.TryGetValue(child.Id, out var childOverride) == true
                ? childOverride : child.Enabled;
            if (!childEnabled)
            {
                evaluations.Add(Skipped(child, policy.Id, child.Priority ?? index + 1, "RULE_DISABLED"));
                continue;
            }

            var condition = EvaluateCondition(child.Condition!, trustedFacts);
            if (condition.Failed)
            {
                evaluations.Add(Evaluation(child, policy.Id, child.Priority ?? index + 1, "Failed", "Block",
                    condition.ReasonCode!, condition.Details, condition.UsedFacts));
                return new PolicyEvaluationResult(
                    new RuleDecision("Failed", "Block", condition.ReasonCode!), evaluations, null);
            }

            if (!condition.Matched)
            {
                evaluations.Add(Evaluation(child, policy.Id, child.Priority ?? index + 1, "NotApplicable", "Inform",
                    "CONDITION_NOT_MATCHED", condition.Details, condition.UsedFacts));
                continue;
            }

            evaluations.Add(Evaluation(child, policy.Id, child.Priority ?? index + 1, "Passed", child.Result!.Effect,
                child.Result.ReasonCode, condition.Details, condition.UsedFacts));
            for (var rest = index + 1; rest < children.Length; rest++)
                evaluations.Add(Skipped(children[rest], policy.Id, children[rest].Priority ?? rest + 1, "FIRST_MATCH_SELECTED"));
            return new PolicyEvaluationResult(child.Result, evaluations, child.Id);
        }

        return new PolicyEvaluationResult(policy.DefaultResult!, evaluations, null);
    }

    private static ConditionResult EvaluateCondition(
        ConditionDefinition condition,
        IReadOnlyDictionary<string, TrustedFact> facts)
    {
        if (condition.All is not null)
            return Combine(condition.All.Select(x => EvaluateCondition(x, facts)).ToArray(), all: true);
        if (condition.Any is not null)
            return Combine(condition.Any.Select(x => EvaluateCondition(x, facts)).ToArray(), all: false);

        if (!facts.TryGetValue(condition.Fact!, out var fact))
            return ConditionResult.Failure("UNKNOWN_TRUSTED_FACT",
                new ConditionEvaluationDetail(condition.Fact!, condition.Operator!.Value.ToString(),
                    condition.Value!.Value.GetRawText(), null, false, "UNKNOWN_TRUSTED_FACT"));

        try
        {
            var matched = Compare(fact, condition.Operator!.Value, condition.Value!.Value, condition.Currency);
            return new ConditionResult(matched, false, null,
                [new ConditionEvaluationDetail(fact.Name, condition.Operator.Value.ToString(),
                    condition.Value.Value.GetRawText(), Display(fact), matched)], [fact]);
        }
        catch (RuleConditionException exception)
        {
            return new ConditionResult(false, true, exception.ReasonCode,
                [new ConditionEvaluationDetail(fact.Name, condition.Operator!.Value.ToString(),
                    condition.Value!.Value.GetRawText(), Display(fact), false, exception.ReasonCode)], [fact]);
        }
    }

    private static ConditionResult Combine(IReadOnlyList<ConditionResult> children, bool all)
    {
        var failed = children.FirstOrDefault(x => x.Failed);
        return failed is not null
            ? new ConditionResult(false, true, failed.ReasonCode,
                children.SelectMany(x => x.Details).ToArray(), children.SelectMany(x => x.UsedFacts).Distinct().ToArray())
            : new ConditionResult(all ? children.All(x => x.Matched) : children.Any(x => x.Matched), false, null,
                children.SelectMany(x => x.Details).ToArray(), children.SelectMany(x => x.UsedFacts).Distinct().ToArray());
    }

    private static bool Compare(TrustedFact fact, ConditionOperator op, JsonElement expected, string? currency)
    {
        if (fact.Type == TrustedFactType.Money)
        {
            if (string.IsNullOrWhiteSpace(currency) || !string.Equals(currency, fact.Currency, StringComparison.Ordinal))
                throw new RuleConditionException("CURRENCY_MISMATCH");
            return CompareLong(fact.IntegerValue!.Value, op, expected);
        }
        return fact.Type switch
        {
            TrustedFactType.Integer => CompareLong(fact.IntegerValue!.Value, op, expected),
            TrustedFactType.String => CompareScalar(fact.StringValue!, op, expected, JsonValueKind.String),
            TrustedFactType.Boolean => CompareScalar(fact.BooleanValue!.Value, op, expected,
                fact.BooleanValue.Value ? JsonValueKind.True : JsonValueKind.False),
            _ => throw new RuleConditionException("FACT_TYPE_MISMATCH"),
        };
    }

    private static bool CompareLong(long actual, ConditionOperator op, JsonElement expected)
    {
        if (op is ConditionOperator.In or ConditionOperator.NotIn)
        {
            if (expected.ValueKind != JsonValueKind.Array) throw new RuleConditionException("FACT_TYPE_MISMATCH");
            var found = expected.EnumerateArray().Any(x => x.TryGetInt64(out var value) && value == actual);
            return op == ConditionOperator.In ? found : !found;
        }
        if (!expected.TryGetInt64(out var expectedValue)) throw new RuleConditionException("FACT_TYPE_MISMATCH");
        return op switch
        {
            ConditionOperator.Equals => actual == expectedValue,
            ConditionOperator.NotEquals => actual != expectedValue,
            ConditionOperator.GreaterThan => actual > expectedValue,
            ConditionOperator.GreaterThanOrEqual => actual >= expectedValue,
            ConditionOperator.LessThan => actual < expectedValue,
            ConditionOperator.LessThanOrEqual => actual <= expectedValue,
            _ => throw new RuleConditionException("UNSUPPORTED_OPERATOR_FOR_TYPE"),
        };
    }

    private static bool CompareScalar<T>(T actual, ConditionOperator op, JsonElement expected, JsonValueKind kind)
        where T : notnull
    {
        if (op is ConditionOperator.In or ConditionOperator.NotIn)
        {
            if (expected.ValueKind != JsonValueKind.Array) throw new RuleConditionException("FACT_TYPE_MISMATCH");
            var found = expected.EnumerateArray().Any(x => x.ValueKind == kind && Equals(Read<T>(x), actual));
            return op == ConditionOperator.In ? found : !found;
        }
        if (expected.ValueKind != kind) throw new RuleConditionException("FACT_TYPE_MISMATCH");
        return op switch
        {
            ConditionOperator.Equals => Equals(Read<T>(expected), actual),
            ConditionOperator.NotEquals => !Equals(Read<T>(expected), actual),
            _ => throw new RuleConditionException("UNSUPPORTED_OPERATOR_FOR_TYPE"),
        };
    }

    private static T Read<T>(JsonElement element) => typeof(T) == typeof(string)
        ? (T)(object)element.GetString()!
        : (T)(object)element.GetBoolean();

    private static string Display(TrustedFact fact) => fact.Type switch
    {
        TrustedFactType.String => fact.StringValue!,
        TrustedFactType.Boolean => fact.BooleanValue!.Value.ToString(),
        TrustedFactType.Money => $"{fact.IntegerValue} {fact.Currency} minor units",
        _ => fact.IntegerValue!.Value.ToString(),
    };

    private static RuleEngineEvaluation Evaluation(BusinessRuleDefinition rule, string parentId, int order,
        string status, string effect, string reasonCode, IReadOnlyList<ConditionEvaluationDetail> details,
        IReadOnlyList<TrustedFact> facts) =>
        new(rule.Id, rule.Version, status, effect, reasonCode, parentId, order, details, facts, false, null);

    private static RuleEngineEvaluation Skipped(BusinessRuleDefinition rule, string parentId, int order, string reason) =>
        new(rule.Id, rule.Version, "NotEvaluated", "Inform", reason, parentId, order, [], [], true, reason);

    private sealed record ConditionResult(bool Matched, bool Failed, string? ReasonCode,
        IReadOnlyList<ConditionEvaluationDetail> Details, IReadOnlyList<TrustedFact> UsedFacts)
    {
        public static ConditionResult Failure(string reason, ConditionEvaluationDetail detail) =>
            new(false, true, reason, [detail], []);
    }

    private sealed class RuleConditionException(string reasonCode) : Exception
    {
        public string ReasonCode { get; } = reasonCode;
    }
}

public interface ICodeBackedRuleImplementation
{
    string Key { get; }
}

public sealed class CodeBackedRuleImplementationRegistry
{
    private readonly IReadOnlyDictionary<string, ICodeBackedRuleImplementation> implementations;

    public CodeBackedRuleImplementationRegistry(IEnumerable<ICodeBackedRuleImplementation> implementations)
    {
        this.implementations = implementations.ToDictionary(x => x.Key, StringComparer.Ordinal);
    }

    public ICodeBackedRuleImplementation Resolve(string key) =>
        implementations.TryGetValue(key, out var implementation)
            ? implementation
            : throw new KeyNotFoundException($"No code-backed implementation is registered for '{key}'.");

    public void Validate(IBusinessRuleRegistry registry)
    {
        foreach (var rule in registry.Rules.Where(x => x.Type == BusinessRuleType.CodeBackedRule))
            _ = Resolve(rule.ImplementationKey!);
    }
}

public sealed record ExistingStageRuleImplementation(string Key) : ICodeBackedRuleImplementation;
