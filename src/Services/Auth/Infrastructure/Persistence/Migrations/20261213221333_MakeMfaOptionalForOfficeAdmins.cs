using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MakeMfaOptionalForOfficeAdmins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "MfaEnrollmentRequired", table: "Users");

            migrationBuilder.DropColumn(name: "AdminMfaRequiredSinceUtc", table: "TenantMfaPolicies");

            // D-09: el dueño y los administradores deciden si activan la verificación en dos pasos.
            migrationBuilder.Sql("UPDATE TenantMfaPolicies SET RequireForAdmins = 0 WHERE RequireForAdmins = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MfaEnrollmentRequired",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "AdminMfaRequiredSinceUtc",
                table: "TenantMfaPolicies",
                type: "datetime2",
                nullable: false,
                defaultValueSql: "SYSUTCDATETIME()"
            );
        }
    }
}
