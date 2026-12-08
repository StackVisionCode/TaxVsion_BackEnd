using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPortalRecordingsPermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[]
                {
                    "Id",
                    "AllowedActorTypes",
                    "Code",
                    "Description",
                    "GatedModule",
                    "IsAssignableByTenant",
                    "IsCustomerPortal",
                    "IsDangerous",
                    "IsReserved",
                    "Module",
                    "PlatformOnly",
                },
                values: new object[]
                {
                    new Guid("7aa0579b-a9fa-4bad-b118-3d542586a89f"),
                    "CustomerPortal",
                    "portal.recordings.view",
                    "The client can see the recordings and transcripts of their calls and meetings",
                    null,
                    true,
                    true,
                    false,
                    false,
                    "portal",
                    false,
                }
            );

            // Los clientes que ya existen quedan bloqueados igual que los nuevos (PermissionCatalog.InitialDeniesFor).
            // Va antes del resync del rol, que publica los permisos ya sin este.
            migrationBuilder.Sql(
                """
                INSERT INTO [UserPermissionDenies] ([UserId], [PermissionId], [DeniedAtUtc], [DeniedByUserId], [Reason], [ExpiresAtUtc])
                SELECT u.[Id], '7aa0579b-a9fa-4bad-b118-3d542586a89f', SYSUTCDATETIME(), NULL, N'Off by default', NULL
                FROM [Users] AS u
                WHERE u.[ActorType] = N'CustomerPortal';
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("7aa0579b-a9fa-4bad-b118-3d542586a89f")
            );
        }
    }
}
