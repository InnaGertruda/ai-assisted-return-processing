using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Persistence;
using Xunit;
using Xunit.Abstractions;

namespace ReturnFlow.IntegrationTests;

public sealed class GroqV7PilotValidationTests : IDisposable
{
    private readonly V7CaptureInterpreter _interpreter = V7CaptureInterpreter.Load();
    private readonly ReturnFlowApiFactory _factory;
    private readonly HttpClient _client;
    private readonly ITestOutputHelper _output;

    public GroqV7PilotValidationTests(ITestOutputHelper output)
    {
        _output = output;
        _factory = new ReturnFlowApiFactory(_interpreter);
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task N01_through_N15_authentic_captures_run_through_the_real_pipeline()
    {
        var expectedOutcomes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["N01"] = "Accepted",
            ["N02"] = "Accepted",
            ["N03"] = "Accepted",
            ["N04"] = "ClarificationRequired",
            ["N05"] = "ClarificationRequired",
            ["N06"] = "ClarificationRequired",
            ["N07"] = "CannotProceed",
            ["N08"] = "ClarificationRequired",
            ["N09"] = "ClarificationRequired",
            ["N10"] = "Accepted",
            ["N11"] = "CannotProceed",
            ["N12"] = "Accepted",
            ["N13"] = "ClarificationRequired",
            ["N14"] = "ClarificationRequired",
            ["N15"] = "Accepted",
        };

        var outcomeMismatches = new List<string>();
        foreach (var fixture in _interpreter.Captures.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            string sessionId;
            string orderId;
            if (fixture.ScenarioId == "S11")
            {
                var response = await _client.PostAsJsonAsync(
                    "/api/demo/sessions",
                    new { scenarioId = fixture.ScenarioId });
                response.EnsureSuccessStatusCode();
                var session = (await response.Content.ReadFromJsonAsync<DemoSessionSnapshot>())!;
                sessionId = session.SessionId;
                orderId = session.Order.Id;
            }
            else
            {
                var workspace = await CreateWorkspaceAsync();
                var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == fixture.ScenarioId);
                sessionId = workspace.SessionId;
                orderId = selected.Order.Id;
            }

            var trace = await RunAsync(
                sessionId,
                orderId,
                $"v7-matrix-{fixture.Id.ToLowerInvariant()}",
                fixture.Message);

            _output.WriteLine(
                $"{fixture.Id}: {trace.FinalOutcome} / {trace.CommitStatus} / " +
                string.Join(",", trace.Stages.Select(x => $"{x.Stage}:{x.Status}")));
            if (!string.Equals(expectedOutcomes[fixture.Id], trace.FinalOutcome, StringComparison.Ordinal))
            {
                outcomeMismatches.Add(
                    $"{fixture.Id}: expected {expectedOutcomes[fixture.Id]}, actual {trace.FinalOutcome}; " +
                    $"grounding={string.Join(',', trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes)}");
            }
            Assert.Equal(AiContractVersions.RecordedMode, trace.Mode);
            Assert.Equal("live-return-intent-v7", trace.PromptVersion);
            Assert.Equal(fixture.RawAssistantOutput, trace.OriginalLlmResponse);
            Assert.DoesNotContain(trace.Stages, x => x.Status == "Failed" && x.Stage == "ModelInterpretation");
        }

