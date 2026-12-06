using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBreakGlassMarkers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "BreakGlassActivatedAtUtc",
                table: "Users",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "BreakGlassExpiresAtUtc",
                table: "Users",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "BreakGlassReviewOverdueNotifiedAtUtc",
                table: "Users",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "BreakGlassReviewedAtUtc",
                table: "Users",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "BreakGlassReviewedByUserId",
                table: "Users",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "IsBreakGlass",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "BreakGlassActivatedAtUtc", table: "Users");

            migrationBuilder.DropColumn(name: "BreakGlassExpiresAtUtc", table: "Users");

            migrationBuilder.DropColumn(name: "BreakGlassReviewOverdueNotifiedAtUtc", table: "Users");

            migrationBuilder.DropColumn(name: "BreakGlassReviewedAtUtc", table: "Users");

            migrationBuilder.DropColumn(name: "BreakGlassReviewedByUserId", table: "Users");

            migrationBuilder.DropColumn(name: "IsBreakGlass", table: "Users");
        }
    }
}
