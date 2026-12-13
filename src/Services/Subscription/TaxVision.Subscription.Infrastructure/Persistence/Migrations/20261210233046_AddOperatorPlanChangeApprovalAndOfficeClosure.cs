using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatorPlanChangeApprovalAndOfficeClosure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ClosureDueAtUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "ClosureNoticeDaysSent",
                table: "TenantSubscriptions",
                type: "int",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ClosureRequestedAtUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "ClosureExportWindowDays",
                table: "PlatformCommercialSettings",
                type: "int",
                nullable: false,
                defaultValue: 90
            );

            migrationBuilder.AddColumn<int>(
                name: "UnpaidClosureGraceDays",
                table: "PlatformCommercialSettings",
                type: "int",
                nullable: false,
                defaultValue: 30
            );

            migrationBuilder.CreateTable(
                name: "OperatorPlanChangeProposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlanCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PlanName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    BillingCycle = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Direction = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    ChargedNow = table.Column<bool>(type: "bit", nullable: false),
                    EffectiveAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ProposedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperatorPlanChangeProposals", x => x.Id);
                }
            );

            migrationBuilder.UpdateData(
                table: "PlatformCommercialSettings",
                keyColumn: "Id",
                keyValue: new Guid("c4000000-0000-0000-0000-000000000017"),
                columns: new[] { "ClosureExportWindowDays", "UnpaidClosureGraceDays" },
                values: new object[] { 90, 30 }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OperatorPlanChangeProposals_TenantId_Status",
                table: "OperatorPlanChangeProposals",
                columns: new[] { "TenantId", "Status" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "OperatorPlanChangeProposals");

            migrationBuilder.DropColumn(name: "ClosureDueAtUtc", table: "TenantSubscriptions");

            migrationBuilder.DropColumn(name: "ClosureNoticeDaysSent", table: "TenantSubscriptions");

            migrationBuilder.DropColumn(name: "ClosureRequestedAtUtc", table: "TenantSubscriptions");

            migrationBuilder.DropColumn(name: "ClosureExportWindowDays", table: "PlatformCommercialSettings");

            migrationBuilder.DropColumn(name: "UnpaidClosureGraceDays", table: "PlatformCommercialSettings");
        }
    }
}
