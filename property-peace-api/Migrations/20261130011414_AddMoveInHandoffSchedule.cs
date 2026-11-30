using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace brownstone_hub_api.Migrations
{
    /// <inheritdoc />
    public partial class AddMoveInHandoffSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HandoffEmailClaimedAt",
                schema: "checklist",
                table: "LeaseTransitionChecklists",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffEmailStatus",
                schema: "checklist",
                table: "LeaseTransitionChecklists",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffEmailedRecipients",
                schema: "checklist",
                table: "LeaseTransitionChecklists",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffInstructions",
                schema: "checklist",
                table: "LeaseTransitionChecklists",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffLocation",
                schema: "checklist",
                table: "LeaseTransitionChecklists",
                type: "nvarchar(240)",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HandoffPickupAt",
                schema: "checklist",
                table: "LeaseTransitionChecklists",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffTimeZone",
                schema: "checklist",
                table: "LeaseTransitionChecklists",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HandoffEmailClaimedAt",
                schema: "checklist",
                table: "LeaseTransitionChecklists");

            migrationBuilder.DropColumn(
                name: "HandoffEmailStatus",
                schema: "checklist",
                table: "LeaseTransitionChecklists");

            migrationBuilder.DropColumn(
                name: "HandoffEmailedRecipients",
                schema: "checklist",
                table: "LeaseTransitionChecklists");

            migrationBuilder.DropColumn(
                name: "HandoffInstructions",
                schema: "checklist",
                table: "LeaseTransitionChecklists");

            migrationBuilder.DropColumn(
                name: "HandoffLocation",
                schema: "checklist",
                table: "LeaseTransitionChecklists");

            migrationBuilder.DropColumn(
                name: "HandoffPickupAt",
                schema: "checklist",
                table: "LeaseTransitionChecklists");

            migrationBuilder.DropColumn(
                name: "HandoffTimeZone",
                schema: "checklist",
                table: "LeaseTransitionChecklists");
        }
    }
}
