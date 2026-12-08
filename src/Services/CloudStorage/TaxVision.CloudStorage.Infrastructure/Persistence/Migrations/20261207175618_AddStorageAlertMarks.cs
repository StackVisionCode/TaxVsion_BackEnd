using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStorageAlertMarks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "HeldFilesNotifiedAtUtc",
                table: "TenantStorageLimits",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<long>(
                name: "HeldFilesSavedSinceNotice",
                table: "TenantStorageLimits",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );

            migrationBuilder.AddColumn<int>(
                name: "LastUsageAlertLevel",
                table: "TenantStorageLimits",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiryNotifiedAtUtc",
                table: "HeldFiles",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "NotifiedAtUtc",
                table: "HeldFiles",
                type: "datetime2",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "HeldFilesNotifiedAtUtc", table: "TenantStorageLimits");

            migrationBuilder.DropColumn(name: "HeldFilesSavedSinceNotice", table: "TenantStorageLimits");

            migrationBuilder.DropColumn(name: "LastUsageAlertLevel", table: "TenantStorageLimits");

            migrationBuilder.DropColumn(name: "ExpiryNotifiedAtUtc", table: "HeldFiles");

            migrationBuilder.DropColumn(name: "NotifiedAtUtc", table: "HeldFiles");
        }
    }
}
