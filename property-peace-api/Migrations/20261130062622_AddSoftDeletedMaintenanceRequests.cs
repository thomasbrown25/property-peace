using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace brownstone_hub_api.Migrations
{
    /// <inheritdoc />
    [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(brownstone_hub_api.Data.DataContext))]
    [Migration("20261130062622_AddSoftDeletedMaintenanceRequests")]
    public sealed class AddSoftDeletedMaintenanceRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAtUtc",
                schema: "maintenance",
                table: "MaintenanceRequests",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "DeletedByUserId",
                schema: "maintenance",
                table: "MaintenanceRequests",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "DeletedAtUtc", schema: "maintenance", table: "MaintenanceRequests");
            migrationBuilder.DropColumn(name: "DeletedByUserId", schema: "maintenance", table: "MaintenanceRequests");
        }
    }
}
