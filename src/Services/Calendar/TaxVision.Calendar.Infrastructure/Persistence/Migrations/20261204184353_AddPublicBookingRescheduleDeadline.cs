using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Calendar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPublicBookingRescheduleDeadline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // V2-F7-L03: plazo de la demo «para reprogramar»; nulo en las demás. Solo columna e índice nuevos.
            migrationBuilder.AddColumn<DateTime>(
                name: "RescheduleDeadlineUtc",
                table: "PublicBookings",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PublicBookings_RescheduleDeadline",
                table: "PublicBookings",
                column: "RescheduleDeadlineUtc",
                filter: "[RescheduleDeadlineUtc] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_PublicBookings_RescheduleDeadline", table: "PublicBookings");

            migrationBuilder.DropColumn(name: "RescheduleDeadlineUtc", table: "PublicBookings");
        }
    }
}
