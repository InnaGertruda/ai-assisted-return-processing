using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Persistence;
using Xunit;

namespace ReturnFlow.IntegrationTests;

public sealed class OrderFirstExperienceApiTests : IClassFixture<ReturnFlowApiFactory>
{
    private readonly HttpClient _client;
    private readonly ReturnFlowApiFactory _factory;

    public OrderFirstExperienceApiTests(ReturnFlowApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Repeated_independent_requests_change_authoritative_capacity_then_fail_closed()
    {
        var workspace = await CreateWorkspaceAsync();
        Assert.Equal(8, workspace.Orders.Count);
        var selected = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041");
        Assert.Equal(2, selected.Order.Items.Single(x => x.ProductCode == "LAMP-ARC").AvailableQuantity);
        Assert.NotEmpty(selected.MessageExamples);
        Assert.Equal(1499, selected.Order.ShipmentChargeMinorUnits);
        Assert.Equal("PLN", selected.Order.CurrencyCode);
        var shippingLine = Assert.Single(selected.Order.Items, x => x.LineType == "ShippingCharge");
        Assert.Equal("NotReturnable", shippingLine.ReturnEligibility);
        Assert.Equal(1499, shippingLine.OriginalChargeMinorUnits);
        Assert.Equal(0, shippingLine.AvailableQuantity);

        var first = await RunAsync(workspace.SessionId, selected.Order.Id, "ux-first", ExactS01Message);
        var afterFirst = await GetOrderAsync(workspace.SessionId, selected.Order.Id);
        var second = await RunAsync(workspace.SessionId, selected.Order.Id, "ux-second", ExactS01Message);
        var afterSecond = await GetOrderAsync(workspace.SessionId, selected.Order.Id);
        var beforeRejectedCases = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);
        var rejected = await RunAsync(workspace.SessionId, selected.Order.Id, "ux-third", ExactS01Message);
        var afterRejectedCases = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

        Assert.Equal("Accepted", first.FinalOutcome);
        Assert.Equal(3, first.OrderItems.Count);
        Assert.Equal("NotRequested", Assert.Single(first.OrderItems,
            x => x.ProductName == "Wool desk mat").CurrentRequestStatus);
        Assert.Equal(0, Assert.Single(first.OrderItems,
            x => x.ProductName == "Wool desk mat").NewlyAllocatedQuantity);
        Assert.Equal("Passed", RuleEvaluation(first, "BusinessValidation", "BR-RET-004").Status);
        Assert.Equal(1, afterFirst.Items.Single(x => x.ProductCode == "LAMP-ARC").AvailableQuantity);
        Assert.Equal(selected.Order.ShipmentChargeMinorUnits, afterFirst.ShipmentChargeMinorUnits);
        Assert.Equal(selected.Order.CurrencyCode, afterFirst.CurrencyCode);
        Assert.Equal("Accepted", second.FinalOutcome);
        Assert.Equal("Passed", RuleEvaluation(second, "BusinessValidation", "BR-RET-004").Status);
        Assert.Equal(0, afterSecond.Items.Single(x => x.ProductCode == "LAMP-ARC").AvailableQuantity);
        Assert.Equal(selected.Order.ShipmentChargeMinorUnits, afterSecond.ShipmentChargeMinorUnits);
        Assert.Equal("CannotProceed", rejected.FinalOutcome);
        Assert.Equal("Failed", RuleEvaluation(rejected, "BusinessValidation", "BR-RET-004").Status);
        Assert.Contains(RuleEvaluation(rejected, "BusinessValidation", "BR-RET-004").SafeFacts,
            x => x.Kind == "availableQuantity" && x.Value == "0");
        Assert.Contains(rejected.Stages, x =>
            x.Stage == "BusinessValidation"
            && x.ReasonCodes.Contains("QUANTITY_EXCEEDS_AVAILABLE"));
        Assert.Equal("RejectedInsufficientCapacity",
            Assert.Single(rejected.ItemDecisions).Status);
        Assert.Equal(beforeRejectedCases.Length, afterRejectedCases.Length);
    }

    [Fact]
    public async Task Whole_order_message_example_returns_available_products_but_not_shipment_charge()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041");
        var example = Assert.Single(selected.MessageExamples,
            x => x.Message == "I want to return the whole order.");

