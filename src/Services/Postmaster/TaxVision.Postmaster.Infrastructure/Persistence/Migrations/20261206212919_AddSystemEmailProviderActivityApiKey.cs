using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Postmaster.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSystemEmailProviderActivityApiKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActivityApiKeyCipher",
                table: "SystemEmailProviders",
                type: "nvarchar(max)",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ActivityApiKeyHint",
                table: "SystemEmailProviders",
                type: "nvarchar(4)",
                maxLength: 4,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "ActivityApiKeyCipher", table: "SystemEmailProviders");

            migrationBuilder.DropColumn(name: "ActivityApiKeyHint", table: "SystemEmailProviders");
        }
    }
}
