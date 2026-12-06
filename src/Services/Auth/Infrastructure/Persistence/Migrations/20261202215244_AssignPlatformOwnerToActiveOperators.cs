using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// V2-F1-L05 (DV2-02): rol Platform Owner a cada operador activo de la oficina de plataforma que no lo tenga,
    /// sin IDs fijos. Sube su PermissionsVersion y limpia PermissionsBackfilledAt para que el backfill de arranque
    /// publique su UserRolesChanged. Idempotente.
    /// </summary>
    public partial class AssignPlatformOwnerToActiveOperators : Migration
    {
        public const string UpSql = """
            DECLARE @owner uniqueidentifier = (
                SELECT TOP 1 Id FROM Roles
                WHERE TenantId = '8f58a521-4c25-4d91-9f4e-7ad5df14c001' AND Name = N'Platform Owner' AND IsSystem = 1);
            IF @owner IS NOT NULL
            BEGIN
                DECLARE @granted TABLE (UserId uniqueidentifier PRIMARY KEY);
                INSERT INTO UserRoles (UserId, RoleId, AssignedAtUtc, AssignedByUserId)
                OUTPUT inserted.UserId INTO @granted
                SELECT u.Id, @owner, SYSUTCDATETIME(), NULL
                FROM Users u
                WHERE u.TenantId = '8f58a521-4c25-4d91-9f4e-7ad5df14c001'
                    AND u.ActorType = 'PlatformAdmin'
                    AND u.IsActive = 1
                    AND NOT EXISTS (SELECT 1 FROM UserRoles ur WHERE ur.UserId = u.Id AND ur.RoleId = @owner);
                UPDATE u SET PermissionsVersion = u.PermissionsVersion + 1, PermissionsBackfilledAt = NULL
                FROM Users u JOIN @granted g ON g.UserId = u.Id;
            END
            """;

        // Solo las filas de la migración: las concesiones por el endpoint llevan AssignedByUserId.
        public const string DownSql = """
            DECLARE @owner uniqueidentifier = (
                SELECT TOP 1 Id FROM Roles
                WHERE TenantId = '8f58a521-4c25-4d91-9f4e-7ad5df14c001' AND Name = N'Platform Owner' AND IsSystem = 1);
            IF @owner IS NOT NULL
            BEGIN
                DECLARE @revoked TABLE (UserId uniqueidentifier PRIMARY KEY);
                DELETE FROM UserRoles
                OUTPUT deleted.UserId INTO @revoked
                WHERE RoleId = @owner AND AssignedByUserId IS NULL;
                UPDATE u SET PermissionsVersion = u.PermissionsVersion + 1, PermissionsBackfilledAt = NULL
                FROM Users u JOIN @revoked r ON r.UserId = u.Id;
            END
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);
    }
}
