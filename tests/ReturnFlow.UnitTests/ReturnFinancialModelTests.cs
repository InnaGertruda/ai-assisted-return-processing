using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReturnFlow.Application;
using ReturnFlow.Domain;
using ReturnFlow.Infrastructure.DemoData;
using ReturnFlow.RecordingGenerator;
using Xunit;

namespace ReturnFlow.UnitTests;

public sealed class ReturnFinancialModelTests
{
    [Fact]
    public void Quantity_times_unit_price_uses_exact_integer_minor_units()
    {
        var result = ReturnFinancialCalculator.Calculate("PLN",
            [("item-1", 3, 1999)]);

        Assert.Equal(5997, result.Lines[0].Subtotal.Amount.MinorUnits);
        Assert.Equal(5997, result.ProductsSubtotal.Amount.MinorUnits);
        Assert.Equal(0, result.ShippingAdjustment.Amount.MinorUnits);
        Assert.Equal(5997, result.Total.Amount.MinorUnits);
    }

    [Fact]
    public void Multiple_products_zero_quantity_and_partial_accepted_quantity_are_calculated_from_accepted_only()
    {
        var result = ReturnFinancialCalculator.Calculate("PLN",
        [
            ("partial", 1, 2501),
            ("second", 2, 999),
            ("excluded", 0, 2000),
        ]);

        Assert.Equal([2501, 1998, 0], result.Lines.Select(x => x.Subtotal.Amount.MinorUnits));
        Assert.Equal(4499, result.ProductsSubtotal.Amount.MinorUnits);
    }

    [Fact]
    public void Negative_components_currency_mismatch_and_integer_overflow_fail()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MoneyAmount(-1, "PLN"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AcceptedReturnQuantity(-1));
        Assert.Throws<InvalidOperationException>(() =>
            new MoneyAmount(1, "PLN").Add(new MoneyAmount(1, "EUR")));
        Assert.Throws<OverflowException>(() => ReturnFinancialCalculator.Calculate("PLN",
            [("large", 2, int.MaxValue)]));
    }

    [Fact]
    public void Order_first_fixtures_cover_thresholds_countries_campaign_and_prior_returns()
    {
        var now = DateTimeOffset.UnixEpoch;
        var fixture = OrderFirstDemoFixtures.Create("financial-fixture", now, now.AddHours(2));
        var productPrices = fixture.OrderItems
            .Where(x => x.LineType == OrderLineType.Product)
            .Select(x => x.OriginalPaidUnitPriceMinorUnits).ToArray();

        Assert.Contains(999, productPrices);
        Assert.Contains(1000, productPrices);
        Assert.Contains(2000, productPrices);
        Assert.Contains(productPrices, price => price > 1000);
        Assert.Contains(productPrices, price => price > 2000);
        Assert.Equal(["DE", "GB", "PL"], fixture.Orders.Select(x => x.DestinationCountryCode).Distinct().Order());
        Assert.Contains(fixture.Orders, x => x.PurchaseCampaignCode == "BLACK_FRIDAY");
        Assert.Contains(fixture.ReturnItems, x => x.State == ReturnItemState.CompletedReturn);
        Assert.All(fixture.ReturnItems, item =>
            Assert.Equal(checked(item.Quantity * item.OriginalPaidUnitPriceMinorUnits), item.RefundableAmountMinorUnits));
    }

    [Fact]
    public void V7_trusted_context_projection_excludes_new_financial_and_order_policy_fields()
    {
        var now = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
        var fixture = RecordingGeneratorSupport.CreateCaptureFixture(
            "capture-session", "S01", now, now.AddHours(2))!;
        var context = RecordingGeneratorSupport.BuildInterpretationContext(fixture);
        var json = JsonSerializer.Serialize(
            RecordingGeneratorSupport.BuildTrustedOrderContext(context),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        var sanitizedJson = JsonSerializer.Serialize(
            RecordingGeneratorSupport.BuildSanitizedContext(fixture, context),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var requestContextFingerprint = RecordingGeneratorSupport.Sha256(sanitizedJson);

        Assert.DoesNotContain("unitPrice", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("currency", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("campaign", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("destination", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("dd2552fb5031b37f231a2b5ccadefdcd3262482de0d61db5090cb99fb748c840", hash);
        Assert.Equal("8a34b1d2cf3fef98c70489b08605d2585044536fc62f9eba26f4471655dfa396",
            requestContextFingerprint);
    }

    [Fact]
    public void Historical_trace_without_financial_fields_remains_readable()
    {
        const string json = """
        {"runId":"run","demoSessionId":"session","scenarioId":"S01","mode":"RecordedGroq",
        "receivedAt":"2026-11-20T00:00:00Z","promptVersion":"v7","schemaVersion":"1.1",
        "finalOutcome":"Accepted","commitStatus":"Committed","createdReturnCaseId":"case",
        "proposal":null,"stages":[],"itemDecisions":[{"orderItemId":"item","lineType":"Product",
        "requestedQuantity":1,"eligibleQuantity":1,"status":"ReturnInitiated","reasonCode":"RETURN_INITIATED",
        "ruleEvaluations":[],"safeEvidence":[],"committedQuantity":1}]}
        """;

        var trace = JsonSerializer.Deserialize<AiExecutionTrace>(json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(trace);
        Assert.Null(trace.Financials);
        var decision = Assert.Single(trace.ItemDecisions);
        Assert.Equal(1, decision.AcceptedQuantity);
        Assert.Equal(0, decision.OriginalPaidUnitPriceMinorUnits);
        Assert.Equal(0, decision.CommittedProductAmountMinorUnits);
    }
}
