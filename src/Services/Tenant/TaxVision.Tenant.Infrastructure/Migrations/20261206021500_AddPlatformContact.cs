using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Tenant.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformContact : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AddressCity",
                table: "PlatformSettings",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AddressCountry",
                table: "PlatformSettings",
                type: "nvarchar(2)",
                maxLength: 2,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AddressLine1",
                table: "PlatformSettings",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AddressLine2",
                table: "PlatformSettings",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AddressPostalCode",
                table: "PlatformSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AddressState",
                table: "PlatformSettings",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ContactEmail",
                table: "PlatformSettings",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "PlatformSettings",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AddressCity", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "AddressCountry", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "AddressLine1", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "AddressLine2", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "AddressPostalCode", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "AddressState", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "ContactEmail", table: "PlatformSettings");

            migrationBuilder.DropColumn(name: "Phone", table: "PlatformSettings");
        }
    }
}
