using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Tenant.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ExtendTenantCommercialProjection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "BillingHeldAtUtc",
                table: "TenantPlanCodeProjections",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "SubscriptionStatus",
                table: "TenantPlanCodeProjections",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "BillingHeldAtUtc", table: "TenantPlanCodeProjections");

            migrationBuilder.DropColumn(name: "SubscriptionStatus", table: "TenantPlanCodeProjections");
        }
    }
}
