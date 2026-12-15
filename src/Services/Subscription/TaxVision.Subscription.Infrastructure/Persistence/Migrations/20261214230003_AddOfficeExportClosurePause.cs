using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOfficeExportClosurePause : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ClosurePausedSeconds",
                table: "TenantSubscriptions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExportReleasedUntilUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExportRequestPeriodEndUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExportRequestResolvedAtUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExportRequestedAtUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "ClosurePausedSeconds", table: "TenantSubscriptions");

            migrationBuilder.DropColumn(name: "ExportReleasedUntilUtc", table: "TenantSubscriptions");

            migrationBuilder.DropColumn(name: "ExportRequestPeriodEndUtc", table: "TenantSubscriptions");

            migrationBuilder.DropColumn(name: "ExportRequestResolvedAtUtc", table: "TenantSubscriptions");

            migrationBuilder.DropColumn(name: "ExportRequestedAtUtc", table: "TenantSubscriptions");
        }
    }
}
