using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCampaignScheduleFundsPause : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FundsPausedAtUtc",
                table: "CampaignSchedules",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "UnfundedSlotUtc",
                table: "CampaignSchedules",
                type: "datetime2",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "FundsPausedAtUtc", table: "CampaignSchedules");

            migrationBuilder.DropColumn(name: "UnfundedSlotUtc", table: "CampaignSchedules");
        }
    }
}
