using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Mobile.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMobileAppAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MobileAppAccess",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClientMobileAccess = table.Column<bool>(type: "bit", nullable: true),
                    LostAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RevisionNumber = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MobileAppAccess", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "MobileAppAccessPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MobileAppAccessPolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "MobileAppAccessPolicyChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Setting = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Before = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    After = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MobileAppAccessPolicyChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MobileAppAccessPolicyChanges_MobileAppAccessPolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "MobileAppAccessPolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileAppAccess_TenantId",
                table: "MobileAppAccess",
                column: "TenantId",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileAppAccessPolicyChanges_AtUtc",
                table: "MobileAppAccessPolicyChanges",
                column: "AtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileAppAccessPolicyChanges_PolicyId",
                table: "MobileAppAccessPolicyChanges",
                column: "PolicyId"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "MobileAppAccess");

            migrationBuilder.DropTable(name: "MobileAppAccessPolicyChanges");

            migrationBuilder.DropTable(name: "MobileAppAccessPolicies");
        }
    }
}
