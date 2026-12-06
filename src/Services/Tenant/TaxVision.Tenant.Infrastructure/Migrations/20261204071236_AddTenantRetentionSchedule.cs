using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Tenant.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantRetentionSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAtUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExportWindowEndsAtUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PurgeDayNoticeAtUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "PurgeHoldReason",
                table: "Tenants",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PurgePostponedAtUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "PurgePostponedByUserId",
                table: "Tenants",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PurgeRequestedAtUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PurgeScheduledAtUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PurgeUpcomingNoticeAtUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.UpdateData(
                table: "Tenants",
                keyColumn: "Id",
                keyValue: new Guid("8f58a521-4c25-4d91-9f4e-7ad5df14c001"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ExportWindowEndsAtUtc",
                    "PurgeDayNoticeAtUtc",
                    "PurgeHoldReason",
                    "PurgePostponedAtUtc",
                    "PurgePostponedByUserId",
                    "PurgeRequestedAtUtc",
                    "PurgeScheduledAtUtc",
                    "PurgeUpcomingNoticeAtUtc",
                },
                values: new object[] { null, null, null, null, null, null, null, null, null }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_PurgeScheduledAtUtc",
                table: "Tenants",
                column: "PurgeScheduledAtUtc",
                filter: "[PurgeScheduledAtUtc] IS NOT NULL AND [PurgeRequestedAtUtc] IS NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Tenants_PurgeScheduledAtUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "ClosedAtUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "ExportWindowEndsAtUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "PurgeDayNoticeAtUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "PurgeHoldReason", table: "Tenants");

            migrationBuilder.DropColumn(name: "PurgePostponedAtUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "PurgePostponedByUserId", table: "Tenants");

            migrationBuilder.DropColumn(name: "PurgeRequestedAtUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "PurgeScheduledAtUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "PurgeUpcomingNoticeAtUtc", table: "Tenants");
        }
    }
}
