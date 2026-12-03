using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ReturnFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ReturnFlowDbContext))]
[Migration("20261124010000_AddShippingRefundPolicy")]
public sealed class AddShippingRefundPolicy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("ShippingRefundPolicyId", "ReturnCases", type: "TEXT",
            maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>("ShippingRefundPolicyVersion", "ReturnCases", type: "TEXT",
            maxLength: 32, nullable: true);
        migrationBuilder.AddColumn<string>("ShippingRefundMatchedRuleId", "ReturnCases", type: "TEXT",
            maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>("ShippingRefundReasonCode", "ReturnCases", type: "TEXT",
            maxLength: 96, nullable: true);

        migrationBuilder.CreateIndex(
            name: "UX_ReturnCases_OneShippingRefundPerOrder",
            table: "ReturnCases",
            columns: ["OrderId", "DemoSessionId"],
            unique: true,
            filter: "ShippingRefundAdjustmentMinorUnits > 0");

        migrationBuilder.Sql("""
            CREATE TRIGGER TRG_ReturnCases_ShippingPolicy_Insert
            BEFORE INSERT ON ReturnCases
            WHEN NEW.ShippingRefundAdjustmentMinorUnits > 0
              AND (NEW.ShippingRefundPolicyId IS NULL OR NEW.ShippingRefundPolicyVersion IS NULL
                OR NEW.ShippingRefundMatchedRuleId IS NULL OR NEW.ShippingRefundReasonCode IS NULL)
            BEGIN SELECT RAISE(ABORT, 'Shipping refund requires policy evidence'); END;
            CREATE TRIGGER TRG_ReturnCases_ShippingPolicy_Update
            BEFORE UPDATE OF ShippingRefundAdjustmentMinorUnits, ShippingRefundPolicyId,
                ShippingRefundPolicyVersion, ShippingRefundMatchedRuleId, ShippingRefundReasonCode ON ReturnCases
            WHEN NEW.ShippingRefundAdjustmentMinorUnits > 0
              AND (NEW.ShippingRefundPolicyId IS NULL OR NEW.ShippingRefundPolicyVersion IS NULL
                OR NEW.ShippingRefundMatchedRuleId IS NULL OR NEW.ShippingRefundReasonCode IS NULL)
            BEGIN SELECT RAISE(ABORT, 'Shipping refund requires policy evidence'); END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TRG_ReturnCases_ShippingPolicy_Insert;
            DROP TRIGGER IF EXISTS TRG_ReturnCases_ShippingPolicy_Update;
            """);
        migrationBuilder.DropIndex("UX_ReturnCases_OneShippingRefundPerOrder", "ReturnCases");
        migrationBuilder.DropColumn("ShippingRefundPolicyId", "ReturnCases");
        migrationBuilder.DropColumn("ShippingRefundPolicyVersion", "ReturnCases");
        migrationBuilder.DropColumn("ShippingRefundMatchedRuleId", "ReturnCases");
        migrationBuilder.DropColumn("ShippingRefundReasonCode", "ReturnCases");
    }
}
