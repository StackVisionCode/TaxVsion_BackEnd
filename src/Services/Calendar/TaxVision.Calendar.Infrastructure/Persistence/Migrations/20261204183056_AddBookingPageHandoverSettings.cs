using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Calendar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingPageHandoverSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // V2-F7-L02/L03: valores iniciales de las páginas que ya existen (7 días de carga, 72 h para reprogramar).
            migrationBuilder.AddColumn<int>(
                name: "LoadWindowDays",
                table: "BookingPages",
                type: "int",
                nullable: false,
                defaultValue: 7
            );

            migrationBuilder.AddColumn<int>(
                name: "RescheduleDeadlineHours",
                table: "BookingPages",
                type: "int",
                nullable: false,
                defaultValue: 72
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "LoadWindowDays", table: "BookingPages");

            migrationBuilder.DropColumn(name: "RescheduleDeadlineHours", table: "BookingPages");
        }
    }
}
