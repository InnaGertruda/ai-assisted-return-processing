using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ReturnFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ReturnFlowDbContext))]
[Migration("20261121000000_AddOrderItemLineType")]
public sealed class AddOrderItemLineType : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("LineType", "OrderItems", type: "TEXT", maxLength: 32,
            nullable: false, defaultValue: "Product");
        migrationBuilder.AddColumn<int>("OriginalChargeMinorUnits", "OrderItems", type: "INTEGER",
            nullable: false, defaultValue: 0);
        migrationBuilder.Sql("""
            INSERT INTO OrderItems (Id, OrderId, DemoSessionId, ProductCode, ProductName,
                                    PurchasedQuantity, LineType, OriginalChargeMinorUnits)
            SELECT 'oi-shipping-migrated-' || Id, Id, DemoSessionId, 'SHIPPING',
                   'Original delivery charge', 1, 'ShippingCharge', ShipmentChargeMinorUnits
            FROM Orders WHERE ShipmentChargeMinorUnits > 0;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM OrderItems WHERE Id LIKE 'oi-shipping-migrated-%';");
        migrationBuilder.DropColumn("LineType", "OrderItems");
        migrationBuilder.DropColumn("OriginalChargeMinorUnits", "OrderItems");
    }
}
