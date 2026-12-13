using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDriveProviderApps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientId",
                table: "TenantCloudConnections",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ClientId",
                table: "CloudProviderOAuthStates",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "MaskedAccount",
                table: "CloudConnectionAuditEntries",
                type: "nvarchar(320)",
                maxLength: 320,
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "DriveProviderApps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ClientId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProtectedClientSecret = table.Column<string>(
                        type: "nvarchar(2048)",
                        maxLength: 2048,
                        nullable: false
                    ),
                    SecretHint = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RetiredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriveProviderApps", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_DriveProviderApps_Provider_ClientId",
                table: "DriveProviderApps",
                columns: new[] { "Provider", "ClientId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "UX_DriveProviderApps_Current",
                table: "DriveProviderApps",
                columns: new[] { "Provider", "Status" },
                unique: true,
                filter: "[Status] = 'Current'"
            );

            // Las conexiones vivas aún guardan la cuenta: su historial la muestra enmascarada.
            migrationBuilder.Sql(
                """
                EXEC(N'UPDATE e
                SET e.MaskedAccount = LEFT(c.AccountEmail, 1) + N''***'' + SUBSTRING(c.AccountEmail, CHARINDEX(N''@'', c.AccountEmail), 316)
                FROM CloudConnectionAuditEntries e
                JOIN TenantCloudConnections c ON c.Id = e.ConnectionId
                WHERE CHARINDEX(N''@'', c.AccountEmail) > 1')
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "DriveProviderApps");

            migrationBuilder.DropColumn(name: "ClientId", table: "TenantCloudConnections");

            migrationBuilder.DropColumn(name: "ClientId", table: "CloudProviderOAuthStates");

            migrationBuilder.DropColumn(name: "MaskedAccount", table: "CloudConnectionAuditEntries");
        }
    }
}
