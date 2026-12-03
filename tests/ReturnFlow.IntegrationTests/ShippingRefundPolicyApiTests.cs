using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReturnFlow.Api;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Persistence;
using Xunit;

namespace ReturnFlow.IntegrationTests;

public sealed class ShippingRefundPolicyApiTests
{
    private const string MixedMessage = "Return one lamp and the original shipping charge.";

    public static TheoryData<string, int, int, string, string?> DemonstrationMatrix => new()
    {
        { "RF-5101", 1500, 499, "POLAND_THRESHOLD_MET", "SHIP-REFUND-02" },
        { "RF-5102", 500, 499, "BLACK_FRIDAY_EXCEPTION", "SHIP-REFUND-04" },
        { "RF-5103", 500, 0, "UK_SHIPPING_REFUND_EXCLUDED", "SHIP-REFUND-01" },
        { "RF-5104", 2000, 0, "SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE", null },
        { "RF-5105", 2001, 499, "STANDARD_THRESHOLD_MET", "SHIP-REFUND-03" },
    };

    [Theory]
    [MemberData(nameof(DemonstrationMatrix))]
    public async Task Order_first_demo_exposes_the_required_financial_policy_scenarios(
        string displayNumber, int productsSubtotal, int shippingRefund,
        string reasonCode, string? matchedRuleId)
    {
        using var factory = new ReturnFlowApiFactory(useProductionInterpreter: true);
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == displayNumber);

        Assert.Equal(AiContractVersions.TestAuthoredMode, Assert.Single(order.MessageExamples).Source);
        var result = await RunAsync(client, workspace.SessionId, order.Order.Id,
            $"phase4-{displayNumber}", MixedMessage);

        Assert.Equal("Accepted", result.FinalOutcome);
        Assert.Equal(productsSubtotal, result.Financials!.ProductsSubtotalMinorUnits);
        Assert.Equal(shippingRefund, result.Financials.ShippingRefundAmountMinorUnits);
        Assert.Equal(productsSubtotal + shippingRefund, result.Financials.TotalSimulatedRefundMinorUnits);
        Assert.Equal(reasonCode, result.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal(matchedRuleId, result.ShippingRefundPolicy.MatchedRuleId);
        Assert.Equal(AiContractVersions.TestAuthoredMode, result.Mode);
        Assert.Contains("not produced by Groq", result.OriginalResponseSource);
    }

