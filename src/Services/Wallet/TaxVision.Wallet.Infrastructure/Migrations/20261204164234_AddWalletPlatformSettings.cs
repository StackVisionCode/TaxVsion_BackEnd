using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Wallet.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWalletPlatformSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WalletPlatformSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MaxAdjustmentMicros = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletPlatformSettings", x => x.Id);
                }
            );

            migrationBuilder.InsertData(
                table: "WalletPlatformSettings",
                columns: new[] { "Id", "MaxAdjustmentMicros", "UpdatedAtUtc", "UpdatedByUserId" },
                values: new object[]
                {
                    new Guid("c4d1a7e2-9b3f-4e58-8a6d-5f2e1b7c9d03"),
                    500000000L,
                    new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc),
                    new Guid("00000000-0000-0000-0000-000000000000"),
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "WalletPlatformSettings");
        }
    }
}
