using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEvidenceBlockAndOAuthPkce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "EvidenceBlockedAtUtc",
                table: "Files",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "UnderlyingHoldOrigin",
                table: "Files",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "CodeVerifier",
                table: "CloudProviderOAuthStates",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "EvidenceBlockedAtUtc", table: "Files");

            migrationBuilder.DropColumn(name: "UnderlyingHoldOrigin", table: "Files");

            migrationBuilder.DropColumn(name: "CodeVerifier", table: "CloudProviderOAuthStates");
        }
    }
}
