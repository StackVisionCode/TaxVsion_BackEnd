using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Mobile.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVehiclePhotoReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PendingPhotoFileId",
                table: "Vehicles",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PendingPhotoRequestedAtUtc",
                table: "Vehicles",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PhotoFileId",
                table: "Vehicles",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoLastFailure",
                table: "Vehicles",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PhotoUpdatedAtUtc",
                table: "Vehicles",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_PendingPhotoRequestedAtUtc",
                table: "Vehicles",
                column: "PendingPhotoRequestedAtUtc",
                filter: "[PendingPhotoRequestedAtUtc] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_PhotoFileId",
                table: "Vehicles",
                column: "PhotoFileId",
                filter: "[PhotoFileId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Vehicles_PendingPhotoRequestedAtUtc",
                table: "Vehicles");

            migrationBuilder.DropIndex(
                name: "IX_Vehicles_PhotoFileId",
                table: "Vehicles");

            migrationBuilder.DropColumn(
                name: "PendingPhotoFileId",
                table: "Vehicles");

            migrationBuilder.DropColumn(
                name: "PendingPhotoRequestedAtUtc",
                table: "Vehicles");

            migrationBuilder.DropColumn(
                name: "PhotoFileId",
                table: "Vehicles");

            migrationBuilder.DropColumn(
                name: "PhotoLastFailure",
                table: "Vehicles");

            migrationBuilder.DropColumn(
                name: "PhotoUpdatedAtUtc",
                table: "Vehicles");
        }
    }
}
