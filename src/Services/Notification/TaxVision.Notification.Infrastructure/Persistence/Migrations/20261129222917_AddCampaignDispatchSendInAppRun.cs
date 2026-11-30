using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Notification.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCampaignDispatchSendInAppRun : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CampaignId",
                table: "CampaignDispatchSends",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RunId",
                table: "CampaignDispatchSends",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CampaignDispatchSends_TenantId_ProviderMessageId_InApp",
                table: "CampaignDispatchSends",
                columns: new[] { "TenantId", "ProviderMessageId" },
                filter: "[RunId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CampaignDispatchSends_TenantId_ProviderMessageId_InApp",
                table: "CampaignDispatchSends");

            migrationBuilder.DropColumn(
                name: "CampaignId",
                table: "CampaignDispatchSends");

            migrationBuilder.DropColumn(
                name: "RunId",
                table: "CampaignDispatchSends");
        }
    }
}
