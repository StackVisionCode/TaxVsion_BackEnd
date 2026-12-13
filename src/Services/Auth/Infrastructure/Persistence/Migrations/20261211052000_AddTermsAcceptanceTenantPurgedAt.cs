using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTermsAcceptanceTenantPurgedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "TenantPurgedAtUtc",
                table: "TenantTermsAcceptances",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_TenantTermsAcceptances_TenantPurgedAtUtc",
                table: "TenantTermsAcceptances",
                column: "TenantPurgedAtUtc",
                filter: "[TenantPurgedAtUtc] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TenantTermsAcceptances_TenantPurgedAtUtc",
                table: "TenantTermsAcceptances"
            );

            migrationBuilder.DropColumn(name: "TenantPurgedAtUtc", table: "TenantTermsAcceptances");
        }
    }
}
