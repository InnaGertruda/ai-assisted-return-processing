using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReturnFlow.Application;

public enum BusinessRuleType { DecisionPolicy, DecisionCase, CodeBackedRule }
public enum BusinessRuleStatus { Active, Draft, Retired }
public enum RuleEvaluationStrategy { FirstMatch }
public enum ConditionOperator
{
    Equals, NotEquals, GreaterThan, GreaterThanOrEqual,
    LessThan, LessThanOrEqual, In, NotIn,
}
public enum TrustedFactType { String, Integer, Boolean, Money }

public sealed class BusinessRuleRegistryDocument
{
    public required string SchemaVersion { get; init; }
    public required IReadOnlyList<BusinessRuleDefinition> Rules { get; init; }
}

public sealed class BusinessRuleDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required BusinessRuleType Type { get; init; }
    public required string Version { get; init; }
    public required BusinessRuleStatus Status { get; init; }
    public string? ParentId { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Configurable { get; init; }
    public int? Priority { get; init; }
    public ConditionDefinition? Condition { get; init; }
    public string? ImplementationKey { get; init; }
    public RuleDecision? Result { get; init; }
    public string? Effect { get; init; }
    public required string ReasonCode { get; init; }
    public RuleSourceMetadata? Source { get; init; }
    public IReadOnlyList<string> ChildRuleIds { get; init; } = [];
    public RuleEvaluationStrategy? EvaluationStrategy { get; init; }
    public RuleDecision? DefaultResult { get; init; }
    public RuleDecision? DisabledResult { get; init; }
}

public sealed class ConditionDefinition
{
    public IReadOnlyList<ConditionDefinition>? All { get; init; }
    public IReadOnlyList<ConditionDefinition>? Any { get; init; }
    public string? Fact { get; init; }
    public ConditionOperator? Operator { get; init; }
    public JsonElement? Value { get; init; }
    public string? Currency { get; init; }
}

public sealed record RuleDecision(string Status, string Effect, string ReasonCode);
public sealed record RuleSourceMetadata(string Provenance, string? Reference = null);

public interface IBusinessRuleRegistry
{
    string SchemaVersion { get; }
    IReadOnlyList<BusinessRuleDefinition> Rules { get; }
    BusinessRuleDefinition GetRequired(string id);
    IReadOnlyList<BusinessRuleConfigurationSnapshot> Snapshot(
        IReadOnlyDictionary<string, bool>? enabledOverrides = null);
}

public sealed class BusinessRuleRegistry : IBusinessRuleRegistry
{
    private readonly IReadOnlyDictionary<string, BusinessRuleDefinition> byId;

    private BusinessRuleRegistry(BusinessRuleRegistryDocument document)
    {
        SchemaVersion = document.SchemaVersion;
        Rules = document.Rules;
        byId = Rules.ToDictionary(x => x.Id, StringComparer.Ordinal);
    }

    public string SchemaVersion { get; }
    public IReadOnlyList<BusinessRuleDefinition> Rules { get; }

    public BusinessRuleDefinition GetRequired(string id) =>
        byId.TryGetValue(id, out var definition)
            ? definition
            : throw new KeyNotFoundException($"Business rule '{id}' is not registered.");

    public IReadOnlyList<BusinessRuleConfigurationSnapshot> Snapshot(
        IReadOnlyDictionary<string, bool>? enabledOverrides = null) =>
        Rules.OrderBy(x => x.Id, StringComparer.Ordinal).Select(rule =>
        {
            var configuredEnabled = enabledOverrides?.TryGetValue(rule.Id, out var enabled) == true
                ? enabled : rule.Enabled;
            var parentEnabled = rule.ParentId is null
                || (enabledOverrides?.TryGetValue(rule.ParentId, out var parentOverride) == true
                    ? parentOverride
                    : GetRequired(rule.ParentId).Enabled);
            return new BusinessRuleConfigurationSnapshot(
                rule.Id,
                rule.Version,
                configuredEnabled && parentEnabled,
                rule.Type.ToString(),
                rule.ParentId,
                rule.Priority,
                rule.ImplementationKey,
                rule.Configurable)
            {
                ConfiguredEnabled = configuredEnabled,
                EffectiveEnabled = configuredEnabled && parentEnabled,
            };
        }).ToArray();

    public static BusinessRuleRegistry Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        BusinessRuleRegistryDocument document;
        try
        {
            document = JsonSerializer.Deserialize<BusinessRuleRegistryDocument>(json, JsonOptions)
                ?? throw new BusinessRuleRegistryValidationException("Registry JSON is empty.");
        }
        catch (JsonException exception)
        {
            throw new BusinessRuleRegistryValidationException(
                $"Registry JSON is invalid: {exception.Message}", exception);
        }

