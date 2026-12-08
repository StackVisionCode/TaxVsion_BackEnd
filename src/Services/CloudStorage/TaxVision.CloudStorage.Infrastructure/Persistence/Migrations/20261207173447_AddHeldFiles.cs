using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHeldFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "HeldRecordingMaxBytes",
                table: "StoragePlatformSettings",
                type: "bigint",
                nullable: false,
                defaultValue: 5368709120L
            );

            migrationBuilder.AddColumn<int>(
                name: "HeldRecordingRetentionDays",
                table: "StoragePlatformSettings",
                type: "int",
                nullable: false,
                defaultValue: 30
            );

            migrationBuilder.CreateTable(
                name: "HeldFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestingService = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    OwnerType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FolderType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    OriginalName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    ObjectKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RequestJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false),
                    HeldAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HeldFiles", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_HeldFiles_Priority_HeldAtUtc",
                table: "HeldFiles",
                columns: new[] { "Priority", "HeldAtUtc" }
            );

            migrationBuilder
                .CreateIndex(
                    name: "IX_HeldFiles_TenantId_FolderType",
                    table: "HeldFiles",
                    columns: new[] { "TenantId", "FolderType" }
                )
                .Annotation("SqlServer:Include", new[] { "SizeBytes" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "HeldFiles");

            migrationBuilder.DropColumn(name: "HeldRecordingMaxBytes", table: "StoragePlatformSettings");

            migrationBuilder.DropColumn(name: "HeldRecordingRetentionDays", table: "StoragePlatformSettings");
        }
    }
}
