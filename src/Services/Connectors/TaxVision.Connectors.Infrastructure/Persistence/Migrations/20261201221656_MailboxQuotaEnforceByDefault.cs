using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Connectors.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MailboxQuotaEnforceByDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Decisión del dueño (2026-12-01): el tope de buzones se hace cumplir por defecto. Una fila en Measure pasa a Enforce
            // con su historial; Off (apagado a propósito) se respeta. Sin fila, el código ya aplica Enforce.
            migrationBuilder.Sql(
                @"INSERT INTO [MailboxQuotaPolicyChanges] ([Id], [PolicyId], [Setting], [Before], [After], [Reason], [ChangedBy], [AtUtc])
SELECT NEWID(), [Id], N'Mode', N'Measure', N'Enforce', N'Owner decision 2026-12-01: enforce by default.', '00000000-0000-0000-0000-000000000000', SYSUTCDATETIME()
FROM [MailboxQuotaPolicies] WHERE [Mode] = 1;
UPDATE [MailboxQuotaPolicies] SET [Mode] = 2, [UpdatedAtUtc] = SYSUTCDATETIME() WHERE [Mode] = 1;"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sin vuelta atrás: el modo anterior queda en el historial.
        }
    }
}
