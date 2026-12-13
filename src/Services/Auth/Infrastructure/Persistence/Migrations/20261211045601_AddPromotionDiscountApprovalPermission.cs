using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPromotionDiscountApprovalPermission : Migration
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
                    new Guid("3362f7ed-aa21-420c-bc8b-e97e30aae5c7"),
                    "PlatformAdmin",
                    "platform.promotions.discounts.approve",
                    "Approve promo code discounts above the cap, rule changes on live codes, and the cap itself",
                    null,
                    false,
                    false,
                    false,
                    false,
                    "platform",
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
                keyValue: new Guid("3362f7ed-aa21-420c-bc8b-e97e30aae5c7")
            );
        }
    }
}