        Assert.True(outcomeMismatches.Count == 0, string.Join(Environment.NewLine, outcomeMismatches));
    }

    [Fact]
    public async Task N03_v7_whole_order_is_grounded_and_evaluated_across_all_s01_lines()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");

        var trace = await RunAsync(workspace.SessionId, selected.Order.Id, "v7-n03", "I want to return the whole order.");

        Assert.Equal(AiContractVersions.RecordedMode, trace.Mode);
        Assert.Equal("live-return-intent-v7", trace.PromptVersion);
        Assert.Equal(_interpreter.Capture("N03").RawAssistantOutput, trace.OriginalLlmResponse);
        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Equal("Committed", trace.CommitStatus);
        Assert.Contains("WHOLE_ORDER_SCOPE_RESOLVED", trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Equal(3, trace.ItemDecisions.Count);
        Assert.Contains(trace.ItemDecisions, x => x.LineType == "ShippingCharge" && x.Status == "ExcludedNonReturnable");
        Assert.Equal("Failed", RuleEvaluation(trace, "BusinessValidation", "BR-RET-012").Status);

        var lampOutcome = Assert.Single(trace.OrderItems, x => x.ProductName == "Arc floor lamp");
        Assert.Equal(1, lampOutcome.PreviouslyReservedQuantity);
        Assert.Equal(2, lampOutcome.NewlyAllocatedQuantity);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ReturnFlowDbContext>();
        var committedItems = await db.ReturnItems.AsNoTracking()
            .Where(x => x.ReturnCaseId == trace.CreatedReturnCaseId)
            .ToArrayAsync();
        var orderItems = await db.OrderItems.AsNoTracking()
            .Where(x => x.OrderId == selected.Order.Id)
            .ToArrayAsync();

        Assert.Equal(2, committedItems.Length);
        Assert.DoesNotContain(committedItems, x =>
            orderItems.Single(i => i.Id == x.OrderItemId).LineType.ToString() == "ShippingCharge");
        Assert.Equal(2, committedItems.Single(x => orderItems.Single(i => i.Id == x.OrderItemId).ProductCode == "LAMP-ARC").Quantity);
        Assert.Equal(1, committedItems.Single(x => orderItems.Single(i => i.Id == x.OrderItemId).ProductCode == "MAT-WOOL").Quantity);
    }

    [Fact]
    public async Task N07_shipping_only_remains_uncommitted_and_creates_no_return_item()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");
        var beforeCases = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

        var trace = await RunAsync(workspace.SessionId, selected.Order.Id, "v7-n07", "I want to return the shipment charge.");
        var afterCases = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

        Assert.Equal(_interpreter.Capture("N07").RawAssistantOutput, trace.OriginalLlmResponse);
        Assert.Equal("CannotProceed", trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Null(trace.CreatedReturnCaseId);
        Assert.Equal(beforeCases.Length, afterCases.Length);
        Assert.Equal("Failed", RuleEvaluation(trace, "BusinessValidation", "BR-RET-012").Status);
        Assert.Single(trace.ItemDecisions, x => x.LineType == "ShippingCharge" && x.CommittedQuantity == 0);
    }

    [Fact]
    public async Task N12_selected_items_commit_product_exclude_shipping_and_do_not_expand_to_whole_order()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");

        var trace = await RunAsync(workspace.SessionId, selected.Order.Id, "v7-n12", "Return one lamp and the original shipping charge.");

        Assert.Equal(_interpreter.Capture("N12").RawAssistantOutput, trace.OriginalLlmResponse);
        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Equal("Committed", trace.CommitStatus);
        Assert.Equal(2, trace.ItemDecisions.Count);
        Assert.Single(trace.ItemDecisions, x => x.LineType == "Product" && x.CommittedQuantity == 1);
        var shipping = Assert.Single(trace.ItemDecisions, x => x.LineType == "ShippingCharge");
        Assert.Equal("ExcludedNonReturnable", shipping.Status);
        Assert.Equal(0, shipping.CommittedQuantity);
        Assert.Equal("BR-RET-012", Assert.Single(shipping.RuleEvaluations).RuleId);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ReturnFlowDbContext>();
        var committedItems = await db.ReturnItems.AsNoTracking()
            .Where(x => x.ReturnCaseId == trace.CreatedReturnCaseId)
            .ToArrayAsync();
        var orderItems = await db.OrderItems.AsNoTracking()
            .Where(x => x.OrderId == selected.Order.Id)
            .ToArrayAsync();

        Assert.Single(committedItems);
        Assert.DoesNotContain(committedItems, x =>
            orderItems.Single(i => i.Id == x.OrderItemId).LineType.ToString() == "ShippingCharge");
    }

    [Fact]
    public async Task Whole_order_with_no_remaining_eligible_products_creates_no_empty_return_case()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");

        var first = await RunAsync(workspace.SessionId, selected.Order.Id, "v7-n03-first", "I want to return the whole order.");
        Assert.Equal("Accepted", first.FinalOutcome);

        var casesBefore = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);
        var second = await RunAsync(workspace.SessionId, selected.Order.Id, "v7-n03-second", "I want to return the whole order.");
        var casesAfter = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

        Assert.Equal("CannotProceed", second.FinalOutcome);
        Assert.Equal("Not committed", second.CommitStatus);
        Assert.Null(second.CreatedReturnCaseId);
        Assert.Equal(casesBefore.Length, casesAfter.Length);
        Assert.Contains(second.ItemDecisions, x => x.LineType == "ShippingCharge" && x.Status == "ExcludedNonReturnable");
        Assert.Contains(second.ItemDecisions, x => x.LineType == "Product" && x.Status == "RejectedInsufficientCapacity");
    }

    [Fact]
    public async Task Failed_whole_order_grounding_blocks_execution()
    {
        using var factory = new ReturnFlowApiFactory(new InvalidWholeOrderInterpreter());
        using var client = factory.CreateClient();
        var workspace = (await (await client.PostAsync("/api/demo/order-sessions", content: null))
            .Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
        var selected = workspace.Orders.Single(x => x.EvaluationScenarioId == "S01");
        var beforeCases = (await client.GetFromJsonAsync<DemoReturnCaseSummary[]>(
            $"/api/demo/sessions/{workspace.SessionId}/return-cases") ?? [])
            .Where(x => x.OrderId == selected.Order.Id)
            .ToArray();

        var trace = await RunAsync(client, workspace.SessionId, selected.Order.Id,
            "v7-n03-unsafe", "I want to return the whole order.");
        var afterCases = (await client.GetFromJsonAsync<DemoReturnCaseSummary[]>(
            $"/api/demo/sessions/{workspace.SessionId}/return-cases") ?? [])
            .Where(x => x.OrderId == selected.Order.Id)
            .ToArray();

        Assert.Equal("ClarificationRequired", trace.FinalOutcome);
        Assert.Contains("WHOLE_ORDER_SCOPE_UNSUPPORTED",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Equal(beforeCases.Length, afterCases.Length);
        Assert.Equal("Skipped", trace.Stages.Single(x => x.Stage == "Commit").Status);
    }

    private async Task<DemoOrderWorkspaceSnapshot> CreateWorkspaceAsync() =>
        (await (await _client.PostAsync("/api/demo/order-sessions", content: null))
            .Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;

    private async Task<AiExecutionTrace> RunAsync(
        string sessionId,
        string orderId,
        string submissionKey,
        string message) =>
        await RunAsync(_client, sessionId, orderId, submissionKey, message);

    private static async Task<AiExecutionTrace> RunAsync(
        HttpClient client,
        string sessionId,
        string orderId,
        string submissionKey,
        string message)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/demo/sessions/{sessionId}/ai-runs",
            new
            {
                selectedOrderId = orderId,
                submissionKey,
                message,
            });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AiExecutionTrace>())!;
    }

    private async Task<DemoReturnCaseSummary[]> GetCasesForOrderAsync(string sessionId, string orderId) =>
        (await _client.GetFromJsonAsync<DemoReturnCaseSummary[]>(
            $"/api/demo/sessions/{sessionId}/return-cases"))!
        .Where(x => x.OrderId == orderId)
        .ToArray();

    private static BusinessRuleEvaluation RuleEvaluation(
        AiExecutionTrace trace,
        string stage,
        string ruleId) => trace.Stages.Single(x => x.Stage == stage)
        .RuleEvaluations.Single(x => x.RuleId == ruleId);

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private sealed class InvalidWholeOrderInterpreter : IReturnIntentInterpreter
    {
        private const string Output =
            "{\"schemaVersion\":\"1.1\",\"intent\":\"CreateReturn\",\"items\":[],\"ambiguityIssues\":[{\"kind\":\"WholeOrderReference\",\"evidenceQuote\":\"entire purchase\"}],\"requiresClarification\":false}";

        public Task<InterpreterResult> InterpretAsync(InterpreterRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new InterpreterResult(true, Output, null, "live-return-intent-v7", AiContractVersions.RecordedMode)
            {
                OriginalOutput = Output,
                ResponseSource = "Test-only invalid whole-order grounding fixture",
            });
        }
    }

    private sealed class V7CaptureInterpreter(IReadOnlyDictionary<string, CaptureFixture> fixtures)
        : IReturnIntentInterpreter
    {
        private static readonly Regex Placeholder = new(
            "\\{\\{item:(?<code>[A-Z0-9-]+)\\}\\}",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public CaptureFixture Capture(string id) => fixtures[id];
        public IReadOnlyCollection<CaptureFixture> Captures => fixtures.Values.ToArray();

        public Task<InterpreterResult> InterpretAsync(InterpreterRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fixture = fixtures.Values.SingleOrDefault(x =>
                x.ScenarioId == request.ScenarioId
                && string.Equals(x.Message, request.Message, StringComparison.Ordinal));
            if (fixture is null)
            {
                return Task.FromResult(new InterpreterResult(
                    false,
                    null,
                    "V7_CAPTURE_RESPONSE_NOT_CONFIGURED",
                    "live-return-intent-v7",
                    AiContractVersions.RecordedMode));
            }

            var output = fixture.NormalizedResponse.DeepClone();
            if (output["items"] is JsonArray items)
            {
                foreach (var itemNode in items)
                {
                    var candidate = itemNode?["candidateOrderItemId"]?.GetValue<string?>();
                    if (string.IsNullOrWhiteSpace(candidate))
                    {
                        continue;
                    }

                    var match = Placeholder.Match(candidate);
                    if (!match.Success)
                    {
                        continue;
                    }

                    var productCode = match.Groups["code"].Value;
                    var matches = request.Context.Items.Where(x => x.ProductCode == productCode).ToArray();
                    if (matches.Length != 1)
                    {
                        return Task.FromResult(new InterpreterResult(
                            false,
                            null,
                            "V7_CAPTURE_CONTEXT_MISMATCH",
                            fixture.PromptVersion,
                            AiContractVersions.RecordedMode));
                    }

                    itemNode!["candidateOrderItemId"] = matches[0].Id;
                }
            }

            return Task.FromResult(new InterpreterResult(
                true,
                output.ToJsonString(),
                null,
                fixture.PromptVersion,
                AiContractVersions.RecordedMode)
            {
                OriginalOutput = fixture.RawAssistantOutput,
                ResponseSource = "Authentic Groq v7 capture content (test-only interpreter injection)",
            });
        }

        public static V7CaptureInterpreter Load()
        {
            var root = FindWorkspaceRoot();
            var captureDir = Path.Combine(root, "tools", "ReturnFlow.RecordingGenerator", "out", "captures");
            var stagingPath = Path.Combine(root, "tools", "ReturnFlow.RecordingGenerator", "out", "staging",
                "recorded-groq-return-intent-v7.json");
            var staging = JsonNode.Parse(File.ReadAllText(stagingPath))!.AsObject();
            Assert.Equal("Groq", staging["source"]!.GetValue<string>());
            Assert.Equal("live-return-intent-v7", staging["promptVersion"]!.GetValue<string>());

            var captureFiles = Directory.GetFiles(captureDir, "capture-N*.json");
            var captures = captureFiles
                .Select(LoadCapture)
                .ToDictionary(x => x.Id, StringComparer.Ordinal);
            Assert.Equal(15, captures.Count);

            var stagedFixtures = staging["fixtures"]!.AsArray();
            Assert.Equal(15, stagedFixtures.Count);
            Assert.Equal(15, stagedFixtures.Select(x => x!["id"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(15, stagedFixtures.Select(x => (
                    x!["scenarioId"]!.GetValue<string>(),
                    x["message"]!.GetValue<string>()))
                .Distinct().Count());

            foreach (var stagedFixture in stagedFixtures)
            {
                var id = stagedFixture!["id"]!.GetValue<string>();
                var capture = captures[id];
                Assert.Equal("qwen/qwen3.8-27b", capture.Model);
                Assert.Equal("live-return-intent-v7", capture.PromptVersion);
                Assert.Equal("1.1", capture.SchemaVersion);
                Assert.True(JsonNode.DeepEquals(
                    capture.NormalizedResponse,
                    stagedFixture["response"]));
                _ = JsonNode.Parse(capture.RawAssistantOutput)
                    ?? throw new InvalidOperationException($"Capture '{id}' has invalid raw assistant JSON.");
            }

            return new V7CaptureInterpreter(captures);
        }

        private static CaptureFixture LoadCapture(string path)
        {
            var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            return new CaptureFixture(
                node["fixtureId"]!.GetValue<string>(),
                node["scenarioId"]!.GetValue<string>(),
                node["message"]!.GetValue<string>(),
                node["model"]!.GetValue<string>(),
                node["promptVersion"]!.GetValue<string>(),
                node["schemaVersion"]!.GetValue<string>(),
                node["rawAssistantOutput"]!.GetValue<string>(),
                node["normalizedStoredResponse"]!.DeepClone());
        }

        private static string FindWorkspaceRoot()
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current is not null)
            {
                var candidate = Path.Combine(current.FullName, "ReturnFlow.slnx");
                if (File.Exists(candidate))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }

            throw new InvalidOperationException("Workspace root not found for v7 capture loading.");
        }
    }

    private sealed record CaptureFixture(
        string Id,
        string ScenarioId,
        string Message,
        string Model,
        string PromptVersion,
        string SchemaVersion,
        string RawAssistantOutput,
        JsonNode NormalizedResponse);
}
