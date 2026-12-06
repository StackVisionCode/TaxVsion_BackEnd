using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnforcePlatformAuthorizationByDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Orden del dueño: el modo nace en Enforce. Solo pasa la fila inicial que nadie cambió; la versión 2
            // hace que la copia de Redis se reescriba al arrancar Auth.
            migrationBuilder.Sql(
                """
                IF EXISTS (SELECT 1 FROM [PlatformAuthorizationPolicies]
                           WHERE [Id] = '0c6a5e2f-7b31-4d8e-a9f4-00000000a11d' AND [Version] = 1
                             AND [GlobalMode] = N'Legacy' AND [ServiceModesJson] = N'{}'
                             AND [ChangedByUserId] = '00000000-0000-0000-0000-000000000000')
                BEGIN
                    UPDATE [PlatformAuthorizationPolicies]
                    SET [GlobalMode] = N'Enforce', [Version] = 2, [Reason] = N'Enforce by default',
                        [ChangedAtUtc] = SYSUTCDATETIME()
                    WHERE [Id] = '0c6a5e2f-7b31-4d8e-a9f4-00000000a11d';

                    INSERT INTO [PlatformAuthorizationPolicyChanges]
                        ([Id], [PolicyId], [Version], [Before], [After], [Reason], [ChangedByUserId], [AtUtc])
                    VALUES
                        (NEWID(), '0c6a5e2f-7b31-4d8e-a9f4-00000000a11d', 2,
                         N'{"globalMode":"Legacy","serviceModes":{}}', N'{"globalMode":"Enforce","serviceModes":{}}',
                         N'Enforce by default', '00000000-0000-0000-0000-000000000000', SYSUTCDATETIME());
                END
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Vuelve a Legacy solo si nadie cambió el modo después. En caliente, la vuelta atrás es el endpoint.
            migrationBuilder.Sql(
                """
                IF EXISTS (SELECT 1 FROM [PlatformAuthorizationPolicies]
                           WHERE [Id] = '0c6a5e2f-7b31-4d8e-a9f4-00000000a11d' AND [Version] = 2
                             AND [Reason] = N'Enforce by default')
                BEGIN
                    DELETE FROM [PlatformAuthorizationPolicyChanges]
                    WHERE [PolicyId] = '0c6a5e2f-7b31-4d8e-a9f4-00000000a11d' AND [Version] = 2;
                    UPDATE [PlatformAuthorizationPolicies]
                    SET [GlobalMode] = N'Legacy', [Version] = 1, [Reason] = N'Initial mode'
                    WHERE [Id] = '0c6a5e2f-7b31-4d8e-a9f4-00000000a11d';
                END
                """
            );
        }
    }
}
