using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.PaymentClient.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HashPaymentLinkToken : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // PW-12: se guarda solo la huella SHA-256 del token; los enlaces vivos siguen sirviendo.
            migrationBuilder.AddColumn<string>(
                name: "TokenHash",
                table: "PaymentLinks",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.Sql(
                "EXEC sp_executesql N'UPDATE PaymentLinks SET TokenHash = CONVERT(varchar(64), HASHBYTES(''SHA2_256'', CONVERT(varchar(64), LTRIM(RTRIM(Token)))), 2)';"
            );

            migrationBuilder.DropIndex(name: "UX_PaymentLinks_Token", table: "PaymentLinks");

            migrationBuilder.DropColumn(name: "Token", table: "PaymentLinks");

            migrationBuilder.AlterColumn<string>(
                name: "TokenHash",
                table: "PaymentLinks",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(64)",
                oldUnicode: false,
                oldMaxLength: 64,
                oldNullable: true
            );

            migrationBuilder.CreateIndex(
                name: "UX_PaymentLinks_TokenHash",
                table: "PaymentLinks",
                column: "TokenHash",
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // El token no se puede recuperar: la columna vuelve con la huella y los enlaces dejan de servir.
            migrationBuilder.AddColumn<string>(
                name: "Token",
                table: "PaymentLinks",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.Sql("EXEC sp_executesql N'UPDATE PaymentLinks SET Token = TokenHash';");

            migrationBuilder.AlterColumn<string>(
                name: "Token",
                table: "PaymentLinks",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(64)",
                oldMaxLength: 64,
                oldNullable: true
            );

            migrationBuilder.DropIndex(name: "UX_PaymentLinks_TokenHash", table: "PaymentLinks");

            migrationBuilder.DropColumn(name: "TokenHash", table: "PaymentLinks");

            migrationBuilder.CreateIndex(
                name: "UX_PaymentLinks_Token",
                table: "PaymentLinks",
                column: "Token",
                unique: true
            );
        }
    }
}
