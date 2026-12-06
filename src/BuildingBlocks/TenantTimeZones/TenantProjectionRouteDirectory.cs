using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.TenantTimeZones;

/// <summary>
/// Existencia de la oficina leída de la proyección local (<see cref="TenantTimeZoneProjection"/>, una fila por
/// oficina, reconciliada contra Tenant). Sin llamar a Tenant: consistencia eventual.
/// </summary>
public sealed class TenantProjectionRouteDirectory(DbContext db) : ITenantRouteDirectory
{
    public Task<bool> ExistsAsync(Guid tenantId, CancellationToken ct = default) =>
        db.Set<TenantTimeZoneProjection>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(p => p.TenantId == tenantId, ct);
}

public static class TenantProjectionRouteDirectoryServiceCollectionExtensions
{
    /// <summary>Registra el directorio que usa <c>[PlatformTenantRouteGuard]</c> sobre el DbContext del servicio.</summary>
    public static IServiceCollection AddTenantProjectionRouteDirectory<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        services.AddScoped<ITenantRouteDirectory>(sp => new TenantProjectionRouteDirectory(
            sp.GetRequiredService<TDbContext>()
        ));
        return services;
    }
}
