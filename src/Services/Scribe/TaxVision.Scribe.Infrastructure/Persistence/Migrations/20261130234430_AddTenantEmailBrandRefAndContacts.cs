using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Scribe.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantEmailBrandRefAndContacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BookingUrl",
                table: "TenantProfileRefs",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ContactEmail",
                table: "TenantProfileRefs",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "TenantProfileRefs",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Website",
                table: "TenantProfileRefs",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "TenantEmailBrandRefs",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    PrimaryColor = table.Column<string>(type: "nvarchar(7)", maxLength: 7, nullable: true),
                    AccentColor = table.Column<string>(type: "nvarchar(7)", maxLength: 7, nullable: true),
                    HeaderStyle = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ShowPhone = table.Column<bool>(type: "bit", nullable: false),
                    ShowEmail = table.Column<bool>(type: "bit", nullable: false),
                    ShowWebsite = table.Column<bool>(type: "bit", nullable: false),
                    ShowBookingLink = table.Column<bool>(type: "bit", nullable: false),
                    ShowAddress = table.Column<bool>(type: "bit", nullable: false),
                    SignatureLine = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    FooterNote = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantEmailBrandRefs", x => x.TenantId);
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "TenantEmailBrandRefs");

            migrationBuilder.DropColumn(name: "BookingUrl", table: "TenantProfileRefs");

            migrationBuilder.DropColumn(name: "ContactEmail", table: "TenantProfileRefs");

            migrationBuilder.DropColumn(name: "Phone", table: "TenantProfileRefs");

            migrationBuilder.DropColumn(name: "Website", table: "TenantProfileRefs");
        }
    }
}
