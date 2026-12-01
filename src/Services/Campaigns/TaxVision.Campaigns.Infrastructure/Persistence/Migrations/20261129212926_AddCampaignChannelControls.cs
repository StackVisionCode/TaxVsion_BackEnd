using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCampaignChannelControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CampaignChannelControls",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ReasonNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    BlockedUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SetBy = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SetAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSignalRunId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LastSignalAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignChannelControls", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "CampaignChannelControlHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ControlId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    FromState = table.Column<int>(type: "int", nullable: false),
                    ToState = table.Column<int>(type: "int", nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ReasonNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    BlockedUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SetBy = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignChannelControlHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CampaignChannelControlHistory_CampaignChannelControls_ControlId",
                        column: x => x.ControlId,
                        principalTable: "CampaignChannelControls",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder
                .CreateIndex(
                    name: "IX_CampaignRecipients_TenantId_Channel_ContactRef",
                    table: "CampaignRecipients",
                    columns: new[] { "TenantId", "Channel", "ContactRef" }
                )
                .Annotation("SqlServer:Include", new[] { "RunId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannelControlHistory_ControlId",
                table: "CampaignChannelControlHistory",
                column: "ControlId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_CampaignChannelControlHistory_TenantId_Channel_AtUtc",
                table: "CampaignChannelControlHistory",
                columns: new[] { "TenantId", "Channel", "AtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "UX_CampaignChannelControls_TenantId_Channel",
                table: "CampaignChannelControls",
                columns: new[] { "TenantId", "Channel" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "CampaignChannelControlHistory");

            migrationBuilder.DropTable(name: "CampaignChannelControls");

            migrationBuilder.DropIndex(
                name: "IX_CampaignRecipients_TenantId_Channel_ContactRef",
                table: "CampaignRecipients"
            );
        }
    }
}
