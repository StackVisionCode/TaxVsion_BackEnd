using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Sms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSmsCodeSending : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CodeSending",
                table: "SmsRoutingPolicies",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "SharedNumber"
            );

            // Si ya había un número de códigos guardado, se sigue usando: el despliegue no cambia el envío.
            migrationBuilder.Sql(
                """
                EXEC(N'UPDATE p SET CodeSending = N''SeparateNumber'' FROM dbo.SmsRoutingPolicies p
                WHERE EXISTS (SELECT 1 FROM dbo.SmsProviderAccounts a
                JOIN dbo.SmsProviderAccountFields f ON f.AccountId = a.Id
                WHERE f.Name = N''codesSenderId'' AND CHARINDEX(N'','' + a.Code + N'','', N'','' + p.ProviderCodes + N'','') > 0)');
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "CodeSending", table: "SmsRoutingPolicies");
        }
    }
}
