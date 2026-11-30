using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ClientMobileAccess",
                table: "TenantPlanLimits",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClientMobileAccessLostAtUtc",
                table: "TenantPlanLimits",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ClientPortalAccess",
                table: "TenantPlanLimits",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClientPortalAccessLostAtUtc",
                table: "TenantPlanLimits",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CrmMobileAccess",
                table: "TenantPlanLimits",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CrmMobileAccessLostAtUtc",
                table: "TenantPlanLimits",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PlatformApplicationAccessPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformApplicationAccessPolicies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlatformApplicationAccessPolicyChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Setting = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Before = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    After = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformApplicationAccessPolicyChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlatformApplicationAccessPolicyChanges_PlatformApplicationAccessPolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "PlatformApplicationAccessPolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformApplicationAccessPolicyChanges_AtUtc",
                table: "PlatformApplicationAccessPolicyChanges",
                column: "AtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_PlatformApplicationAccessPolicyChanges_PolicyId",
                table: "PlatformApplicationAccessPolicyChanges",
                column: "PolicyId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlatformApplicationAccessPolicyChanges");

            migrationBuilder.DropTable(
                name: "PlatformApplicationAccessPolicies");

            migrationBuilder.DropColumn(
                name: "ClientMobileAccess",
                table: "TenantPlanLimits");

            migrationBuilder.DropColumn(
                name: "ClientMobileAccessLostAtUtc",
                table: "TenantPlanLimits");

            migrationBuilder.DropColumn(
                name: "ClientPortalAccess",
                table: "TenantPlanLimits");

            migrationBuilder.DropColumn(
                name: "ClientPortalAccessLostAtUtc",
                table: "TenantPlanLimits");

            migrationBuilder.DropColumn(
                name: "CrmMobileAccess",
                table: "TenantPlanLimits");

            migrationBuilder.DropColumn(
                name: "CrmMobileAccessLostAtUtc",
                table: "TenantPlanLimits");
        }
    }
}
