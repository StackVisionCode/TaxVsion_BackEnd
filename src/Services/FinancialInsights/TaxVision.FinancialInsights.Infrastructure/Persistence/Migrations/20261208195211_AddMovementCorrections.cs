using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMovementCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // El estado nuevo nace del booleano anterior antes de quitarlo: no se pierde ninguna revisión.
            migrationBuilder.AddColumn<string>(
                name: "ReviewStatus",
                table: "FinancialMovements",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "NeedsReview"
            );

            migrationBuilder.Sql(
                "EXEC sp_executesql N'UPDATE FinancialMovements SET ReviewStatus = ''Reviewed'' WHERE RequiresReview = 0';"
            );

            migrationBuilder.DropColumn(name: "RequiresReview", table: "FinancialMovements");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastEditedAtUtc",
                table: "FinancialMovements",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "LastEditedBy",
                table: "FinancialMovements",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "FinancialMovements",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );

            migrationBuilder.CreateTable(
                name: "FinancialMovementChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MovementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Field = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    OldValue = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    NewValue = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ChangedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialMovementChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FinancialMovementChanges_FinancialMovements_MovementId",
                        column: x => x.MovementId,
                        principalTable: "FinancialMovements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_FinancialMovementChanges_MovementId",
                table: "FinancialMovementChanges",
                column: "MovementId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_FinancialMovementChanges_TenantId_MovementId",
                table: "FinancialMovementChanges",
                columns: new[] { "TenantId", "MovementId" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "FinancialMovementChanges");

            migrationBuilder.DropColumn(name: "LastEditedAtUtc", table: "FinancialMovements");

            migrationBuilder.DropColumn(name: "LastEditedBy", table: "FinancialMovements");

            migrationBuilder.DropColumn(name: "Version", table: "FinancialMovements");

            migrationBuilder.AddColumn<bool>(
                name: "RequiresReview",
                table: "FinancialMovements",
                type: "bit",
                nullable: false,
                defaultValue: true
            );

            migrationBuilder.Sql(
                "EXEC sp_executesql N'UPDATE FinancialMovements SET RequiresReview = 0 WHERE ReviewStatus <> ''NeedsReview''';"
            );

            migrationBuilder.DropColumn(name: "ReviewStatus", table: "FinancialMovements");
        }
    }
}
