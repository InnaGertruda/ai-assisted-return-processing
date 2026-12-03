using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ReturnFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ReturnFlowDbContext))]
[Migration("20261120000000_AddOrderShipmentCharge")]
public sealed class AddOrderShipmentCharge : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ShipmentChargeMinorUnits",
            table: "Orders",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "CurrencyCode",
            table: "Orders",
            type: "TEXT",
            maxLength: 3,
            nullable: false,
            defaultValue: "PLN");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ShipmentChargeMinorUnits", table: "Orders");
        migrationBuilder.DropColumn(name: "CurrencyCode", table: "Orders");
    }
}
