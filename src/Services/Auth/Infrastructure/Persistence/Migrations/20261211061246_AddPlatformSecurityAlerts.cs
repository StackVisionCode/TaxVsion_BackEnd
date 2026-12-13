using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformSecurityAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlatformSecurityAlerts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    SubjectTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SubjectUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SubjectIp = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true),
                    SubjectKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ReferenceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Count = table.Column<int>(type: "int", nullable: false),
                    WindowMinutes = table.Column<int>(type: "int", nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DedupeKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    DetectedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformSecurityAlerts", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "SecurityAlertPolicies",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    FailedLoginsPerAccount = table.Column<int>(type: "int", nullable: false),
                    FailedLoginsPerIp = table.Column<int>(type: "int", nullable: false),
                    FailedLoginWindowMinutes = table.Column<int>(type: "int", nullable: false),
                    AccessDeniedPerUser = table.Column<int>(type: "int", nullable: false),
                    AccessDeniedWindowMinutes = table.Column<int>(type: "int", nullable: false),
                    AlertOnPrivilegedChanges = table.Column<bool>(type: "bit", nullable: false),
                    AlertOnSupportActions = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityAlertPolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_AuthAuditLogs_Action_OccurredAtUtc",
                table: "AuthAuditLogs",
                columns: new[] { "Action", "OccurredAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformSecurityAlerts_DedupeKey",
                table: "PlatformSecurityAlerts",
                column: "DedupeKey",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformSecurityAlerts_DetectedAtUtc",
                table: "PlatformSecurityAlerts",
                column: "DetectedAtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformSecurityAlerts_Kind_SubjectKey_DetectedAtUtc",
                table: "PlatformSecurityAlerts",
                columns: new[] { "Kind", "SubjectKey", "DetectedAtUtc" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PlatformSecurityAlerts");

            migrationBuilder.DropTable(name: "SecurityAlertPolicies");

            migrationBuilder.DropIndex(name: "IX_AuthAuditLogs_Action_OccurredAtUtc", table: "AuthAuditLogs");
        }
    }
}
