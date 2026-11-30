using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Signature.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSignatureFooterPolicyAndVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FooterMode",
                table: "TenantSignatureSettings",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FooterMode",
                table: "TemplateDocuments",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PublicReference",
                table: "SignatureRequests",
                type: "nvarchar(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FooterMode",
                table: "RequestDocuments",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FormHint",
                table: "RequestDocuments",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TitleFormHint",
                table: "DocumentValidationRecords",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_SignatureRequests_PublicReference",
                table: "SignatureRequests",
                column: "PublicReference",
                unique: true,
                filter: "[PublicReference] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RequestDocuments_DocumentHashPost",
                table: "RequestDocuments",
                column: "DocumentHashPost");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_SignatureRequests_PublicReference",
                table: "SignatureRequests");

            migrationBuilder.DropIndex(
                name: "IX_RequestDocuments_DocumentHashPost",
                table: "RequestDocuments");

            migrationBuilder.DropColumn(
                name: "FooterMode",
                table: "TenantSignatureSettings");

            migrationBuilder.DropColumn(
                name: "FooterMode",
                table: "TemplateDocuments");

            migrationBuilder.DropColumn(
                name: "PublicReference",
                table: "SignatureRequests");

            migrationBuilder.DropColumn(
                name: "FooterMode",
                table: "RequestDocuments");

            migrationBuilder.DropColumn(
                name: "FormHint",
                table: "RequestDocuments");

            migrationBuilder.DropColumn(
                name: "TitleFormHint",
                table: "DocumentValidationRecords");
        }
    }
}
