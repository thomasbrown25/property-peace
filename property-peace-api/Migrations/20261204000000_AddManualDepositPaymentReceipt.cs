using brownstone_hub_api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace brownstone_hub_api.Migrations;

[DbContext(typeof(DataContext))]
[Migration("20261204000000_AddManualDepositPaymentReceipt")]
public sealed class AddManualDepositPaymentReceipt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(
            name: "IsManualPaymentReceipt", schema: "financial", table: "Deposits",
            type: "bit", nullable: false, defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "IsManualPaymentReceipt", schema: "financial", table: "Deposits");
}
