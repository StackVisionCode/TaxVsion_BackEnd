using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformAccessReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlatformAccessReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    KeepCount = table.Column<int>(type: "int", nullable: false),
                    RevokeCount = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformAccessReviews", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "PlatformAccessReviewDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReviewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Decision = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformAccessReviewDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlatformAccessReviewDecisions_PlatformAccessReviews_ReviewId",
                        column: x => x.ReviewId,
                        principalTable: "PlatformAccessReviews",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAccessReviewDecisions_ReviewId_UserId",
                table: "PlatformAccessReviewDecisions",
                columns: new[] { "ReviewId", "UserId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAccessReviewDecisions_UserId",
                table: "PlatformAccessReviewDecisions",
                column: "UserId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAccessReviews_ReviewedAtUtc",
                table: "PlatformAccessReviews",
                column: "ReviewedAtUtc"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PlatformAccessReviewDecisions");

            migrationBuilder.DropTable(name: "PlatformAccessReviews");
        }
    }
}
