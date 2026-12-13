using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Growth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCodeDiscountCapSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CodeDiscountCapSettings",
                schema: "codes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MaxPercentageBasisPoints = table.Column<int>(type: "int", nullable: false),
                    MaxFixedAmountCents = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(7)", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodeDiscountCapSettings", x => x.Id);
                }
            );

            migrationBuilder.InsertData(
                schema: "codes",
                table: "CodeDiscountCapSettings",
                columns: new[]
                {
                    "Id",
                    "MaxFixedAmountCents",
                    "MaxPercentageBasisPoints",
                    "UpdatedAtUtc",
                    "UpdatedByUserId",
                },
                values: new object[]
                {
                    new Guid("e3fbf907-4a9e-4224-a3ea-c93fd3965cf9"),
                    10000L,
                    5000,
                    new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc),
                    new Guid("00000000-0000-0000-0000-000000000000"),
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "CodeDiscountCapSettings", schema: "codes");
        }
    }
}
