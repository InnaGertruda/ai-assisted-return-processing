using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using ReturnFlow.Application;
using ReturnFlow.Domain;
using ReturnFlow.Infrastructure.DemoData;

namespace ReturnFlow.RecordingGenerator;

public static class RecordingGeneratorSupport
{
    public static ReplayFixtureData? CreateCaptureFixture(
        string sessionId,
        string scenarioId,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        var orderFirst = TryCreateOrderFirstScenarioFixture(sessionId, scenarioId, createdAt, expiresAt);
        return orderFirst ?? ReplayScenarioFixtures.Create(sessionId, scenarioId, createdAt, expiresAt);
    }

    public static ReturnInterpretationContext BuildInterpretationContext(ReplayFixtureData fixture)
    {
        var summaries = fixture.OrderItems.Select(item =>
        {
            var matchingReturns = fixture.ReturnItems.Where(x => x.OrderItemId == item.Id).ToArray();
            var capacity = ReturnCapacity.Calculate(item.PurchasedQuantity,
                matchingReturns.Select(x => (x.State, x.Quantity)));
            return new DemoOrderItemSummary(
                item.Id,
                item.ProductCode,
                item.ProductName,
                capacity.PurchasedQuantity,
                capacity.ActiveAllocatedQuantity,
                capacity.CompletedConsumedQuantity,
                item.LineType == OrderLineType.Product ? capacity.AvailableQuantity : 0,
                matchingReturns.Select(x => x.ReturnCaseId).Distinct().Order().ToArray(),
                item.LineType.ToString(),
                item.OriginalChargeMinorUnits,
                item.LineType == OrderLineType.Product ? "Returnable" : "NotReturnable",
                item.OriginalPaidUnitPriceMinorUnits,
                item.CurrencyCode,
                checked(item.PurchasedQuantity * item.OriginalPaidUnitPriceMinorUnits));
        }).ToArray();

        return new ReturnInterpretationContext(
            fixture.Session.Id,
            fixture.Order.ReplayScenarioId,
            fixture.Order.Id,
            summaries,
            fixture.Order.ShipmentChargeMinorUnits,
            fixture.Order.CurrencyCode);
    }

    public static object BuildTrustedOrderContext(ReturnInterpretationContext context) => context.Items.Select(item => new
    {
        orderItemId = item.Id,
        item.ProductCode,
        item.ProductName,
        lineType = item.LineType,
        returnEligibility = item.ReturnEligibility,
        originalChargeMinorUnits = item.OriginalChargeMinorUnits,
        item.PurchasedQuantity,
        item.AvailableQuantity,
        existingReturnCaseIds = item.RelatedReturnCaseIds,
    });

    public static object BuildProviderRequest(string modelId, string message, object trustedContext, string systemInstructions) => new
    {
        model = modelId,
        messages = new object[]
        {
            new { role = "system", content = systemInstructions },
            new
            {
                role = "user",
                content = JsonSerializer.Serialize(new
                {
                    customerMessage = message,
                    trustedOrderContext = trustedContext,
                }),
            },
        },
        response_format = new
        {
            type = "json_schema",
            json_schema = new
            {
                name = "return_intent_proposal_v1_1",
                strict = true,
                schema = ProposalSchema(),
            },
        },
        max_completion_tokens = 1_024,
        temperature = 0.1,
        reasoning_effort = "low",
        include_reasoning = false,
        stream = false,
    };

    public static string NormalizeByProductCodePlaceholders(string rawContent, ReturnInterpretationContext context, JsonSerializerOptions jsonOptions)
    {
        var node = JsonNode.Parse(rawContent)?.AsObject()
            ?? throw new InvalidOperationException("Assistant output is not valid JSON object.");
        var idToCode = context.Items.ToDictionary(x => x.Id, x => x.ProductCode, StringComparer.Ordinal);
        var items = node["items"]?.AsArray()
            ?? throw new InvalidOperationException("Assistant output is missing 'items'.");

        foreach (var item in items)
        {
            var candidateNode = item?["candidateOrderItemId"];
            var candidate = candidateNode?.GetValue<string>();
            if (candidate is null)
            {
                continue;
            }

            if (idToCode.TryGetValue(candidate, out var productCode))
            {
                item!["candidateOrderItemId"] = $"{{{{item:{productCode}}}}}";
            }
        }

        return node.ToJsonString(jsonOptions);
    }

