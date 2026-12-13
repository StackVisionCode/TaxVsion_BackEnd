using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSignatureRetentionAndCloudCopyDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "DeleteCloudCopies",
                table: "TenantStoragePolicies",
                type: "bit",
                nullable: false,
                defaultValue: true
            );

            migrationBuilder.AddColumn<int>(
                name: "DeleteAttempts",
                table: "TenantCloudFileCopies",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "LastDeleteAttemptAtUtc",
                table: "TenantCloudFileCopies",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LastDeleteError",
                table: "TenantCloudFileCopies",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "SignatureRequestRetentions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RetainUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LegalHold = table.Column<bool>(type: "bit", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignatureRequestRetentions", x => x.Id);
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "SignatureRequestRetentions");

            migrationBuilder.DropColumn(name: "DeleteCloudCopies", table: "TenantStoragePolicies");

            migrationBuilder.DropColumn(name: "DeleteAttempts", table: "TenantCloudFileCopies");

            migrationBuilder.DropColumn(name: "LastDeleteAttemptAtUtc", table: "TenantCloudFileCopies");

            migrationBuilder.DropColumn(name: "LastDeleteError", table: "TenantCloudFileCopies");
        }
    }
}
