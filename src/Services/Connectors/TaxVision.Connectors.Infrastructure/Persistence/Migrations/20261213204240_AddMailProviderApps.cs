using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Connectors.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMailProviderApps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MailProviderApps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ClientId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ClientSecretCiphertext = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    ClientSecretNonce = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    ClientSecretTag = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    ClientSecretKeyVersion = table.Column<short>(type: "smallint", nullable: false),
                    SecretHint = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: false),
                    DirectoryId = table.Column<string>(type: "nvarchar(253)", maxLength: 253, nullable: true),
                    PushTopic = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    PushAudience = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    NotificationSecretCiphertext = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                    NotificationSecretNonce = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                    NotificationSecretTag = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                    NotificationSecretKeyVersion = table.Column<short>(type: "smallint", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RetiredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MailProviderApps", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MailProviderApps_Provider_ClientId",
                table: "MailProviderApps",
                columns: new[] { "Provider", "ClientId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "UX_MailProviderApps_Current",
                table: "MailProviderApps",
                columns: new[] { "Provider", "Status" },
                unique: true,
                filter: "[Status] = 'Current'"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "MailProviderApps");
        }
    }
}