        Validate(document);
        return new BusinessRuleRegistry(document);
    }

    public static BusinessRuleRegistry LoadDefault()
    {
        var assembly = typeof(BusinessRuleRegistry).Assembly;
        var resourceName = assembly.GetManifestResourceNames().Single(name =>
            name.EndsWith("BusinessRules.returnflow-business-rules.v1.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("Embedded business-rule registry was not found.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private static void Validate(BusinessRuleRegistryDocument document)
    {
        if (document.SchemaVersion != "1.0")
            throw Invalid("Unsupported registry schemaVersion.");
        if (document.Rules.Count == 0)
            throw Invalid("Registry must contain at least one rule.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in document.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id) || !ids.Add(rule.Id))
                throw Invalid($"Rule ID '{rule.Id}' is missing or duplicated.");
            if (string.IsNullOrWhiteSpace(rule.Name) || string.IsNullOrWhiteSpace(rule.Description)
                || string.IsNullOrWhiteSpace(rule.Version) || string.IsNullOrWhiteSpace(rule.ReasonCode))
                throw Invalid($"Rule '{rule.Id}' is missing required metadata.");

            switch (rule.Type)
            {
                case BusinessRuleType.DecisionPolicy when
                    rule.EvaluationStrategy is null || rule.DefaultResult is null || rule.DisabledResult is null:
                    throw Invalid($"DecisionPolicy '{rule.Id}' requires strategy, defaultResult and disabledResult.");
                case BusinessRuleType.DecisionCase when
                    rule.ParentId is null || rule.Priority is null || rule.Condition is null || rule.Result is null:
                    throw Invalid($"DecisionCase '{rule.Id}' requires parentId, priority, condition and result.");
                case BusinessRuleType.CodeBackedRule when string.IsNullOrWhiteSpace(rule.ImplementationKey):
                    throw Invalid($"CodeBackedRule '{rule.Id}' requires implementationKey.");
            }

            if (rule.Condition is not null) ValidateCondition(rule.Id, rule.Condition);
        }

        foreach (var policy in document.Rules.Where(x => x.Type == BusinessRuleType.DecisionPolicy))
        {
            var priorities = new HashSet<int>();
            foreach (var childId in policy.ChildRuleIds)
            {
                var child = document.Rules.SingleOrDefault(x => x.Id == childId)
                    ?? throw Invalid($"Policy '{policy.Id}' references unknown child '{childId}'.");
                if (child.Type != BusinessRuleType.DecisionCase || child.ParentId != policy.Id)
                    throw Invalid($"Rule '{childId}' is not a DecisionCase child of '{policy.Id}'.");
                if (!priorities.Add(child.Priority!.Value))
                    throw Invalid($"Policy '{policy.Id}' has duplicate child priority {child.Priority}.");
            }
        }
    }

    private static void ValidateCondition(string ruleId, ConditionDefinition condition)
    {
        var forms = (condition.All is not null ? 1 : 0) + (condition.Any is not null ? 1 : 0)
            + (condition.Fact is not null || condition.Operator is not null || condition.Value is not null ? 1 : 0);
        if (forms != 1) throw Invalid($"Rule '{ruleId}' contains a malformed condition.");
        if (condition.All is not null)
        {
            if (condition.All.Count == 0) throw Invalid($"Rule '{ruleId}' contains an empty all group.");
            foreach (var child in condition.All) ValidateCondition(ruleId, child);
        }
        else if (condition.Any is not null)
        {
            if (condition.Any.Count == 0) throw Invalid($"Rule '{ruleId}' contains an empty any group.");
            foreach (var child in condition.Any) ValidateCondition(ruleId, child);
        }
        else if (string.IsNullOrWhiteSpace(condition.Fact)
            || condition.Operator is null || condition.Value is null)
        {
            throw Invalid($"Rule '{ruleId}' contains an incomplete leaf condition.");
        }
    }

    private static BusinessRuleRegistryValidationException Invalid(string message) => new(message);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };
}

public sealed class BusinessRuleRegistryValidationException : Exception
{
    public BusinessRuleRegistryValidationException(string message) : base(message) { }
    public BusinessRuleRegistryValidationException(string message, Exception inner) : base(message, inner) { }
}

public sealed record BusinessRuleConfigurationSnapshot(
    string RuleId,
    string RuleVersion,
    bool Enabled,
    string Type,
    string? ParentPolicyId,
    int? Priority,
    string? ImplementationKey,
    bool Configurable = false)
{
    public bool ConfiguredEnabled { get; init; } = Enabled;
    public bool EffectiveEnabled { get; init; } = Enabled;
}
