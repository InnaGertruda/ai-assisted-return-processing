namespace ReturnFlow.Domain;

public sealed class DemoOrder
{
    private DemoOrder()
    {
    }

    public DemoOrder(
        string id,
        string demoSessionId,
        string displayNumber,
        string replayScenarioId,
        int shipmentChargeMinorUnits,
        string currencyCode,
        string destinationCountryCode = "PL",
        string? purchaseCampaignCode = null)
    {
        if (shipmentChargeMinorUnits < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(shipmentChargeMinorUnits));
        }

        MoneyAmount.ValidateCurrency(currencyCode);
        if (destinationCountryCode is null || destinationCountryCode.Length != 2
            || destinationCountryCode.Any(c => c is < 'A' or > 'Z'))
            throw new ArgumentException("Destination country must be an ISO alpha-2 uppercase code.", nameof(destinationCountryCode));

        Id = DomainText.Required(id, nameof(id));
        DemoSessionId = DomainText.Required(demoSessionId, nameof(demoSessionId));
        DisplayNumber = DomainText.Required(displayNumber, nameof(displayNumber));
        ReplayScenarioId = DomainText.Required(replayScenarioId, nameof(replayScenarioId));
        ShipmentChargeMinorUnits = shipmentChargeMinorUnits;
        CurrencyCode = currencyCode;
        DestinationCountryCode = destinationCountryCode;
        PurchaseCampaignCode = string.IsNullOrWhiteSpace(purchaseCampaignCode)
            ? null : purchaseCampaignCode.Trim();
    }

    public string Id { get; private set; } = string.Empty;

    public string DemoSessionId { get; private set; } = string.Empty;

    public string DisplayNumber { get; private set; } = string.Empty;

    public string ReplayScenarioId { get; private set; } = string.Empty;

    public int ShipmentChargeMinorUnits { get; private set; }

    public string CurrencyCode { get; private set; } = string.Empty;
    public string DestinationCountryCode { get; private set; } = string.Empty;
    public string? PurchaseCampaignCode { get; private set; }
}
