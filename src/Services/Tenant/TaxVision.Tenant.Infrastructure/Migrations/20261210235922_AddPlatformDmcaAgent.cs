using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Tenant.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformDmcaAgent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DmcaAgentAddress",
                table: "PlatformSettings",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "DmcaAgentEmail",
                table: "PlatformSettings",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "DmcaAgentName",
                table: "PlatformSettings",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "DmcaAgentPhone",
                table: "PlatformSettings",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "DmcaAgentAddress", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "DmcaAgentEmail", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "DmcaAgentName", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "DmcaAgentPhone", table: "PlatformSettings");
        }
    }
}
