using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Crea el rol de sistema Platform Owner solo en la oficina de plataforma. Sin permisos ni titulares:
    /// los permisos los pone el resync de roles de sistema al arrancar Auth; los titulares, V2-F1-L05.
    /// </summary>
    public partial class AddPlatformOwnerRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                INSERT INTO Roles (Id, TenantId, Name, Description, IsSystem, IsActive, CreatedAtUtc, PermissionsVersion, TargetActorType)
                SELECT NEWID(), '8f58a521-4c25-4d91-9f4e-7ad5df14c001', 'Platform Owner', 'Platform owner', 1, 1, SYSUTCDATETIME(), 0, NULL
                WHERE NOT EXISTS (SELECT 1 FROM Roles WHERE TenantId = '8f58a521-4c25-4d91-9f4e-7ad5df14c001' AND Name = 'Platform Owner');
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Solo si nadie lo tiene asignado.
            migrationBuilder.Sql(
                """
                DELETE rp FROM RolePermissions rp
                JOIN Roles r ON r.Id = rp.RoleId
                WHERE r.TenantId = '8f58a521-4c25-4d91-9f4e-7ad5df14c001' AND r.Name = 'Platform Owner'
                  AND NOT EXISTS (SELECT 1 FROM UserRoles ur WHERE ur.RoleId = r.Id);
                DELETE r FROM Roles r
                WHERE r.TenantId = '8f58a521-4c25-4d91-9f4e-7ad5df14c001' AND r.Name = 'Platform Owner'
                  AND NOT EXISTS (SELECT 1 FROM UserRoles ur WHERE ur.RoleId = r.Id);
                """
            );
        }
    }
}
