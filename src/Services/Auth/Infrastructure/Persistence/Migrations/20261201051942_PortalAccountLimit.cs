using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PortalAccountLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxPortalAccounts",
                table: "TenantPlanLimits",
                type: "int",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "PortalAccountLimitMode",
                table: "PlatformApplicationAccessPolicies",
                type: "int",
                nullable: false,
                // Inv. 08 D2: la fila existente queda en Enforce (2).
                defaultValue: 2
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "MaxPortalAccounts", table: "TenantPlanLimits");

            migrationBuilder.DropColumn(name: "PortalAccountLimitMode", table: "PlatformApplicationAccessPolicies");
        }
    }
}
