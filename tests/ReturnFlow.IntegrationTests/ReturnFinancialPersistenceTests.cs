using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReturnFlow.Api;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Persistence;
using Xunit;

namespace ReturnFlow.IntegrationTests;

public sealed class ReturnFinancialPersistenceTests
{
    [Fact]
    public async Task Accepted_return_persists_authoritative_line_and_case_financial_snapshot_and_replays_idempotently()
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;
        var request = new RunInterpretationRequest(order.Id, "financial-idempotency", "I want to return one more lamp.");

        var first = await PostAsync(client, workspace.SessionId, request);
        var replay = await PostAsync(client, workspace.SessionId, request);

        Assert.Equal("Accepted", first.FinalOutcome);
        Assert.Equal(first.RunId, replay.RunId);
        Assert.NotNull(first.Financials);
        Assert.Equal("PLN", first.Financials.CurrencyCode);
        Assert.Equal(2501, first.Financials.ProductsSubtotalMinorUnits);
        Assert.Equal(0, first.Financials.ShippingRefundAmountMinorUnits);
        Assert.Equal(2501, first.Financials.TotalSimulatedRefundMinorUnits);
        var line = Assert.Single(first.Financials.Lines);
        Assert.Equal(1, line.RequestedQuantity);
        Assert.Equal(1, line.EligibleQuantity);
        Assert.Equal(1, line.AcceptedQuantity);
        Assert.Equal(0, line.ExcludedQuantity);
        Assert.Equal(2501, line.OriginalPaidUnitPriceMinorUnits);
        Assert.Equal(2501, line.RefundableLineAmountMinorUnits);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ReturnFlowDbContext>();
        var returnCase = await db.ReturnCases.SingleAsync(x => x.Id == first.CreatedReturnCaseId);
        var returnItem = await db.ReturnItems.SingleAsync(x => x.ReturnCaseId == returnCase.Id);
        Assert.Equal(2501, returnCase.EligibleProductsSubtotalMinorUnits);
        Assert.Equal(0, returnCase.ShippingRefundAdjustmentMinorUnits);
        Assert.Equal(2501, returnCase.TotalSimulatedRefundMinorUnits);
        Assert.Equal(2501, returnItem.OriginalPaidUnitPriceMinorUnits);
        Assert.Equal(2501, returnItem.RefundableAmountMinorUnits);
        Assert.Equal(1, await db.ReturnCases.CountAsync(x => x.Id == returnCase.Id));
    }

    [Fact]
    public async Task Whole_order_counts_available_products_once_and_excludes_shipping_from_financials()
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;

        var result = await PostAsync(client, workspace.SessionId,
            new RunInterpretationRequest(order.Id, "financial-whole-order", "I want to return the whole order."));

        Assert.Equal("Accepted", result.FinalOutcome);
        Assert.NotNull(result.Financials);
        Assert.Equal(6001, result.Financials.ProductsSubtotalMinorUnits);
        Assert.Equal(7500, result.Financials.TotalSimulatedRefundMinorUnits);
        Assert.Equal(1499, result.Financials.ShippingRefundAmountMinorUnits);
        Assert.Equal(2, result.Financials.Lines.Single(x => x.OriginalPaidUnitPriceMinorUnits == 2501).AcceptedQuantity);
        Assert.Equal(1, result.Financials.Lines.Single(x => x.OriginalPaidUnitPriceMinorUnits == 999).AcceptedQuantity);
        Assert.DoesNotContain(result.Financials.Lines, x => x.OrderItemId.Contains("shipping", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Order_and_historical_return_contracts_expose_purchase_time_values()
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var historicalOrder = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-3187").Order;

        Assert.Equal("GB", historicalOrder.DestinationCountryCode);
        Assert.Equal(1000, historicalOrder.Items.Single(x => x.LineType == "Product").OriginalPaidUnitPriceMinorUnits);
        Assert.Equal(3000, historicalOrder.ProductsSubtotalMinorUnits);
        var cases = await client.GetFromJsonAsync<IReadOnlyList<DemoReturnCaseSummary>>(
            $"/api/demo/sessions/{workspace.SessionId}/return-cases");
        var historical = cases!.Where(x => x.OrderId == historicalOrder.Id).ToArray();
        Assert.Equal(2, historical.Length);
        Assert.Contains(historical, x => x.Items.Single().State == "CompletedReturn");
        Assert.All(historical, returnCase =>
        {
            Assert.Equal(1000, returnCase.ProductsSubtotalMinorUnits);
            Assert.Equal(1000, returnCase.TotalSimulatedRefundMinorUnits);
            Assert.Equal(1000, returnCase.Items.Single().ProductAmountMinorUnits);
        });
    }

    [Fact]
    public async Task Transaction_rejects_mismatched_purchase_currency_and_database_rejects_negative_snapshots()
    {
        using var factory = new ReturnFlowApiFactory();
        using var client = factory.CreateClient();
        var workspace = await CreateWorkspaceAsync(client);
        var order = workspace.Orders.Single(x => x.Order.DisplayNumber == "RF-2041").Order;
        var productId = order.Items.Single(x => x.ProductCode == "LAMP-ARC").Id;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ReturnFlowDbContext>();
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE OrderItems SET OriginalPaidUnitPriceMinorUnits = -1 WHERE Id = {0}", productId));
            db.ChangeTracker.Clear();
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE Orders SET CurrencyCode = 'EUR' WHERE Id = {0}", order.Id);
        }

        var result = await PostAsync(client, workspace.SessionId,
            new RunInterpretationRequest(order.Id, "currency-mismatch", "I want to return one more lamp."));

        Assert.Equal("CannotProceed", result.FinalOutcome);
        Assert.Contains(result.Stages, stage =>
            stage.ReasonCodes.Contains("FINANCIAL_CURRENCY_MISMATCH"));
        Assert.Equal(0, result.Financials?.TotalSimulatedRefundMinorUnits);
    }

    private static async Task<DemoOrderWorkspaceSnapshot> CreateWorkspaceAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/demo/order-sessions", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DemoOrderWorkspaceSnapshot>())!;
    }

    private static async Task<RunInterpretationResponse> PostAsync(
        HttpClient client, string sessionId, RunInterpretationRequest request)
    {
        var response = await client.PostAsJsonAsync($"/api/demo/sessions/{sessionId}/ai-runs", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunInterpretationResponse>())!;
    }
}
