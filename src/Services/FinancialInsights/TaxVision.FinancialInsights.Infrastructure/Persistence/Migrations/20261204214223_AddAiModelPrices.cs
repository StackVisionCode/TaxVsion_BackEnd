using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiModelPrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiModelPrices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    InputPerMillion = table.Column<decimal>(
                        type: "decimal(18,6)",
                        precision: 18,
                        scale: 6,
                        nullable: false
                    ),
                    OutputPerMillion = table.Column<decimal>(
                        type: "decimal(18,6)",
                        precision: 18,
                        scale: 6,
                        nullable: false
                    ),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    EffectiveFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiModelPrices", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_AiModelPrices_Model_EffectiveFromUtc",
                table: "AiModelPrices",
                columns: new[] { "Model", "EffectiveFromUtc" },
                unique: true
            );

            // Valor inicial: el modelo que usa el servicio (OpenAI:Model) a su precio público por millón de tokens.
            migrationBuilder.InsertData(
                table: "AiModelPrices",
                columns: new[]
                {
                    "Id",
                    "Model",
                    "InputPerMillion",
                    "OutputPerMillion",
                    "Currency",
                    "EffectiveFromUtc",
                    "UpdatedAtUtc",
                    "UpdatedByUserId",
                },
                values: new object[]
                {
                    new Guid("5d0c4a7e-3b21-4f6a-9e84-a1c2b3d4e5f6"),
                    "gpt-5.4-mini",
                    0.75m,
                    4.50m,
                    "USD",
                    new DateTime(2026, 3, 17, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
                    null,
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "AiModelPrices");
        }
    }
}
