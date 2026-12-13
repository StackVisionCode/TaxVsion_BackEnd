using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Customer.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStaffPrivacyRequestsAndArchivedClientReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ArchivedClientReviewYears",
                table: "PrivacySettings",
                type: "int",
                nullable: false,
                defaultValue: 7
            );

            migrationBuilder.AlterColumn<Guid>(
                name: "CustomerId",
                table: "PrivacyRequests",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier"
            );

            migrationBuilder.AddColumn<string>(
                name: "StaffDisplayName",
                table: "PrivacyRequests",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "StaffEmail",
                table: "PrivacyRequests",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "StaffUserId",
                table: "PrivacyRequests",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Subject",
                table: "PrivacyRequests",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Client"
            );

            migrationBuilder.CreateTable(
                name: "ArchivedClientReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Period = table.Column<int>(type: "int", nullable: false),
                    StaleCount = table.Column<int>(type: "int", nullable: false),
                    InactiveYears = table.Column<int>(type: "int", nullable: false),
                    CutoffUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchivedClientReviews", x => x.Id);
                }
            );

            migrationBuilder.UpdateData(
                table: "PrivacySettings",
                keyColumn: "Id",
                keyValue: 1,
                column: "ArchivedClientReviewYears",
                value: 7
            );

            migrationBuilder.CreateIndex(
                name: "IX_PrivacyRequests_TenantId_StaffUserId",
                table: "PrivacyRequests",
                columns: new[] { "TenantId", "StaffUserId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ArchivedClientReviews_TenantId_Period",
                table: "ArchivedClientReviews",
                columns: new[] { "TenantId", "Period" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ArchivedClientReviews");

            migrationBuilder.DropIndex(name: "IX_PrivacyRequests_TenantId_StaffUserId", table: "PrivacyRequests");

            migrationBuilder.DropColumn(name: "ArchivedClientReviewYears", table: "PrivacySettings");

            migrationBuilder.DropColumn(name: "StaffDisplayName", table: "PrivacyRequests");

            migrationBuilder.DropColumn(name: "StaffEmail", table: "PrivacyRequests");

            migrationBuilder.DropColumn(name: "StaffUserId", table: "PrivacyRequests");

            migrationBuilder.DropColumn(name: "Subject", table: "PrivacyRequests");

            migrationBuilder.AlterColumn<Guid>(
                name: "CustomerId",
                table: "PrivacyRequests",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true
            );
        }
    }
}
