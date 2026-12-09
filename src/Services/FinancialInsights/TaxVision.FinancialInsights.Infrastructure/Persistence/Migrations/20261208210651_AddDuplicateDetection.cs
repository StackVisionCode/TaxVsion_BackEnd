using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDuplicateDetection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "ImportDocuments",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ReviewReason",
                table: "ImportDocuments",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_ImportDocuments_TenantId_ContentHash",
                table: "ImportDocuments",
                columns: new[] { "TenantId", "ContentHash" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_ImportDocuments_TenantId_ContentHash", table: "ImportDocuments");

            migrationBuilder.DropColumn(name: "ContentHash", table: "ImportDocuments");

            migrationBuilder.DropColumn(name: "ReviewReason", table: "ImportDocuments");
        }
    }
}
