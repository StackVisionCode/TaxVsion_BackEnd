using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddConnectionProviderPermissions : Migration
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
                        new Guid("7aa587db-cae9-4c9b-a98c-d27ca9bf1e76"),
                        "PlatformAdmin",
                        "platform.storage.providers.manage",
                        "Change and test the Google, Microsoft and Dropbox apps that connect office drives",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("fdd0df53-8c5f-429d-8d40-747897be3c13"),
                        "PlatformAdmin",
                        "platform.connectors.providers.manage",
                        "Change and test the Google and Microsoft apps that connect office mailboxes",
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
                keyValue: new Guid("7aa587db-cae9-4c9b-a98c-d27ca9bf1e76")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("fdd0df53-8c5f-429d-8d40-747897be3c13")
            );
        }
    }
}
