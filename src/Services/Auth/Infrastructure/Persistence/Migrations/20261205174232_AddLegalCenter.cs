using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLegalCenter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PublishedReason",
                table: "TermsVersions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "RequiresReacceptance",
                table: "TermsVersions",
                type: "bit",
                nullable: false,
                defaultValue: true
            );

            migrationBuilder.AddColumn<string>(
                name: "SourceMarkdown",
                table: "TermsVersions",
                type: "nvarchar(max)",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "TermsDrafts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Version = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Locale = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Markdown = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BasedOnVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TermsDrafts", x => x.Id);
                }
            );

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
                    new Guid("682b71a3-2436-48b7-88c8-6958c0b75048"),
                    "PlatformAdmin",
                    "platform.legal.read",
                    "Read terms, drafts, version history and acceptance in the Legal Center",
                    null,
                    false,
                    false,
                    false,
                    false,
                    "platform",
                    true,
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_TermsDrafts_Kind_Locale",
                table: "TermsDrafts",
                columns: new[] { "Kind", "Locale" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "TermsDrafts");

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("682b71a3-2436-48b7-88c8-6958c0b75048")
            );

            migrationBuilder.DropColumn(name: "PublishedReason", table: "TermsVersions");

            migrationBuilder.DropColumn(name: "RequiresReacceptance", table: "TermsVersions");

            migrationBuilder.DropColumn(name: "SourceMarkdown", table: "TermsVersions");
        }
    }
}
