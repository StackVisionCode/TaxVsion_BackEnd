using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Postmaster.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSuppressionIdAndAdminIdempotencyKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "Id",
                table: "SuppressionListEntries",
                type: "uniqueidentifier",
                nullable: false,
                defaultValueSql: "NEWID()"
            );

            migrationBuilder.CreateTable(
                name: "AdminIdempotencyKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperatorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Route = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    BodyHash = table.Column<string>(type: "char(64)", fixedLength: true, nullable: false),
                    ResponseStatusCode = table.Column<int>(type: "int", nullable: true),
                    ResponseJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminIdempotencyKeys", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SuppressionListEntries_Id",
                table: "SuppressionListEntries",
                column: "Id",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_AdminIdempotencyKeys_ExpiresAtUtc",
                table: "AdminIdempotencyKeys",
                column: "ExpiresAtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "UX_AdminIdempotencyKeys_Operator_Key",
                table: "AdminIdempotencyKeys",
                columns: new[] { "OperatorUserId", "Key" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "AdminIdempotencyKeys");

            migrationBuilder.DropIndex(name: "IX_SuppressionListEntries_Id", table: "SuppressionListEntries");

            migrationBuilder.DropColumn(name: "Id", table: "SuppressionListEntries");
        }
    }
}
