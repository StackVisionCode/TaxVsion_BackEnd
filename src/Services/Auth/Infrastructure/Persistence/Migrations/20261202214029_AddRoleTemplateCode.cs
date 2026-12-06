using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRoleTemplateCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TemplateCode",
                table: "Roles",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_Roles_TenantId_TemplateCode",
                table: "Roles",
                columns: new[] { "TenantId", "TemplateCode" },
                unique: true,
                filter: "[TemplateCode] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Roles_TenantId_TemplateCode", table: "Roles");

            migrationBuilder.DropColumn(name: "TemplateCode", table: "Roles");
        }
    }
}
