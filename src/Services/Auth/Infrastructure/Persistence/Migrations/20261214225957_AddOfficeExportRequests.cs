using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOfficeExportRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ExportReleasedUntilUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExportRequestPendingSinceUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExportWindowExtendedUntilUtc",
                table: "Tenants",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "OfficeExportPolicies",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ReleaseDays = table.Column<int>(type: "int", nullable: false),
                    ReminderDays = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfficeExportPolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "OfficeExportRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                    OfficeTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OfficeState = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Purpose = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RequestedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    LastAlertAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResolvedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReleasedUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeclineReason = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    OperatorNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfficeExportRequests", x => x.Id);
                }
            );

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[]
                {
                    "Id",
                    "AllowedActorTypes",
                    "Code",
                    "Description",
                    "GatedModule",
                    "IsAssignableByTenant",
                    "IsCustomerPortal",
                    "IsDangerous",
                    "IsReserved",
                    "Module",
                    "PlatformOnly",
                },
                values: new object[]
                {
                    new Guid("5d0c2f6e-8f0b-4e52-9d1b-6a1f2c7be940"),
                    "PlatformAdmin",
                    "platform.tenants.exports.release",
                    "Release or decline the data export requests of locked and closed offices",
                    null,
                    false,
                    false,
                    false,
                    false,
                    "platform",
                    true,
                }
            );

            migrationBuilder.UpdateData(
                table: "Tenants",
                keyColumn: "Id",
                keyValue: new Guid("8f58a521-4c25-4d91-9f4e-7ad5df14c001"),
                columns: new[]
                {
                    "ExportReleasedUntilUtc",
                    "ExportRequestPendingSinceUtc",
                    "ExportWindowExtendedUntilUtc",
                },
                values: new object[] { null, null, null }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OfficeExportRequests_OfficeTenantId_RequestedAtUtc",
                table: "OfficeExportRequests",
                columns: new[] { "OfficeTenantId", "RequestedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OfficeExportRequests_Status_LastAlertAtUtc",
                table: "OfficeExportRequests",
                columns: new[] { "Status", "LastAlertAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "UX_OfficeExportRequests_Pending",
                table: "OfficeExportRequests",
                column: "OfficeTenantId",
                unique: true,
                filter: "[Status] = 'Pending'"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "OfficeExportPolicies");

            migrationBuilder.DropTable(name: "OfficeExportRequests");

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("5d0c2f6e-8f0b-4e52-9d1b-6a1f2c7be940")
            );

            migrationBuilder.DropColumn(name: "ExportReleasedUntilUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "ExportRequestPendingSinceUtc", table: "Tenants");

            migrationBuilder.DropColumn(name: "ExportWindowExtendedUntilUtc", table: "Tenants");
        }
    }
}
