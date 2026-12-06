using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Tenant.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantPurgeSaga : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TenantPurgeRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RequestedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastRequestedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    StalledAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantPurgeRuns", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "TenantPurgeRunSteps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Service = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedRecords = table.Column<long>(type: "bigint", nullable: true),
                    DeletedFiles = table.Column<int>(type: "int", nullable: true),
                    RetainedLegalExceptions = table.Column<string>(
                        type: "nvarchar(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantPurgeRunSteps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TenantPurgeRunSteps_TenantPurgeRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "TenantPurgeRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_TenantPurgeRuns_StalledAtUtc_LastRequestedAtUtc",
                table: "TenantPurgeRuns",
                columns: new[] { "StalledAtUtc", "LastRequestedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_TenantPurgeRuns_TenantId",
                table: "TenantPurgeRuns",
                column: "TenantId",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_TenantPurgeRunSteps_RunId_Service",
                table: "TenantPurgeRunSteps",
                columns: new[] { "RunId", "Service" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "TenantPurgeRunSteps");

            migrationBuilder.DropTable(name: "TenantPurgeRuns");
        }
    }
}
