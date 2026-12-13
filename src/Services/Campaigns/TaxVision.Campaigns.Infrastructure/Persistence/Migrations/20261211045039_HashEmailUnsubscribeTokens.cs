using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HashEmailUnsubscribeTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailUnsubscribeTokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmailUnsubscribeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TokenHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailUnsubscribeTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmailUnsubscribeTokens_EmailUnsubscribes_EmailUnsubscribeId",
                        column: x => x.EmailUnsubscribeId,
                        principalTable: "EmailUnsubscribes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_EmailUnsubscribeTokens_EmailUnsubscribeId",
                table: "EmailUnsubscribeTokens",
                column: "EmailUnsubscribeId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_EmailUnsubscribeTokens_TenantId",
                table: "EmailUnsubscribeTokens",
                column: "TenantId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_EmailUnsubscribeTokens_TokenHash",
                table: "EmailUnsubscribeTokens",
                column: "TokenHash",
                unique: true
            );

            // CA-23: los enlaces ya enviados siguen sirviendo; se guarda el hash del token (SHA-256 de sus bytes
            // UTF-8, en hexadecimal mayúscula, igual que EmailUnsubscribe.HashToken) y el token en claro se borra.
            migrationBuilder.Sql(
                """
                INSERT INTO [EmailUnsubscribeTokens] ([Id], [EmailUnsubscribeId], [TokenHash], [IssuedAtUtc], [TenantId])
                SELECT NEWID(), [Id], CONVERT(nvarchar(64), HASHBYTES('SHA2_256', CAST([Token] AS varchar(64))), 2),
                       [CreatedAtUtc], [TenantId]
                FROM [EmailUnsubscribes]
                WHERE [Token] IS NOT NULL AND [Token] <> '';
                """
            );

            migrationBuilder.DropIndex(name: "IX_EmailUnsubscribes_Token", table: "EmailUnsubscribes");

            migrationBuilder.DropColumn(name: "Token", table: "EmailUnsubscribes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "EmailUnsubscribeTokens");

            migrationBuilder.AddColumn<string>(
                name: "Token",
                table: "EmailUnsubscribes",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: ""
            );

            // El token en claro no se puede recuperar: cada fila recibe uno nuevo (los enlaces viejos dejan de servir).
            migrationBuilder.Sql("UPDATE [EmailUnsubscribes] SET [Token] = CONVERT(nvarchar(64), NEWID());");

            migrationBuilder.CreateIndex(
                name: "IX_EmailUnsubscribes_Token",
                table: "EmailUnsubscribes",
                column: "Token",
                unique: true
            );
        }
    }
}
