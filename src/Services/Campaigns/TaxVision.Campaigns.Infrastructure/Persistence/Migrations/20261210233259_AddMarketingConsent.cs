using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketingConsent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReplyToEmail",
                table: "OfficeFooterRefs",
                type: "nvarchar(320)",
                maxLength: 320,
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "SubscribedChannels",
                table: "Contacts",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            // D-74: los contactos que ya existían siguen recibiendo correo hasta que se den de baja (Email = 1).
            // El SMS nunca se marca aquí: sin prueba no hay SMS de marketing.
            migrationBuilder.Sql(
                "EXEC sp_executesql N'UPDATE [Contacts] SET [SubscribedChannels] = 1 "
                    + "WHERE [Email] IS NOT NULL AND ([OptedOutChannels] & 1) = 0';"
            );

            migrationBuilder.AddColumn<string>(
                name: "Region",
                table: "CampaignRecipients",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "MarketingConsentPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SmsProofRequired = table.Column<bool>(type: "bit", nullable: false),
                    SmsWindowOpens = table.Column<TimeOnly>(type: "time", nullable: false),
                    SmsWindowCloses = table.Column<TimeOnly>(type: "time", nullable: false),
                    FallbackWindowOpens = table.Column<TimeOnly>(type: "time", nullable: false),
                    FallbackWindowCloses = table.Column<TimeOnly>(type: "time", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingConsentPolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "MarketingConsents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    Destination = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    ContactId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Source = table.Column<int>(type: "int", nullable: false),
                    DisclosureText = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Evidence = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CapturedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CapturedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingConsents", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "MarketingConsentPolicyChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Setting = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Before = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    After = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingConsentPolicyChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MarketingConsentPolicyChanges_MarketingConsentPolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "MarketingConsentPolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MarketingConsentPolicyChanges_AtUtc",
                table: "MarketingConsentPolicyChanges",
                column: "AtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MarketingConsentPolicyChanges_PolicyId",
                table: "MarketingConsentPolicyChanges",
                column: "PolicyId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MarketingConsents_TenantId_Channel_Destination",
                table: "MarketingConsents",
                columns: new[] { "TenantId", "Channel", "Destination" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MarketingConsents_TenantId_ContactId",
                table: "MarketingConsents",
                columns: new[] { "TenantId", "ContactId" },
                filter: "[ContactId] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "MarketingConsentPolicyChanges");

            migrationBuilder.DropTable(name: "MarketingConsents");

            migrationBuilder.DropTable(name: "MarketingConsentPolicies");

            migrationBuilder.DropColumn(name: "ReplyToEmail", table: "OfficeFooterRefs");

            migrationBuilder.DropColumn(name: "SubscribedChannels", table: "Contacts");

            migrationBuilder.DropColumn(name: "Region", table: "CampaignRecipients");
        }
    }
}
