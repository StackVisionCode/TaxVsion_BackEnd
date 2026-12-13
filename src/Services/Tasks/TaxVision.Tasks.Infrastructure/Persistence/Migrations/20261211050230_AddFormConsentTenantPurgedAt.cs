using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Tasks.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFormConsentTenantPurgedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "TenantPurgedAtUtc",
                table: "FormConsentRecords",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_FormConsentRecords_TenantPurgedAtUtc",
                table: "FormConsentRecords",
                column: "TenantPurgedAtUtc",
                filter: "[TenantPurgedAtUtc] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_FormConsentRecords_TenantPurgedAtUtc", table: "FormConsentRecords");

            migrationBuilder.DropColumn(name: "TenantPurgedAtUtc", table: "FormConsentRecords");
        }
    }
}