        var trace = await RunAsync(workspace.SessionId, selected.Order.Id, "ux-whole-order", example.Message);
        var after = await GetOrderAsync(workspace.SessionId, selected.Order.Id);
        var createdCase = Assert.Single(await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id),
            x => x.Id == trace.CreatedReturnCaseId);

        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Equal("Committed", trace.CommitStatus);
        Assert.Contains("WHOLE_ORDER_SCOPE_RESOLVED",
            trace.Stages.Single(x => x.Stage == "GroundingVerification").ReasonCodes);
        Assert.Equal(2, createdCase.Items.Count);
        Assert.Equal(3, createdCase.Items.Sum(x => x.Quantity));
        Assert.All(after.Items, x => Assert.Equal(0, x.AvailableQuantity));
        Assert.Equal(selected.Order.ShipmentChargeMinorUnits, after.ShipmentChargeMinorUnits);
    }

    [Fact]
    public async Task Shipment_message_example_is_rejected_by_demo_rule_without_creating_a_case()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041");
        var example = Assert.Single(selected.MessageExamples,
            x => x.Message == "I want to return the shipment charge.");
        var casesBefore = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

        var trace = await RunAsync(workspace.SessionId, selected.Order.Id,
            "ux-shipment-rejected", example.Message);
        var casesAfter = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

        Assert.Equal("CannotProceed", trace.FinalOutcome);
        Assert.Equal("Not committed", trace.CommitStatus);
        Assert.Null(trace.CreatedReturnCaseId);
        Assert.Equal(casesBefore.Length, casesAfter.Length);
        Assert.Equal("Passed", trace.Stages.Single(x => x.Stage == "GroundingVerification").Status);
        Assert.Equal("Failed", RuleEvaluation(trace, "BusinessValidation", "BR-RET-012").Status);
        Assert.Contains("SHIPMENT_CHARGE_NOT_RETURNABLE",
            trace.Stages.Single(x => x.Stage == "BusinessValidation").ReasonCodes);
        Assert.Equal("Skipped", trace.Stages.Single(x => x.Stage == "Commit").Status);
        Assert.Equal(3, trace.OrderItems.Count);
        var shipping = Assert.Single(trace.ItemDecisions, x => x.LineType == "ShippingCharge");
        Assert.Equal("ExcludedNonReturnable", shipping.Status);
        Assert.Equal(0, shipping.CommittedQuantity);
        Assert.All(trace.OrderItems, x => Assert.Equal(0, x.NewlyAllocatedQuantity));
    }

    [Fact]
    public async Task Mixed_product_and_shipping_proposal_commits_product_and_excludes_charge()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041");
        var trace = await RunAsync(workspace.SessionId, selected.Order.Id,
            "ux-mixed-shipping", "Return one lamp and the original shipping charge.");
        var created = Assert.Single(await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id),
            x => x.Id == trace.CreatedReturnCaseId);

        Assert.Equal("Accepted", trace.FinalOutcome);
        Assert.Single(created.Items);
        Assert.All(created.Items, x => Assert.Equal(1, x.Quantity));
        Assert.DoesNotContain(created.Items, x => selected.Order.Items.Single(i => i.Id == x.OrderItemId)
            .LineType == "ShippingCharge");
        Assert.Equal(3, trace.OrderItems.Count);
        Assert.Single(trace.ItemDecisions, x => x.Status == "ReturnInitiated" && x.CommittedQuantity == 1);
        var excluded = Assert.Single(trace.ItemDecisions, x => x.Status == "ExcludedNonReturnable");
        Assert.Equal(0, excluded.CommittedQuantity);
        Assert.Equal("BR-RET-012", Assert.Single(excluded.RuleEvaluations).RuleId);
        Assert.Equal(0, Assert.Single(trace.OrderItems, x => x.LineType == "ShippingCharge").NewlyAllocatedQuantity);
        Assert.Contains("shipping charge", trace.OriginalLlmResponse);
        Assert.Equal(AiContractVersions.RecordedMode, trace.Mode);
        Assert.Contains("Recorded integration fixture content", trace.OriginalResponseSource);
        Assert.Contains("RECORDED_GROQ_RESPONSE_LOADED",
            trace.Stages.Single(x => x.Stage == "Interpretation").ReasonCodes);
        Assert.Equal("ReturnInitiated", Assert.Single(trace.OrderItems,
            x => x.ProductName == "Arc floor lamp").CurrentRequestStatus);
        Assert.Equal(1, Assert.Single(trace.OrderItems, x => x.ProductName == "Arc floor lamp").PreviouslyReservedQuantity);
    }

    [Fact]
    public async Task Mixed_line_commit_failure_rolls_back_all_product_allocations()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041");
        var before = await GetOrderAsync(workspace.SessionId, selected.Order.Id);
        var beforeCases = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

        await using var scope = _factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ReturnFlowDbContext>();
        await database.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER FailMixedDecision BEFORE INSERT ON DecisionRecords BEGIN SELECT RAISE(ABORT, 'injected failure'); END;");
        try
        {
            var trace = await RunAsync(workspace.SessionId, selected.Order.Id,
                "ux-mixed-rollback", "Return one lamp and the original shipping charge.");
            var after = await GetOrderAsync(workspace.SessionId, selected.Order.Id);
            var afterCases = await GetCasesForOrderAsync(workspace.SessionId, selected.Order.Id);

            Assert.Equal("TechnicalFailure", trace.FinalOutcome);
            Assert.Equal("Not committed", trace.CommitStatus);
            Assert.Null(trace.CreatedReturnCaseId);
            Assert.All(trace.ItemDecisions, x => Assert.Equal(0, x.CommittedQuantity));
            Assert.All(trace.OrderItems, x => Assert.Equal(0, x.NewlyAllocatedQuantity));
            Assert.Equivalent(before, after, strict: true);
            Assert.Equal(beforeCases.Length, afterCases.Length);
        }
        finally
        {
            await database.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS FailMixedDecision;");
        }
    }

    [Fact]
    public async Task Unconfigured_test_model_text_is_not_interpreted_and_reset_restores_every_order()
    {
        var workspace = await CreateWorkspaceAsync();
        var selected = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041");
        var initialCases = await GetCasesAsync(workspace.SessionId);

        await RunAsync(workspace.SessionId, selected.Order.Id, "ux-accepted", ExactS01Message);
        var unsupported = await RunAsync(
            workspace.SessionId,
            selected.Order.Id,
            "ux-edited",
            "I want to return one more lamp!");
        var casesAfterUnsupported = await GetCasesAsync(workspace.SessionId);

        Assert.Equal("TechnicalFailure", unsupported.FinalOutcome);
        Assert.Contains(unsupported.Stages, x =>
            x.Stage == "Interpretation"
            && x.ReasonCodes.Contains("TEST_MODEL_RESPONSE_NOT_CONFIGURED"));
        Assert.Equal(initialCases.Length + 1, casesAfterUnsupported.Length);

        var resetResponse = await _client.PostAsync(
            $"/api/demo/sessions/{workspace.SessionId}/order-workspace-reset",
            content: null);
        resetResponse.EnsureSuccessStatusCode();
        var reset = (await resetResponse.Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
        var resetOrder = reset.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;
        var resetCases = await GetCasesAsync(workspace.SessionId);

        Assert.Equal(2, resetOrder.Items.Single(x => x.ProductCode == "LAMP-ARC").AvailableQuantity);
        Assert.Equal(1499, resetOrder.ShipmentChargeMinorUnits);
        Assert.Equal("PLN", resetOrder.CurrencyCode);
        Assert.Equal(initialCases.Length, resetCases.Length);
        Assert.All(resetCases, x => Assert.Equal("SeedFixture", x.Origin));
    }

    [Fact]
    public async Task Order_workspace_is_session_scoped()
    {
        var first = await CreateWorkspaceAsync();
        var second = await CreateWorkspaceAsync();
        var secondOrder = second.Orders[0].Order;

        var crossSessionRead = await _client.GetAsync(
            $"/api/demo/sessions/{first.SessionId}/orders/{secondOrder.Id}");
        Assert.Equal(HttpStatusCode.NotFound, crossSessionRead.StatusCode);

    }

    private const string ExactS01Message = "I want to return one more lamp.";

    private async Task<DemoOrderWorkspaceSnapshot> CreateWorkspaceAsync()
    {
        var response = await _client.PostAsync("/api/demo/order-sessions", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
    }

    private async Task<AiExecutionTrace> RunAsync(
        string sessionId,
        string orderId,
        string submissionKey,
        string message)
    {
        var response = await _client.PostAsJsonAsync(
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

    private async Task<DemoOrderSummary> GetOrderAsync(string sessionId, string orderId) =>
        (await _client.GetFromJsonAsync<DemoOrderSummary>(
            $"/api/demo/sessions/{sessionId}/orders/{orderId}"))!;

    private async Task<DemoReturnCaseSummary[]> GetCasesAsync(string sessionId) =>
        (await _client.GetFromJsonAsync<DemoReturnCaseSummary[]>(
            $"/api/demo/sessions/{sessionId}/return-cases"))!;

    private async Task<DemoReturnCaseSummary[]> GetCasesForOrderAsync(
        string sessionId,
        string orderId) =>
        (await GetCasesAsync(sessionId)).Where(x => x.OrderId == orderId).ToArray();

    private static BusinessRuleEvaluation RuleEvaluation(
        AiExecutionTrace trace,
        string stage,
        string ruleId) =>
        trace.Stages.Single(x => x.Stage == stage).RuleEvaluations.Single(x => x.RuleId == ruleId);
}
