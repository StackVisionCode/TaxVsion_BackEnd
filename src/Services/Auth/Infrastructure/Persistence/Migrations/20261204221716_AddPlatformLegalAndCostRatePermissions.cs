using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformLegalAndCostRatePermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000182"),
                column: "IsReserved",
                value: true
            );

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[]
                {
                    "Id",
                    "AllowedActorTypes",
                    "Code",
                    "Description",
                    "GatedModule",
                    "IsAssignableByTenant",
                    "IsCustomerPortal",
                    "IsDangerous",
                    "IsReserved",
                    "Module",
                    "PlatformOnly",
                },
                values: new object[,]
                {
                    {
                        new Guid("9c0f9594-d5a7-4610-a980-1ba8c5aeba1d"),
                        "PlatformAdmin",
                        "platform.cost_rates.manage",
                        "Edit the platform's internal cost rates (AI model prices and SMS rates)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("a115ec1a-3f63-48b7-b79b-b60d20ab9d60"),
                        "PlatformAdmin",
                        "platform.legal.dmca.read",
                        "Read DMCA notices and their status",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("b0cf9c78-82a8-4bb7-8d54-96c10b99c07a"),
                        "PlatformAdmin",
                        "platform.legal.dmca.manage",
                        "Record DMCA notices and block or reinstate the affected files",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("9c0f9594-d5a7-4610-a980-1ba8c5aeba1d")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("a115ec1a-3f63-48b7-b79b-b60d20ab9d60")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("b0cf9c78-82a8-4bb7-8d54-96c10b99c07a")
            );

            migrationBuilder.UpdateData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000182"),
                column: "IsReserved",
                value: false
            );
        }
    }
}
