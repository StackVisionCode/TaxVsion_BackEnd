using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Calendar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingPageHostPause : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // V2-F7-L04: la pausa del anfitrión; nulas en todos los que ya existen. Solo columnas nuevas.
            migrationBuilder.AddColumn<string>(
                name: "PauseReason",
                table: "BookingPageHosts",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PausedAtUtc",
                table: "BookingPageHosts",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "PausedByUserId",
                table: "BookingPageHosts",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ResumeAtUtc",
                table: "BookingPageHosts",
                type: "datetime2",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "PauseReason", table: "BookingPageHosts");

            migrationBuilder.DropColumn(name: "PausedAtUtc", table: "BookingPageHosts");

            migrationBuilder.DropColumn(name: "PausedByUserId", table: "BookingPageHosts");

            migrationBuilder.DropColumn(name: "ResumeAtUtc", table: "BookingPageHosts");
        }
    }
}
