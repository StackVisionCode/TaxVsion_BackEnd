using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeedVehiclePhotosFolderPolicy : Migration
    {
        private static readonly Guid PolicyId = new("3122619d-cdd2-48df-95a2-4e82d2a95c9a");

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Foto del vehículo (VEH-002, VEH-009): mismas columnas que Avatars, 8 MB, sin tipos ni tamaño del plan.
            // Sin fila en UploadSizePolicies: sin excepción decide la carpeta. InsertData y no HasData, como D-37.
            migrationBuilder.InsertData(
                table: "FolderFilePolicies",
                columns: new[]
                {
                    "Id",
                    "FolderType",
                    "MaxSizeBytes",
                    "AllowedExtensions",
                    "UsesPlanFileTypes",
                    "UsesPlanFileSize",
                    "UpdatedByUserId",
                    "UpdatedAtUtc",
                },
                values: new object[]
                {
                    PolicyId,
                    "VehiclePhotos",
                    8388608L,
                    ".jpg,.jpeg,.png,.webp",
                    false,
                    false,
                    Guid.Empty,
                    new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(table: "FolderFilePolicies", keyColumn: "Id", keyValue: PolicyId);
        }
    }
}
