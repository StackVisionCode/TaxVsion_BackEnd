using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFinancialMovementEditPermissions : Migration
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
                        new Guid("3bdc688e-8ed5-46e0-848f-d79dbc395874"),
                        "TenantEmployee,TenantAdmin,PlatformAdmin",
                        "financial.movements.edit_amounts",
                        "Edit amount, direction and date of extracted transactions",
                        "financial_insights",
                        true,
                        false,
                        false,
                        false,
                        "financial_insights",
                        false,
                    },
                    {
                        new Guid("41c949fb-7296-4c10-861e-039975d06148"),
                        "TenantEmployee,TenantAdmin,PlatformAdmin",
                        "financial.movements.edit",
                        "Edit description, category and review status of extracted transactions",
                        "financial_insights",
                        true,
                        false,
                        false,
                        false,
                        "financial_insights",
                        false,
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
                keyValue: new Guid("3bdc688e-8ed5-46e0-848f-d79dbc395874")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("41c949fb-7296-4c10-861e-039975d06148")
            );
        }
    }
}
