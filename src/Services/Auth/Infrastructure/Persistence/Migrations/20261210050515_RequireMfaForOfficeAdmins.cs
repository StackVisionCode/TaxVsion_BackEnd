using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RequireMfaForOfficeAdmins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AdminMfaRequiredSinceUtc",
                table: "TenantMfaPolicies",
                type: "datetime2",
                nullable: false,
                defaultValueSql: "SYSUTCDATETIME()"
            );

            // SP-11: la marca queda alineada con la regla (los administradores siempre con MFA).
            migrationBuilder.Sql("UPDATE TenantMfaPolicies SET RequireForAdmins = 1 WHERE RequireForAdmins = 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AdminMfaRequiredSinceUtc", table: "TenantMfaPolicies");
        }
    }
}
