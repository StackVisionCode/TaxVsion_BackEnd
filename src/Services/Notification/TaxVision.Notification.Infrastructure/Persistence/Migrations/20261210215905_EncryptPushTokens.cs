using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Notification.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EncryptPushTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_PushDeviceTokens_TenantId_Token", table: "PushDeviceTokens");

            migrationBuilder.DropIndex(name: "IX_PushDeviceTokens_Token", table: "PushDeviceTokens");

            migrationBuilder.AlterColumn<string>(
                name: "Token",
                table: "PushDeviceTokens",
                type: "nvarchar(1024)",
                maxLength: 1024,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(400)",
                oldMaxLength: 400
            );

            migrationBuilder.AddColumn<string>(
                name: "TokenHash",
                table: "PushDeviceTokens",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: ""
            );

            // Huella de los tokens ya guardados (ASCII; igual que PushDeviceToken.HashOf). El cifrado lo hace el job.
            migrationBuilder.Sql(
                "EXEC sp_executesql N'UPDATE dbo.PushDeviceTokens SET TokenHash = CONVERT(nvarchar(64), HASHBYTES(''SHA2_256'', CAST(LTRIM(RTRIM(Token)) AS varchar(1024))), 2)';"
            );

            migrationBuilder.CreateIndex(
                name: "IX_PushDeviceTokens_TenantId_TokenHash",
                table: "PushDeviceTokens",
                columns: new[] { "TenantId", "TokenHash" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PushDeviceTokens_TokenHash",
                table: "PushDeviceTokens",
                column: "TokenHash"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_PushDeviceTokens_TenantId_TokenHash", table: "PushDeviceTokens");

            migrationBuilder.DropIndex(name: "IX_PushDeviceTokens_TokenHash", table: "PushDeviceTokens");

            migrationBuilder.DropColumn(name: "TokenHash", table: "PushDeviceTokens");

            migrationBuilder.AlterColumn<string>(
                name: "Token",
                table: "PushDeviceTokens",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(1024)",
                oldMaxLength: 1024
            );

            migrationBuilder.CreateIndex(
                name: "IX_PushDeviceTokens_TenantId_Token",
                table: "PushDeviceTokens",
                columns: new[] { "TenantId", "Token" },
                unique: true
            );

            migrationBuilder.CreateIndex(name: "IX_PushDeviceTokens_Token", table: "PushDeviceTokens", column: "Token");
        }
    }
}
