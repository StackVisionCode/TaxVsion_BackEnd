using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRecipientPushDeviceCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DevicesAccepted",
                table: "CampaignRecipients",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DevicesAttempted",
                table: "CampaignRecipients",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DevicesAccepted",
                table: "CampaignRecipients");

            migrationBuilder.DropColumn(
                name: "DevicesAttempted",
                table: "CampaignRecipients");
        }
    }
}
