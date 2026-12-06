using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatorAttestations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OperatorNoticeVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: true),
                    Text = table.Column<string>(type: "nvarchar(max)", maxLength: 20000, nullable: false),
                    ContentHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    AuthorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PublishedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PublishedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PublishReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperatorNoticeVersions", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "OperatorAttestations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NoticeVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NoticeVersion = table.Column<int>(type: "int", nullable: false),
                    ContentHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TypedFullName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LocatedInUnitedStates = table.Column<bool>(type: "bit", nullable: false),
                    IpMasked = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SignedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LocationCorrectedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LocationCorrectionReason = table.Column<string>(
                        type: "nvarchar(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                    LocationCorrectedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperatorAttestations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OperatorAttestations_OperatorNoticeVersions_NoticeVersionId",
                        column: x => x.NoticeVersionId,
                        principalTable: "OperatorNoticeVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OperatorAttestations_NoticeVersionId",
                table: "OperatorAttestations",
                column: "NoticeVersionId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_OperatorAttestations_UserId_NoticeVersionId",
                table: "OperatorAttestations",
                columns: new[] { "UserId", "NoticeVersionId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_OperatorNoticeVersions_TenantId_Version",
                table: "OperatorNoticeVersions",
                columns: new[] { "TenantId", "Version" },
                unique: true,
                filter: "[Version] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "OperatorAttestations");

            migrationBuilder.DropTable(name: "OperatorNoticeVersions");
        }
    }
}
