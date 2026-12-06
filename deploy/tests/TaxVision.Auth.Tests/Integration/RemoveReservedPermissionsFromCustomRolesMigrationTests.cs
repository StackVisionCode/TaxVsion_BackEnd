using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Migrations;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// Un permiso reservado no da acceso, pero el techo lo rechaza: un rol personalizado que lo guarda deja de poder
/// invitarse o asignarse (403 Role.PermissionNotAssignable). La migración lo quita de los roles personalizados y deja
/// los de sistema a su sincronización. Cada prueba deshace su transacción.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class RemoveReservedPermissionsFromCustomRolesMigrationTests
{
    [Fact]
    public async Task Custom_roles_lose_only_their_reserved_permissions()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var reserved = await PermissionIdAsync(db, reserved: true);
        var grantable = await PermissionIdAsync(db, reserved: false);
        var custom = await AddRoleAsync(db, PlatformTenant.Id, isSystem: false, reserved, grantable);
        var system = await AddRoleAsync(db, PlatformTenant.Id, isSystem: true, reserved);

        await db.Database.ExecuteSqlRawAsync(RemoveReservedPermissionsFromCustomRoles.UpSql);

        Assert.Equal([grantable], await PermissionsOfAsync(db, custom));
        Assert.Equal([reserved], await PermissionsOfAsync(db, system));
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Office_custom_roles_are_cleaned_too()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var reserved = await PermissionIdAsync(db, reserved: true);
        var office = await AddRoleAsync(db, Guid.NewGuid(), isSystem: false, reserved);

        await db.Database.ExecuteSqlRawAsync(RemoveReservedPermissionsFromCustomRoles.UpSql);
        await db.Database.ExecuteSqlRawAsync(RemoveReservedPermissionsFromCustomRoles.UpSql);

        Assert.Empty(await PermissionsOfAsync(db, office));
        await transaction.RollbackAsync();
    }

    private static async Task<Guid> PermissionIdAsync(AuthDbContext db, bool reserved) =>
        await db
            .Database.SqlQueryRaw<Guid>(
                reserved
                    ? "SELECT TOP 1 Id AS Value FROM Permissions WHERE IsReserved = 1 ORDER BY Code"
                    : "SELECT TOP 1 Id AS Value FROM Permissions WHERE IsReserved = 0 AND PlatformOnly = 1 ORDER BY Code"
            )
            .SingleAsync();

    private static async Task<Guid> AddRoleAsync(
        AuthDbContext db,
        Guid tenantId,
        bool isSystem,
        params Guid[] permissionIds
    )
    {
        var roleId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO Roles (Id, TenantId, Name, Description, IsSystem, IsActive, CreatedAtUtc, PermissionsVersion)
            VALUES ({roleId}, {tenantId}, {"Role "
                + roleId.ToString("N")}, {"Test role"}, {isSystem}, 1, SYSUTCDATETIME(), 1)
            """
        );
        foreach (var permissionId in permissionIds)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO RolePermissions (RoleId, PermissionId) VALUES ({roleId}, {permissionId})"
            );
        return roleId;
    }

    private static async Task<List<Guid>> PermissionsOfAsync(AuthDbContext db, Guid roleId) =>
        await db
            .Database.SqlQuery<Guid>($"SELECT PermissionId AS Value FROM RolePermissions WHERE RoleId = {roleId}")
            .ToListAsync();

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