    public static object BuildSanitizedContext(ReplayFixtureData fixture, ReturnInterpretationContext context) => new
    {
        fixture.Session.ScenarioId,
        orderDisplayNumber = fixture.Order.DisplayNumber,
        context.ShipmentChargeMinorUnits,
        context.CurrencyCode,
        items = context.Items.Select(item => new
        {
            item.ProductCode,
            item.ProductName,
            item.LineType,
            item.PurchasedQuantity,
            item.AvailableQuantity,
            existingReturnCaseCount = item.RelatedReturnCaseIds.Count,
        }).ToArray(),
    };

    public static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    internal static CatalogEnvelope ResolveTargetCatalog(CliOptions options, CatalogEnvelope runtimeCatalog)
    {
        if (string.IsNullOrWhiteSpace(options.StagingCatalogPath))
        {
            if (!string.Equals(runtimeCatalog.PromptVersion, options.PromptVersion, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Prompt version mismatch: runtime catalog={runtimeCatalog.PromptVersion}, capture={options.PromptVersion}. " +
                    "Use --staging-catalog-path to prepare an independent v7 catalog.");
            }

            return runtimeCatalog;
        }

        var stagingPath = Path.GetFullPath(options.StagingCatalogPath);
        if (!File.Exists(stagingPath))
        {
            var raw = new JsonObject
            {
                ["fixtureVersion"] = "1.0",
                ["capturedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd"),
                ["source"] = "Groq",
                ["promptVersion"] = options.PromptVersion,
                ["normalization"] = "Session-specific OrderItem IDs are replaced with product-code placeholders after capture. Raw assistant output is preserved separately in capture artifacts.",
                ["fixtures"] = new JsonArray(),
            };

            return new CatalogEnvelope(raw, options.PromptVersion, []);
        }

        var stagingCatalog = LoadCatalog(stagingPath);
        if (!string.Equals(stagingCatalog.PromptVersion, options.PromptVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Prompt version mismatch in staging catalog: catalog={stagingCatalog.PromptVersion}, capture={options.PromptVersion}.");
        }

        return stagingCatalog;
    }

    public static void ValidateContextForCapture(ReturnInterpretationContext context)
    {
        if (context.Items.All(x => !string.Equals(x.LineType, nameof(OrderLineType.ShippingCharge), StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Trusted order context is missing shipping OrderItem.");
        }

        var duplicateCodes = context.Items
            .GroupBy(x => x.ProductCode, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicateCodes.Length > 0)
        {
            throw new InvalidOperationException(
                $"Trusted order context contains duplicate product codes and placeholder mapping would be unstable: {string.Join(", ", duplicateCodes)}");
        }
    }

    public static void ValidateNormalizedResponseReferences(string normalizedResponse, ReturnInterpretationContext context)
    {
        var knownCodes = context.Items.Select(x => x.ProductCode).ToHashSet(StringComparer.Ordinal);
        var matches = Regex.Matches(normalizedResponse, "\\{\\{item:(?<code>[A-Z0-9-]+)\\}\\}");
        foreach (Match match in matches)
        {
            var code = match.Groups["code"].Value;
            if (!knownCodes.Contains(code))
            {
                throw new InvalidOperationException($"Normalized response references unknown placeholder product code '{code}'.");
            }
        }
    }

    internal static void ValidateCatalogIntegrity(CatalogEnvelope catalog, string label, DateTimeOffset now)
    {
        var duplicateIds = catalog.Fixtures
            .GroupBy(x => x.Id, StringComparer.Ordinal)
            .Where(x => !string.IsNullOrWhiteSpace(x.Key) && x.Count() > 1)
            .Select(x => x.Key)
            .ToArray();
        if (duplicateIds.Length > 0)
        {
            throw new InvalidOperationException($"{label} contains duplicate fixture IDs: {string.Join(", ", duplicateIds)}");
        }

        var duplicateKeys = catalog.Fixtures
            .GroupBy(x => (x.ScenarioId, x.Message))
            .Where(x => !string.IsNullOrWhiteSpace(x.Key.ScenarioId)
                        && !string.IsNullOrWhiteSpace(x.Key.Message)
                        && x.Count() > 1)
            .Select(x => $"({x.Key.ScenarioId}, {x.Key.Message})")
            .ToArray();
        if (duplicateKeys.Length > 0)
        {
            throw new InvalidOperationException($"{label} contains duplicate (ScenarioId, Message) keys: {string.Join("; ", duplicateKeys)}");
        }

        foreach (var fixture in catalog.Fixtures.Where(x => x.Response is not null))
        {
            var fixtureContext = CreateCaptureFixture("catalog-validation", fixture.ScenarioId, now, now.AddHours(2));
            if (fixtureContext is null)
            {
                throw new InvalidOperationException($"{label} fixture '{fixture.Id}' references unknown scenario '{fixture.ScenarioId}'.");
            }

            var context = BuildInterpretationContext(fixtureContext);
            ValidateContextForCapture(context);
            var responseText = fixture.Response!.ToJsonString();
            ValidateNormalizedResponseReferences(responseText, context);
        }
    }

    internal static CatalogEnvelope LoadCatalog(string catalogPath)
    {
        var fullPath = Path.GetFullPath(catalogPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Catalog file was not found.", fullPath);
        }

        var raw = JsonNode.Parse(File.ReadAllText(fullPath))?.AsObject()
            ?? throw new InvalidOperationException("Catalog file is not valid JSON object.");
        var fixtures = raw["fixtures"]?.AsArray()
            ?? throw new InvalidOperationException("Catalog is missing fixtures array.");

        var entries = fixtures.Select(fixture => new CatalogFixture(
            fixture?["id"]?.GetValue<string>() ?? string.Empty,
            fixture?["scenarioId"]?.GetValue<string>() ?? string.Empty,
            fixture?["message"]?.GetValue<string>() ?? string.Empty,
            fixture?["response"]?.DeepClone())).ToArray();

        return new CatalogEnvelope(
            raw,
            raw["promptVersion"]?.GetValue<string>() ?? string.Empty,
            entries);
    }

    internal static JsonObject BuildProposedCatalog(JsonObject existing, CliOptions options, string normalizedResponse, DateTimeOffset capturedAt)
    {
        var proposal = (JsonObject)existing.DeepClone();
        proposal["capturedAt"] = capturedAt.ToString("yyyy-MM-dd");
        var fixtures = proposal["fixtures"]!.AsArray();
        fixtures.Add(new JsonObject
        {
            ["id"] = options.FixtureId,
            ["scenarioId"] = options.ScenarioId,
            ["label"] = options.Label,
            ["message"] = options.Message,
            ["response"] = JsonNode.Parse(normalizedResponse),
        });
        return proposal;
    }

    private static ReplayFixtureData? TryCreateOrderFirstScenarioFixture(
        string sessionId,
        string scenarioId,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        var fixture = OrderFirstDemoFixtures.Create(sessionId, createdAt, expiresAt);
        var order = fixture.Orders.SingleOrDefault(x => string.Equals(x.ReplayScenarioId, scenarioId, StringComparison.Ordinal));
        if (order is null)
        {
            return null;
        }

        var orderItems = fixture.OrderItems
            .Where(x => x.OrderId == order.Id)
            .OrderBy(x => x.Id)
            .ToArray();
        var submissions = fixture.Submissions
            .Where(x => x.OrderId == order.Id)
            .OrderBy(x => x.ReceivedAt)
            .ToArray();
        var returnCases = fixture.ReturnCases
            .Where(x => x.OrderId == order.Id)
            .OrderBy(x => x.CreatedAt)
            .ToArray();
        var returnCaseIds = returnCases.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var returnItems = fixture.ReturnItems
            .Where(x => returnCaseIds.Contains(x.ReturnCaseId))
            .OrderBy(x => x.Id)
            .ToArray();

        return new ReplayFixtureData(
            new DemoSession(sessionId, scenarioId, createdAt, expiresAt),
            order,
            orderItems,
            submissions,
            returnCases,
            returnItems);
    }

    private static object ProposalSchema() => new
    {
        type = "object",
        additionalProperties = false,
        properties = new Dictionary<string, object>
        {
            ["schemaVersion"] = new { type = "string", @enum = new[] { AiContractVersions.Schema } },
            ["intent"] = new { type = "string", @enum = Enum.GetNames<ReturnIntent>() },
            ["items"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    properties = new Dictionary<string, object>
                    {
                        ["candidateOrderItemId"] = new { type = new[] { "string", "null" } },
                        ["productMention"] = new { type = new[] { "string", "null" } },
                        ["requestedQuantity"] = new { type = new[] { "integer", "null" } },
                        ["reason"] = new { type = "string", @enum = Enum.GetNames<ReturnReason>() },
                        ["evidenceQuotes"] = new { type = "array", items = new { type = "string" } },
                    },
                    required = new[]
                    {
                        "candidateOrderItemId", "productMention", "requestedQuantity", "reason", "evidenceQuotes",
                    },
                },
            },
            ["ambiguityIssues"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    properties = new Dictionary<string, object>
                    {
                        ["kind"] = new { type = "string", @enum = Enum.GetNames<AmbiguityKind>() },
                        ["evidenceQuote"] = new { type = "string" },
                    },
                    required = new[] { "kind", "evidenceQuote" },
                },
            },
            ["requiresClarification"] = new { type = "boolean" },
        },
        required = new[] { "schemaVersion", "intent", "items", "ambiguityIssues", "requiresClarification" },
    };
}
