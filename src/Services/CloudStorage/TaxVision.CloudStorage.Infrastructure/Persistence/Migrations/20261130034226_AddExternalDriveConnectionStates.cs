using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalDriveConnectionStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AdminNoticePending",
                table: "TenantCloudConnections",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "GraceEndsAtUtc",
                table: "TenantCloudConnections",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "GraceWarningSentAtUtc",
                table: "TenantCloudConnections",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RevokedAtUtc",
                table: "TenantCloudConnections",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "State",
                table: "TenantCloudConnections",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Active");

            migrationBuilder.AddColumn<string>(
                name: "StateReason",
                table: "TenantCloudConnections",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SuspendedAtUtc",
                table: "TenantCloudConnections",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CloudConnectionAuditEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    FromState = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    ToState = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudConnectionAuditEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TenantExternalDriveAccess",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Entitled = table.Column<bool>(type: "bit", nullable: false),
                    DenialReason = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    RevisionNumber = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantExternalDriveAccess", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TenantCloudConnections_State_GraceEndsAtUtc",
                table: "TenantCloudConnections",
                columns: new[] { "State", "GraceEndsAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CloudConnectionAuditEntries_TenantId_OccurredAtUtc",
                table: "CloudConnectionAuditEntries",
                columns: new[] { "TenantId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TenantExternalDriveAccess_TenantId",
                table: "TenantExternalDriveAccess",
                column: "TenantId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CloudConnectionAuditEntries");

            migrationBuilder.DropTable(
                name: "TenantExternalDriveAccess");

            migrationBuilder.DropIndex(
                name: "IX_TenantCloudConnections_State_GraceEndsAtUtc",
                table: "TenantCloudConnections");

            migrationBuilder.DropColumn(
                name: "AdminNoticePending",
                table: "TenantCloudConnections");

            migrationBuilder.DropColumn(
                name: "GraceEndsAtUtc",
                table: "TenantCloudConnections");

            migrationBuilder.DropColumn(
                name: "GraceWarningSentAtUtc",
                table: "TenantCloudConnections");

            migrationBuilder.DropColumn(
                name: "RevokedAtUtc",
                table: "TenantCloudConnections");

            migrationBuilder.DropColumn(
                name: "State",
                table: "TenantCloudConnections");

            migrationBuilder.DropColumn(
                name: "StateReason",
                table: "TenantCloudConnections");

            migrationBuilder.DropColumn(
                name: "SuspendedAtUtc",
                table: "TenantCloudConnections");
        }
    }
}
