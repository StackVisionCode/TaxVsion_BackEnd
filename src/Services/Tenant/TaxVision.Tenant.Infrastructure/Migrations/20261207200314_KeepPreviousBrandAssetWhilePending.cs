using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Tenant.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class KeepPreviousBrandAssetWhilePending : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_TenantBrandAssets_TenantBrandId_Key", table: "TenantBrandAssets");

            migrationBuilder.CreateIndex(
                name: "IX_TenantBrandAssets_TenantBrandId_Key_Status",
                table: "TenantBrandAssets",
                columns: new[] { "TenantBrandId", "Key", "Status" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TenantBrandAssets_TenantBrandId_Key_Status",
                table: "TenantBrandAssets"
            );

            migrationBuilder.CreateIndex(
                name: "IX_TenantBrandAssets_TenantBrandId_Key",
                table: "TenantBrandAssets",
                columns: new[] { "TenantBrandId", "Key" },
                unique: true
            );
        }
    }
}
