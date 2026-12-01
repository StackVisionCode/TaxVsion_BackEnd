using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFreeChannelPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FreeChannelPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    PushPerDay = table.Column<int>(type: "int", nullable: false),
                    PushPerSevenDays = table.Column<int>(type: "int", nullable: false),
                    InAppPerDay = table.Column<int>(type: "int", nullable: false),
                    InAppPerSevenDays = table.Column<int>(type: "int", nullable: false),
                    PushQuietHoursStart = table.Column<TimeOnly>(type: "time", nullable: false),
                    PushQuietHoursEnd = table.Column<TimeOnly>(type: "time", nullable: false),
                    MinimumRecurrenceHours = table.Column<int>(type: "int", nullable: false),
                    DeviceFreshnessDays = table.Column<int>(type: "int", nullable: false),
                    InvalidTokenSignalEnabled = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FreeChannelPolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "FreeChannelPolicyChanges",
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
                    table.PrimaryKey("PK_FreeChannelPolicyChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FreeChannelPolicyChanges_FreeChannelPolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "FreeChannelPolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_FreeChannelPolicyChanges_AtUtc",
                table: "FreeChannelPolicyChanges",
                column: "AtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_FreeChannelPolicyChanges_PolicyId",
                table: "FreeChannelPolicyChanges",
                column: "PolicyId"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "FreeChannelPolicyChanges");

            migrationBuilder.DropTable(name: "FreeChannelPolicies");
        }
    }
}