    [Fact]
    public async Task Same_regular_polish_demo_request_has_zero_shipping_when_parent_policy_is_disabled()
    {
        using var factory = new ReturnFlowApiFactory(useProductionInterpreter: true);
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-5101").Order;
        var toggle = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/BR-RET-011", new { enabled = false });
        toggle.EnsureSuccessStatusCode();

        var result = await RunAsync(client, workspace.SessionId, order.Id,
            "phase4-disabled", MixedMessage);

        Assert.Equal(1500, result.Financials!.ProductsSubtotalMinorUnits);
        Assert.Equal(0, result.Financials.ShippingRefundAmountMinorUnits);
        Assert.Equal(1500, result.Financials.TotalSimulatedRefundMinorUnits);
        Assert.Equal("SHIPPING_REFUND_POLICY_DISABLED", result.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal("BR-RET-011", result.ShippingRefundPolicy.PolicyId);
        Assert.Equal("Disabled", result.ShippingRefundPolicy.RuleEvaluations[0].Status);
        Assert.All(result.ShippingRefundPolicy.RuleEvaluations.Skip(1),
            evaluation =>
            {
                Assert.True(evaluation.Skipped);
                Assert.Equal("BR-RET-011", evaluation.ParentPolicyId);
                Assert.Equal("PARENT_POLICY_DISABLED", evaluation.SkipReason);
                Assert.Empty(evaluation.MatchedConditions);
                Assert.Empty(evaluation.TrustedFacts);
            });
    }

    [Fact]
    public async Task Selected_whole_product_only_and_shipping_only_scopes_apply_shared_prerequisites()
    {
        var productOnly = await RunFreshAsync("scope-product", "I want to return one more lamp.");
        Assert.Equal("SHIPPING_NOT_IN_VERIFIED_SCOPE", productOnly.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal(0, productOnly.Financials!.ShippingRefundAmountMinorUnits);

        var selected = await RunFreshAsync("scope-selected", MixedMessage);
        Assert.Equal("BLACK_FRIDAY_EXCEPTION", selected.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal(1499, selected.Financials!.ShippingRefundAmountMinorUnits);
        Assert.Equal("SHIP-REFUND-04", selected.Financials.ShippingRefundMatchedRuleId);

        var whole = await RunFreshAsync("scope-whole", "I want to return the whole order.");
        Assert.Equal("BLACK_FRIDAY_EXCEPTION", whole.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal(1499, whole.Financials!.ShippingRefundAmountMinorUnits);

        var shippingOnly = await RunFreshAsync("scope-shipping", "I want to return the shipment charge.");
        Assert.Equal("CannotProceed", shippingOnly.FinalOutcome);
        Assert.Equal("NO_ELIGIBLE_PHYSICAL_PRODUCTS", shippingOnly.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal(0, shippingOnly.Financials!.ShippingRefundAmountMinorUnits);
    }

    [Fact]
    public async Task Br_ret_011_toggle_disables_refund_without_weakening_physical_invariant()
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;

        var response = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/BR-RET-011", new { enabled = false });
        response.EnsureSuccessStatusCode();
        var policy = (await response.Content.ReadFromJsonAsync<DemoPolicySnapshot>())!;
        Assert.False(policy.ShippingRefundPolicyEnabled);
        Assert.False(policy.BrRet011Enabled);

        var result = await RunAsync(client, workspace.SessionId, order.Id, "disabled-refund", MixedMessage);
        Assert.Equal("SHIPPING_REFUND_POLICY_DISABLED", result.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal(0, result.Financials!.ShippingRefundAmountMinorUnits);
        Assert.DoesNotContain(result.ItemDecisions, x =>
            x.LineType == "ShippingCharge" && x.CommittedQuantity > 0);
    }

    [Fact]
    public async Task Black_friday_child_toggle_is_saved_and_restored_after_parent_cycle()
    {
        using var factory = new ReturnFlowApiFactory(useProductionInterpreter: true);
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-5102").Order;

        var childOff = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/SHIP-REFUND-04", new { enabled = false });
        childOff.EnsureSuccessStatusCode();
        var saved = (await childOff.Content.ReadFromJsonAsync<DemoPolicySnapshot>())!;
        Assert.False(saved.ShippingRefundBlackFridayEnabled);
        Assert.False(saved.ShippingRefundBlackFridayEffectiveEnabled);

        await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/BR-RET-011", new { enabled = false });
        var parentOn = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/BR-RET-011", new { enabled = true });
        var restored = (await parentOn.Content.ReadFromJsonAsync<DemoPolicySnapshot>())!;
        Assert.False(restored.ShippingRefundBlackFridayEnabled);

        var result = await RunAsync(client, workspace.SessionId, order.Id, "black-friday-disabled", MixedMessage);
        Assert.Equal("SHIPPING_REFUND_DEFAULT_NOT_REFUNDABLE", result.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal("RULE_DISABLED", result.ShippingRefundPolicy.RuleEvaluations
            .Single(x => x.RuleId == "SHIP-REFUND-04").SkipReason);
    }

    [Fact]
    public async Task Configuration_api_accepts_br_ret_011_and_rejects_unknown_or_mandatory_rules()
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);

        var root = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/br-ret-011", new { enabled = false });
        root.EnsureSuccessStatusCode();
        var mandatory = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/BR-RET-012", new { enabled = false });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, mandatory.StatusCode);
        var unknown = await client.PutAsJsonAsync(
            $"/api/demo/sessions/{workspace.SessionId}/policy/rules/UNKNOWN", new { enabled = false });
        Assert.Equal(System.Net.HttpStatusCode.NotFound, unknown.StatusCode);

        var policy = await client.GetFromJsonAsync<DemoPolicySnapshot>(
            $"/api/demo/sessions/{workspace.SessionId}/policy");
        Assert.False(policy!.BrRet011Enabled);
        Assert.False(policy.DeliveryChargeReturnsAllowed);
    }

    [Fact]
    public async Task Idempotency_preserves_original_refund_and_new_request_cannot_refund_shipping_twice()
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;

        var first = await RunAsync(client, workspace.SessionId, order.Id, "shipping-refund-key", MixedMessage);
        var replay = await RunAsync(client, workspace.SessionId, order.Id, "shipping-refund-key", MixedMessage);
        var second = await RunAsync(client, workspace.SessionId, order.Id, "shipping-refund-second", MixedMessage);

        Assert.Equal(1499, first.Financials!.ShippingRefundAmountMinorUnits);
        Assert.Equal(first.RunId, replay.RunId);
        Assert.True(replay.Processing.ReusedStoredResult);
        Assert.Equal(1499, replay.Financials!.ShippingRefundAmountMinorUnits);
        Assert.Equal("SHIPPING_ALREADY_REFUNDED", second.ShippingRefundPolicy!.ReasonCode);
        Assert.Equal(0, second.Financials!.ShippingRefundAmountMinorUnits);
    }

    [Fact]
    public async Task Concurrent_requests_commit_products_but_exactly_one_shipping_refund()
    {
        using var factory = new ReturnFlowApiFactory();
        using var firstClient = factory.CreateClient();
        using var secondClient = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(firstClient);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;

        var firstTask = RunAsync(firstClient, workspace.SessionId, order.Id, "shipping-race-a", MixedMessage);
        var secondTask = RunAsync(secondClient, workspace.SessionId, order.Id, "shipping-race-b", MixedMessage);
        var results = await Task.WhenAll(firstTask, secondTask);

        Assert.All(results, result => Assert.Equal("Accepted", result.FinalOutcome));
        Assert.Equal(1499, results.Sum(x => x.Financials!.ShippingRefundAmountMinorUnits));
        Assert.Single(results, x => x.ShippingRefundPolicy!.MatchedRuleId == "SHIP-REFUND-04");
        Assert.Single(results, x => x.ShippingRefundPolicy!.ReasonCode == "SHIPPING_ALREADY_REFUNDED");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ReturnFlowDbContext>();
        Assert.Equal(1, await db.ReturnCases.CountAsync(x =>
            x.OrderId == order.Id && x.ShippingRefundAdjustmentMinorUnits > 0));
        Assert.Equal(0, await db.ReturnItems.CountAsync(x =>
            x.OrderId == order.Id && x.OrderItemId.Contains("shipping")));
        var refunded = await db.ReturnCases.SingleAsync(x =>
            x.OrderId == order.Id && x.ShippingRefundAdjustmentMinorUnits > 0);
        Assert.Equal("BR-RET-011", refunded.ShippingRefundPolicyId);
        Assert.Equal("2.0.0", refunded.ShippingRefundPolicyVersion);
        Assert.Equal("SHIP-REFUND-04", refunded.ShippingRefundMatchedRuleId);
        Assert.Equal("BLACK_FRIDAY_EXCEPTION", refunded.ShippingRefundReasonCode);
    }

    private static async Task<RunInterpretationResponse> RunFreshAsync(string key, string message)
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;
        return await RunAsync(client, workspace.SessionId, order.Id, key, message);
    }

    private static async Task<DemoOrderWorkspaceSnapshot> CreateWorkspaceAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/demo/order-sessions", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
    }

    private static async Task<RunInterpretationResponse> RunAsync(
        HttpClient client, string sessionId, string orderId, string key, string message)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/demo/sessions/{sessionId}/ai-runs",
            new RunInterpretationRequest(orderId, key, message));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunInterpretationResponse>())!;
    }
}
