using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOnSaleSettingsAndQuotaModes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DisplayCategory",
                table: "AddOnDefinitions",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "MaxQuantityPerPurchase",
                table: "AddOnDefinitions",
                type: "int",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "PrerequisitesAllOf",
                table: "AddOnDefinitions",
                type: "nvarchar(1100)",
                maxLength: 1100,
                nullable: false,
                defaultValue: ""
            );

            migrationBuilder.AddColumn<string>(
                name: "PrerequisitesAnyOf",
                table: "AddOnDefinitions",
                type: "nvarchar(1100)",
                maxLength: 1100,
                nullable: false,
                defaultValue: ""
            );

            migrationBuilder.AddColumn<int>(
                name: "SortOrder",
                table: "AddOnDefinitions",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.CreateTable(
                name: "QuotaEnforcementModes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    OwnerContext = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Mode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuotaEnforcementModes", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_QuotaEnforcementModes_Key",
                table: "QuotaEnforcementModes",
                column: "Key",
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "QuotaEnforcementModes");

            migrationBuilder.DropColumn(name: "DisplayCategory", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "MaxQuantityPerPurchase", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "PrerequisitesAllOf", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "PrerequisitesAnyOf", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "SortOrder", table: "AddOnDefinitions");
        }
    }
}
