using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Signature.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SignatureQuotaEnforceByDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Decisión del dueño (2026-12-01): la cuota de firmas se hace cumplir por defecto. Una fila en Measure pasa a Enforce
            // con su historial; Off (apagado a propósito) se respeta. Sin fila, el código ya aplica Enforce.
            migrationBuilder.Sql(
                @"INSERT INTO [SignatureQuotaPolicyChanges] ([Id], [PolicyId], [Setting], [Before], [After], [Reason], [ChangedBy], [AtUtc])
SELECT NEWID(), [Id], N'Mode', N'Measure', N'Enforce', N'Owner decision 2026-12-01: enforce by default.', '00000000-0000-0000-0000-000000000000', SYSUTCDATETIME()
FROM [SignatureQuotaPolicies] WHERE [Mode] = 1;
UPDATE [SignatureQuotaPolicies] SET [Mode] = 2, [UpdatedAtUtc] = SYSUTCDATETIME() WHERE [Mode] = 1;"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sin vuelta atrás: el modo anterior queda en el historial.
        }
    }
}
