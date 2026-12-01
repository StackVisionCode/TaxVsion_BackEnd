using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Connectors.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboundSendReceiptsAndDefaultSender : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsDefaultSender",
                table: "TenantEmailAccounts",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<int>(
                name: "AutomatedDailyCap",
                table: "MailboxQuotaPolicies",
                type: "int",
                nullable: false,
                defaultValue: 500
            );

            migrationBuilder.CreateTable(
                name: "OutboundSendReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Automated = table.Column<bool>(type: "bit", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ProviderMessageId = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ProviderThreadId = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    InternetMessageId = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboundSendReceipts", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OutboundSendReceipts_AccountId_CreatedAtUtc",
                table: "OutboundSendReceipts",
                columns: new[] { "AccountId", "CreatedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OutboundSendReceipts_TenantId_AccountId_IdempotencyKey",
                table: "OutboundSendReceipts",
                columns: new[] { "TenantId", "AccountId", "IdempotencyKey" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "OutboundSendReceipts");

            migrationBuilder.DropColumn(name: "IsDefaultSender", table: "TenantEmailAccounts");

            migrationBuilder.DropColumn(name: "AutomatedDailyCap", table: "MailboxQuotaPolicies");
        }
    }
}
