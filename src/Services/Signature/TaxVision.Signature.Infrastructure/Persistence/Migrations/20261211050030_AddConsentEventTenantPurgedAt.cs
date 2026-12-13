using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Signature.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddConsentEventTenantPurgedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "TenantPurgedAtUtc",
                table: "ConsentEvents",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_ConsentEvents_TenantPurgedAtUtc",
                table: "ConsentEvents",
                column: "TenantPurgedAtUtc",
                filter: "[TenantPurgedAtUtc] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_ConsentEvents_TenantPurgedAtUtc", table: "ConsentEvents");

            migrationBuilder.DropColumn(name: "TenantPurgedAtUtc", table: "ConsentEvents");
        }
    }
}
