using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeepMarketingConsentProofAfterPurge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "TenantPurgedAtUtc",
                table: "MarketingConsents",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "PurgedProofRetentionYears",
                table: "MarketingConsentPolicies",
                type: "int",
                nullable: false,
                // D-79: la fila que ya existe toma el plazo por defecto (5 años).
                defaultValue: 5
            );

            migrationBuilder.CreateIndex(
                name: "IX_MarketingConsents_TenantPurgedAtUtc",
                table: "MarketingConsents",
                column: "TenantPurgedAtUtc",
                filter: "[TenantPurgedAtUtc] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_MarketingConsents_TenantPurgedAtUtc", table: "MarketingConsents");

            migrationBuilder.DropColumn(name: "TenantPurgedAtUtc", table: "MarketingConsents");

            migrationBuilder.DropColumn(name: "PurgedProofRetentionYears", table: "MarketingConsentPolicies");
        }
    }
}
