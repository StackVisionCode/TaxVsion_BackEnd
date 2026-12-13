using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ShareRecipientAccessCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AccessBlockedUntilUtc",
                table: "ShareRecipients",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "AccessCodeAttempts",
                table: "ShareRecipients",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "AccessCodeExpiresAtUtc",
                table: "ShareRecipients",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AccessCodeHash",
                table: "ShareRecipients",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "AccessCodeIssuedAtUtc",
                table: "ShareRecipients",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "AccessGrantExpiresAtUtc",
                table: "ShareRecipients",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AccessGrantHash",
                table: "ShareRecipients",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AccessBlockedUntilUtc", table: "ShareRecipients");

            migrationBuilder.DropColumn(name: "AccessCodeAttempts", table: "ShareRecipients");

            migrationBuilder.DropColumn(name: "AccessCodeExpiresAtUtc", table: "ShareRecipients");

            migrationBuilder.DropColumn(name: "AccessCodeHash", table: "ShareRecipients");

            migrationBuilder.DropColumn(name: "AccessCodeIssuedAtUtc", table: "ShareRecipients");

            migrationBuilder.DropColumn(name: "AccessGrantExpiresAtUtc", table: "ShareRecipients");

            migrationBuilder.DropColumn(name: "AccessGrantHash", table: "ShareRecipients");
        }
    }
}
