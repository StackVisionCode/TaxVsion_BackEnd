using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Un permiso reservado no da acceso, pero el techo lo rechaza: un rol personalizado que lo guarda (sembrado antes de
    /// reservarlo) no se puede invitar ni asignar (403 Role.PermissionNotAssignable). Se quita solo de los roles
    /// personalizados; los de sistema los ajusta su sincronización. Nadie pierde acceso. Idempotente.
    /// </summary>
    public partial class RemoveReservedPermissionsFromCustomRoles : Migration
    {
        public const string UpSql = """
            DELETE rp
            FROM RolePermissions rp
            JOIN Roles r ON r.Id = rp.RoleId
            JOIN Permissions p ON p.Id = rp.PermissionId
            WHERE r.IsSystem = 0 AND p.IsReserved = 1;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sin vuelta atrás: devolver un permiso reservado volvería a bloquear el rol.
        }
    }
}
