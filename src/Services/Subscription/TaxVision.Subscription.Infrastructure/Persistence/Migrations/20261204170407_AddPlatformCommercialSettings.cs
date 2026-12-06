using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformCommercialSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlatformCommercialSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MaxPeriodExtensionDays = table.Column<int>(type: "int", nullable: false),
                    SalesDiscountCapPercent = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformCommercialSettings", x => x.Id);
                }
            );

            migrationBuilder.InsertData(
                table: "PlatformCommercialSettings",
                columns: new[]
                {
                    "Id",
                    "MaxPeriodExtensionDays",
                    "SalesDiscountCapPercent",
                    "UpdatedAtUtc",
                    "UpdatedBy",
                },
                values: new object[]
                {
                    new Guid("c4000000-0000-0000-0000-000000000017"),
                    90,
                    20,
                    new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc),
                    new Guid("00000000-0000-0000-0000-000000000000"),
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PlatformCommercialSettings");
        }
    }
}
