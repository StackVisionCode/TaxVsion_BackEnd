using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Sms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSmsCostAndRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "EstimatedCostUsd",
                table: "smsMessages",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ProviderCost",
                table: "smsMessages",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ProviderCostCurrency",
                table: "smsMessages",
                type: "nvarchar(3)",
                maxLength: 3,
                nullable: true
            );

            migrationBuilder.AddColumn<int>(name: "Segments", table: "smsMessages", type: "int", nullable: true);

            migrationBuilder.CreateTable(
                name: "smsRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DestinationPrefix = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: false),
                    PricePerSegmentUsd = table.Column<decimal>(
                        type: "decimal(18,6)",
                        precision: 18,
                        scale: 6,
                        nullable: false
                    ),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_smsRates", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "UX_SmsRates_DestinationPrefix",
                table: "smsRates",
                column: "DestinationPrefix",
                unique: true
            );

            // Tarifa base inicial: precio por segmento de Twilio a EE. UU. (sin cargos de operador).
            migrationBuilder.InsertData(
                table: "smsRates",
                columns: new[] { "Id", "DestinationPrefix", "PricePerSegmentUsd", "UpdatedAtUtc", "UpdatedByUserId" },
                values: new object[]
                {
                    new Guid("7a3e9c41-52d8-4b6f-a1e0-3c9d8b7f6a25"),
                    "*",
                    0.0083m,
                    new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
                    null,
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "smsRates");

            migrationBuilder.DropColumn(name: "EstimatedCostUsd", table: "smsMessages");

            migrationBuilder.DropColumn(name: "ProviderCost", table: "smsMessages");

            migrationBuilder.DropColumn(name: "ProviderCostCurrency", table: "smsMessages");

            migrationBuilder.DropColumn(name: "Segments", table: "smsMessages");
        }
    }
}
