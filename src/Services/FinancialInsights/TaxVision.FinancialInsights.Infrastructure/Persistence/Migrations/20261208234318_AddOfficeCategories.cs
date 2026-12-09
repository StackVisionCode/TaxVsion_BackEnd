using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOfficeCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OfficeCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ArchivedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ArchivedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfficeCategories", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "OfficeCategoryPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Limit = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfficeCategoryPolicies", x => x.Id);
                }
            );

            migrationBuilder.InsertData(
                table: "OfficeCategoryPolicies",
                columns: new[] { "Id", "Limit", "UpdatedAtUtc", "UpdatedByUserId" },
                values: new object[]
                {
                    new Guid("7d1f6c1e-3b0a-4f5e-9c55-0f2a6f1b9a01"),
                    30,
                    new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OfficeCategories_TenantId_NormalizedName",
                table: "OfficeCategories",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "OfficeCategories");

            migrationBuilder.DropTable(name: "OfficeCategoryPolicies");
        }
    }
}
