using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ReturnFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ReturnFlowDbContext))]
[Migration("20261124000000_AddReturnFinancialModel")]
public sealed class AddReturnFinancialModel : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("DestinationCountryCode", "Orders", type: "TEXT",
            maxLength: 2, nullable: false, defaultValue: "PL");
        migrationBuilder.AddColumn<string>("PurchaseCampaignCode", "Orders", type: "TEXT",
            maxLength: 64, nullable: true);

        migrationBuilder.AddColumn<string>("CurrencyCode", "OrderItems", type: "TEXT",
            maxLength: 3, nullable: false, defaultValue: "PLN");
        migrationBuilder.AddColumn<int>("OriginalPaidUnitPriceMinorUnits", "OrderItems", type: "INTEGER",
            nullable: false, defaultValue: 0);

        migrationBuilder.AddColumn<string>("CurrencyCode", "ReturnCases", type: "TEXT",
            maxLength: 3, nullable: false, defaultValue: "PLN");
        migrationBuilder.AddColumn<int>("EligibleProductsSubtotalMinorUnits", "ReturnCases", type: "INTEGER",
            nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<int>("ShippingRefundAdjustmentMinorUnits", "ReturnCases", type: "INTEGER",
            nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<int>("TotalSimulatedRefundMinorUnits", "ReturnCases", type: "INTEGER",
            nullable: false, defaultValue: 0);

        migrationBuilder.AddColumn<string>("CurrencyCode", "ReturnItems", type: "TEXT",
            maxLength: 3, nullable: false, defaultValue: "PLN");
        migrationBuilder.AddColumn<int>("OriginalPaidUnitPriceMinorUnits", "ReturnItems", type: "INTEGER",
            nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<int>("RefundableAmountMinorUnits", "ReturnItems", type: "INTEGER",
            nullable: false, defaultValue: 0);

        migrationBuilder.Sql("""
            UPDATE Orders SET DestinationCountryCode = CASE DisplayNumber
                WHEN 'RF-3187' THEN 'GB'
                WHEN 'RF-4420' THEN 'DE'
                ELSE 'PL' END;
            UPDATE Orders SET PurchaseCampaignCode = 'BLACK_FRIDAY'
                WHERE DisplayNumber IN ('RF-2041', 'RF-4420', 'RF-1050');
            UPDATE OrderItems SET CurrencyCode =
                COALESCE((SELECT CurrencyCode FROM Orders o
                    WHERE o.Id = OrderItems.OrderId AND o.DemoSessionId = OrderItems.DemoSessionId), 'PLN');
            UPDATE OrderItems SET OriginalPaidUnitPriceMinorUnits = CASE ProductCode
                WHEN 'LAMP-ARC' THEN 2501
                WHEN 'MAT-WOOL' THEN 999
                WHEN 'LAMP-DESK' THEN 2000
                WHEN 'CHAIR-OAK' THEN 2101
                ELSE 0 END
                WHERE LineType = 'Product';
            UPDATE ReturnItems SET
                CurrencyCode = COALESCE((SELECT CurrencyCode FROM OrderItems oi
                    WHERE oi.Id = ReturnItems.OrderItemId), 'PLN'),
                OriginalPaidUnitPriceMinorUnits = COALESCE((SELECT OriginalPaidUnitPriceMinorUnits FROM OrderItems oi
                    WHERE oi.Id = ReturnItems.OrderItemId), 0),
                RefundableAmountMinorUnits = Quantity * COALESCE((SELECT OriginalPaidUnitPriceMinorUnits FROM OrderItems oi
                    WHERE oi.Id = ReturnItems.OrderItemId), 0);
            UPDATE ReturnCases SET
                CurrencyCode = COALESCE((SELECT CurrencyCode FROM Orders o
                    WHERE o.Id = ReturnCases.OrderId AND o.DemoSessionId = ReturnCases.DemoSessionId), 'PLN'),
                EligibleProductsSubtotalMinorUnits = COALESCE((SELECT SUM(RefundableAmountMinorUnits)
                    FROM ReturnItems ri WHERE ri.ReturnCaseId = ReturnCases.Id), 0),
                TotalSimulatedRefundMinorUnits = COALESCE((SELECT SUM(RefundableAmountMinorUnits)
                    FROM ReturnItems ri WHERE ri.ReturnCaseId = ReturnCases.Id), 0);
            """);

        migrationBuilder.Sql("""
            CREATE TRIGGER TRG_OrderItems_Financial_Insert
            BEFORE INSERT ON OrderItems
            WHEN NEW.OriginalPaidUnitPriceMinorUnits < 0
              OR NEW.CurrencyCode <> COALESCE((SELECT CurrencyCode FROM Orders
                WHERE Id = NEW.OrderId AND DemoSessionId = NEW.DemoSessionId), NEW.CurrencyCode)
            BEGIN SELECT RAISE(ABORT, 'Invalid OrderItem financial values'); END;
            CREATE TRIGGER TRG_OrderItems_Financial_Update
            BEFORE UPDATE OF OriginalPaidUnitPriceMinorUnits, CurrencyCode ON OrderItems
            WHEN NEW.OriginalPaidUnitPriceMinorUnits < 0
              OR NEW.CurrencyCode <> COALESCE((SELECT CurrencyCode FROM Orders
                WHERE Id = NEW.OrderId AND DemoSessionId = NEW.DemoSessionId), NEW.CurrencyCode)
            BEGIN SELECT RAISE(ABORT, 'Invalid OrderItem financial values'); END;

            CREATE TRIGGER TRG_ReturnItems_Financial_Insert
            BEFORE INSERT ON ReturnItems
            WHEN NEW.OriginalPaidUnitPriceMinorUnits < 0 OR NEW.RefundableAmountMinorUnits < 0
              OR NEW.RefundableAmountMinorUnits <> NEW.Quantity * NEW.OriginalPaidUnitPriceMinorUnits
              OR NEW.CurrencyCode <> COALESCE((SELECT CurrencyCode FROM OrderItems
                WHERE Id = NEW.OrderItemId), NEW.CurrencyCode)
            BEGIN SELECT RAISE(ABORT, 'Invalid ReturnItem financial snapshot'); END;
            CREATE TRIGGER TRG_ReturnItems_Financial_Update
            BEFORE UPDATE OF Quantity, OriginalPaidUnitPriceMinorUnits, RefundableAmountMinorUnits, CurrencyCode ON ReturnItems
            WHEN NEW.OriginalPaidUnitPriceMinorUnits < 0 OR NEW.RefundableAmountMinorUnits < 0
              OR NEW.RefundableAmountMinorUnits <> NEW.Quantity * NEW.OriginalPaidUnitPriceMinorUnits
              OR NEW.CurrencyCode <> COALESCE((SELECT CurrencyCode FROM OrderItems
                WHERE Id = NEW.OrderItemId), NEW.CurrencyCode)
            BEGIN SELECT RAISE(ABORT, 'Invalid ReturnItem financial snapshot'); END;

            CREATE TRIGGER TRG_ReturnCases_Financial_Insert
            BEFORE INSERT ON ReturnCases
            WHEN NEW.EligibleProductsSubtotalMinorUnits < 0 OR NEW.ShippingRefundAdjustmentMinorUnits < 0
              OR NEW.TotalSimulatedRefundMinorUnits < 0
              OR NEW.TotalSimulatedRefundMinorUnits <>
                NEW.EligibleProductsSubtotalMinorUnits + NEW.ShippingRefundAdjustmentMinorUnits
              OR NEW.CurrencyCode <> COALESCE((SELECT CurrencyCode FROM Orders
                WHERE Id = NEW.OrderId AND DemoSessionId = NEW.DemoSessionId), NEW.CurrencyCode)
            BEGIN SELECT RAISE(ABORT, 'Invalid ReturnCase financial snapshot'); END;
            CREATE TRIGGER TRG_ReturnCases_Financial_Update
            BEFORE UPDATE OF EligibleProductsSubtotalMinorUnits, ShippingRefundAdjustmentMinorUnits,
                TotalSimulatedRefundMinorUnits, CurrencyCode ON ReturnCases
            WHEN NEW.EligibleProductsSubtotalMinorUnits < 0 OR NEW.ShippingRefundAdjustmentMinorUnits < 0
              OR NEW.TotalSimulatedRefundMinorUnits < 0
              OR NEW.TotalSimulatedRefundMinorUnits <>
                NEW.EligibleProductsSubtotalMinorUnits + NEW.ShippingRefundAdjustmentMinorUnits
              OR NEW.CurrencyCode <> COALESCE((SELECT CurrencyCode FROM Orders
                WHERE Id = NEW.OrderId AND DemoSessionId = NEW.DemoSessionId), NEW.CurrencyCode)
            BEGIN SELECT RAISE(ABORT, 'Invalid ReturnCase financial snapshot'); END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TRG_OrderItems_Financial_Insert;
            DROP TRIGGER IF EXISTS TRG_OrderItems_Financial_Update;
            DROP TRIGGER IF EXISTS TRG_ReturnItems_Financial_Insert;
            DROP TRIGGER IF EXISTS TRG_ReturnItems_Financial_Update;
            DROP TRIGGER IF EXISTS TRG_ReturnCases_Financial_Insert;
            DROP TRIGGER IF EXISTS TRG_ReturnCases_Financial_Update;
            """);
        migrationBuilder.DropColumn("DestinationCountryCode", "Orders");
        migrationBuilder.DropColumn("PurchaseCampaignCode", "Orders");
        migrationBuilder.DropColumn("CurrencyCode", "OrderItems");
        migrationBuilder.DropColumn("OriginalPaidUnitPriceMinorUnits", "OrderItems");
        migrationBuilder.DropColumn("CurrencyCode", "ReturnCases");
        migrationBuilder.DropColumn("EligibleProductsSubtotalMinorUnits", "ReturnCases");
        migrationBuilder.DropColumn("ShippingRefundAdjustmentMinorUnits", "ReturnCases");
        migrationBuilder.DropColumn("TotalSimulatedRefundMinorUnits", "ReturnCases");
        migrationBuilder.DropColumn("CurrencyCode", "ReturnItems");
        migrationBuilder.DropColumn("OriginalPaidUnitPriceMinorUnits", "ReturnItems");
        migrationBuilder.DropColumn("RefundableAmountMinorUnits", "ReturnItems");
    }
}
