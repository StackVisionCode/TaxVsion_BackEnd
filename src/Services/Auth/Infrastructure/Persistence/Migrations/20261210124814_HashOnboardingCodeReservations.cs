using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HashOnboardingCodeReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(name: "Code", table: "OnboardingCodeReservations", newName: "CodeHash");

            // D-63 (PW-21): los códigos guardados pasan a su huella (SHA-256 de TRIM+UPPER, igual que OnboardingCodeHash).
            migrationBuilder.Sql(
                @"EXEC sp_executesql N'UPDATE [OnboardingCodeReservations]
SET [CodeHash] = LOWER(CONVERT(varchar(64), HASHBYTES(''SHA2_256'', CAST(UPPER(LTRIM(RTRIM([CodeHash]))) AS varchar(64))), 2))
WHERE [CodeHash] IS NOT NULL AND LEN(LTRIM(RTRIM([CodeHash]))) > 0;'"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Las huellas no se pueden volver código: la columna regresa con las huellas.
            migrationBuilder.RenameColumn(name: "CodeHash", table: "OnboardingCodeReservations", newName: "Code");
        }
    }
}
