using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Subscription.Domain.Permissions;
using TaxVision.Subscription.Infrastructure.Persistence;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>
/// Da permisos a un usuario de prueba en la proyección y los borra al terminar: el operador ya no salta
/// <c>[HasPermission]</c>. Versión 0 = la del token de prueba.
/// </summary>
internal sealed class TestPermissionGrant : IDisposable
{
    private readonly SubscriptionApiFactory factory;
    private readonly Guid userId;

    private TestPermissionGrant(SubscriptionApiFactory factory, Guid userId)
    {
        this.factory = factory;
        this.userId = userId;
    }

    public static TestPermissionGrant Give(
        SubscriptionApiFactory factory,
        Guid tenantId,
        Guid userId,
        params string[] permissionCodes
    )
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetService<ITenantContext>()?.SetTenant(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<SubscriptionDbContext>();
        db.UserPermissionsProjections.Add(UserPermissionsProjection.Create(tenantId, userId, 0, permissionCodes, []));
        db.SaveChanges();
        return new TestPermissionGrant(factory, userId);
    }

    public void Dispose()
    {
        using var scope = factory.Services.CreateScope();
        // IgnoreQueryFilters: limpieza de la fila de prueba, buscada por su usuario.
        scope
            .ServiceProvider.GetRequiredService<SubscriptionDbContext>()
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.UserId == userId)
            .ExecuteDelete();
    }
}
