using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GrantOfficeMailboxRoleToEmployees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // D-53 (CN-04): el buzón de la oficina pasa a darse por persona con el rol de sistema
            // "Office Mailbox Access". Cada oficina lo recibe y se asigna a quien hoy tiene "Employee",
            // así nadie pierde el acceso al quitarlo del bundle. Idempotente.
            migrationBuilder.Sql(
                """
                INSERT INTO dbo.Roles (Id, TenantId, Name, Description, IsSystem, IsActive, CreatedAtUtc, PermissionsVersion)
                SELECT NEWID(), e.TenantId, N'Office Mailbox Access', N'Reads the office''s shared mailbox.', 1, 1, SYSUTCDATETIME(), 1
                FROM dbo.Roles e
                WHERE e.IsSystem = 1 AND e.Name = N'Employee'
                  AND NOT EXISTS (SELECT 1 FROM dbo.Roles r WHERE r.TenantId = e.TenantId AND r.Name = N'Office Mailbox Access');

                INSERT INTO dbo.RolePermissions (RoleId, PermissionId)
                SELECT r.Id, 'A1000000-0000-0000-0000-0000000000C8'
                FROM dbo.Roles r
                WHERE r.IsSystem = 1 AND r.Name = N'Office Mailbox Access'
                  AND NOT EXISTS (SELECT 1 FROM dbo.RolePermissions rp WHERE rp.RoleId = r.Id AND rp.PermissionId = 'A1000000-0000-0000-0000-0000000000C8');

                INSERT INTO dbo.UserRoles (UserId, RoleId, AssignedAtUtc, AssignedByUserId)
                SELECT DISTINCT ur.UserId, m.Id, SYSUTCDATETIME(), NULL
                FROM dbo.UserRoles ur
                JOIN dbo.Roles e ON e.Id = ur.RoleId AND e.IsSystem = 1 AND e.Name = N'Employee'
                JOIN dbo.Roles m ON m.TenantId = e.TenantId AND m.IsSystem = 1 AND m.Name = N'Office Mailbox Access'
                WHERE NOT EXISTS (SELECT 1 FROM dbo.UserRoles x WHERE x.UserId = ur.UserId AND x.RoleId = m.Id);
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Solo quita lo que creó Up: las asignaciones y el rol de sistema.
            migrationBuilder.Sql(
                """
                DELETE ur FROM dbo.UserRoles ur
                JOIN dbo.Roles r ON r.Id = ur.RoleId AND r.IsSystem = 1 AND r.Name = N'Office Mailbox Access';
                DELETE rp FROM dbo.RolePermissions rp
                JOIN dbo.Roles r ON r.Id = rp.RoleId AND r.IsSystem = 1 AND r.Name = N'Office Mailbox Access';
                DELETE FROM dbo.Roles WHERE IsSystem = 1 AND Name = N'Office Mailbox Access';
                """
            );
        }
    }
}
