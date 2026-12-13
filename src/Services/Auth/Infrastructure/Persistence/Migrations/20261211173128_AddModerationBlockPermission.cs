using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddModerationBlockPermission : Migration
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
                values: new object[]
                {
                    new Guid("6f0f2f0e-5f0b-4a53-9d0e-0c7c6a1b7d52"),
                    "PlatformAdmin",
                    "cloudstorage.moderation.block",
                    "Block any office file and preserve it as evidence",
                    "documents",
                    false,
                    false,
                    false,
                    false,
                    "cloudstorage",
                    true,
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("6f0f2f0e-5f0b-4a53-9d0e-0c7c6a1b7d52")
            );
        }
    }
}
