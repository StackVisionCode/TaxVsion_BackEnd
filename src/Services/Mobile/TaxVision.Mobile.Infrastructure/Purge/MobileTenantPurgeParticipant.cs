using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Domain.Access;
using TaxVision.Mobile.Domain.Projections;
using TaxVision.Mobile.Domain.RateLimiting;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;

namespace TaxVision.Mobile.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Mobile todo lo de una oficina purgada (viajes, vehículos, tarifas, accesos y
/// proyecciones), hijas primero. Las fotos de vehículos solo se borran como referencia; los binarios los purga
/// CloudStorage. No toca la política de plataforma ni las tarifas estándar del IRS.
/// </summary>
public sealed class MobileTenantPurgeParticipant(MobileDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Mobile";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(TripPoint),
        typeof(TripOperation),
        typeof(TripDeductionChange),
        typeof(Trip),
        typeof(MileageRate),
        typeof(MileageRetentionPolicy),
        typeof(StaffMileageAccessLog),
        typeof(Vehicle),
        typeof(MobileAppAccess),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Tablas con TenantId que no se borran (ninguna: las de plataforma no llevan TenantId).</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } = new Dictionary<Type, string>();

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await db.TripPoints.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .TripOperations.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TripDeductionChanges.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        // Antes que las tarifas: el viaje las referencia sin cascada.
        deleted += await db.Trips.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.MileageRates.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .MileageRetentionPolicies.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .StaffMileageAccessLogs.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Vehicles.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .MobileAppAccess.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<CustomerAssignmentProjection>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<TenantTimeZoneProjection>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RolePermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        return new TenantPurgeOutcome(deleted);
    }
}
