using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOwnershipTransferAndIdentitySupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MfaEnrollmentRequired",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.CreateTable(
                name: "IdentitySupportPolicies",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    MfaResetWaitHours = table.Column<int>(type: "int", nullable: false),
                    OwnerChangeWaitDays = table.Column<int>(type: "int", nullable: false),
                    TransferAcceptDays = table.Column<int>(type: "int", nullable: false),
                    TransferRevertDays = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdentitySupportPolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "IdentitySupportRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    TargetTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TargetUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NewOwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TicketNumber = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EligibleAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CloseReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdentitySupportRequests", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "OwnershipTransfers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RevertibleUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnershipTransfers", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_IdentitySupportRequests_RequestedAtUtc",
                table: "IdentitySupportRequests",
                column: "RequestedAtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_IdentitySupportRequests_TargetTenantId_Status",
                table: "IdentitySupportRequests",
                columns: new[] { "TargetTenantId", "Status" }
            );

            migrationBuilder.CreateIndex(
                name: "UX_IdentitySupportRequests_Pending",
                table: "IdentitySupportRequests",
                columns: new[] { "Kind", "TargetUserId" },
                unique: true,
                filter: "[Status] = 'Pending'"
            );

            migrationBuilder.CreateIndex(
                name: "IX_OwnershipTransfers_Status_ExpiresAtUtc",
                table: "OwnershipTransfers",
                columns: new[] { "Status", "ExpiresAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OwnershipTransfers_TenantId_CreatedAtUtc",
                table: "OwnershipTransfers",
                columns: new[] { "TenantId", "CreatedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "UX_OwnershipTransfers_Pending",
                table: "OwnershipTransfers",
                column: "TenantId",
                unique: true,
                filter: "[Status] = 'Pending'"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "IdentitySupportPolicies");

            migrationBuilder.DropTable(name: "IdentitySupportRequests");

            migrationBuilder.DropTable(name: "OwnershipTransfers");

            migrationBuilder.DropColumn(name: "MfaEnrollmentRequired", table: "Users");
        }
    }
}
