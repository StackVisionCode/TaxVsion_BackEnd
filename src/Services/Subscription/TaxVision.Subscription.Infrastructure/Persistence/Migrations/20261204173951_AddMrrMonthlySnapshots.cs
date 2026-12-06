using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMrrMonthlySnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MrrMonthlySnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MonthStartUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Currency = table.Column<string>(type: "nchar(3)", fixedLength: true, maxLength: 3, nullable: false),
                    MrrCents = table.Column<long>(type: "bigint", nullable: false),
                    PayingOffices = table.Column<int>(type: "int", nullable: false),
                    NewCents = table.Column<long>(type: "bigint", nullable: false),
                    ExpansionCents = table.Column<long>(type: "bigint", nullable: false),
                    ContractionCents = table.Column<long>(type: "bigint", nullable: false),
                    ChurnCents = table.Column<long>(type: "bigint", nullable: false),
                    TakenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MrrMonthlySnapshots", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "MrrMonthlySnapshotOffices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MrrCents = table.Column<long>(type: "bigint", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MrrMonthlySnapshotOffices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MrrMonthlySnapshotOffices_MrrMonthlySnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "MrrMonthlySnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MrrMonthlySnapshotOffices_SnapshotId_TenantId",
                table: "MrrMonthlySnapshotOffices",
                columns: new[] { "SnapshotId", "TenantId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_MrrMonthlySnapshots_MonthStartUtc_Currency",
                table: "MrrMonthlySnapshots",
                columns: new[] { "MonthStartUtc", "Currency" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "MrrMonthlySnapshotOffices");

            migrationBuilder.DropTable(name: "MrrMonthlySnapshots");
        }
    }
}
