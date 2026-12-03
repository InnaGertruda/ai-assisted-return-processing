using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ReturnFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ReturnFlowDbContext))]
[Migration("20261118010000_AddOrderReplayScenario")]
public sealed class AddOrderReplayScenario : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ReplayScenarioId",
            table: "Orders",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            defaultValue: string.Empty);

        migrationBuilder.Sql(
            """
            UPDATE Orders
            SET ReplayScenarioId = (
                SELECT ScenarioId
                FROM DemoSessions
                WHERE DemoSessions.Id = Orders.DemoSessionId
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ReplayScenarioId",
            table: "Orders");
    }
}
