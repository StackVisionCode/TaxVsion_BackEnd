using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformProviderPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
                        new Guid("13ce690e-acaf-4612-be82-49979271c610"),
                        "PlatformAdmin",
                        "platform.billing.providers.manage",
                        "Change and test the platform's payment provider credentials",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("56c1cb5c-2072-47bb-978e-bbe198b22ff1"),
                        "PlatformAdmin",
                        "platform.sms.providers.manage",
                        "Change and test the platform's SMS providers and their order",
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
                keyValue: new Guid("13ce690e-acaf-4612-be82-49979271c610")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("56c1cb5c-2072-47bb-978e-bbe198b22ff1")
            );
        }
    }
}
