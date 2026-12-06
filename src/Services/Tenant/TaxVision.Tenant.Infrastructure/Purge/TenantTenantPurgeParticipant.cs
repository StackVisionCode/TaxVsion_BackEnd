using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Domain;
using TaxVision.Tenant.Domain.Brands;
using TaxVision.Tenant.Domain.Compliance;
using TaxVision.Tenant.Domain.Permissions;
using TaxVision.Tenant.Domain.Profiles;
using TaxVision.Tenant.Domain.Purge;
using TaxVision.Tenant.Domain.RateLimiting;
using TaxVision.Tenant.Domain.Team;
using TaxVision.Tenant.Infrastructure.Persistence;

namespace TaxVision.Tenant.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Tenant las marcas, perfiles, actividad y proyecciones de una oficina purgada, hijas
/// primero. Conserva la fila de la oficina, su historial de estados y la corrida de la saga (prueba de la purga) y las
/// constancias de revelado del EFIN (auditoría de la oficina, decisión del dueño).
/// </summary>
public sealed class TenantTenantPurgeParticipant(TenantDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Tenant";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(TenantBrandAsset),
        typeof(TenantBrandColor),
        typeof(TenantBrand),
        typeof(OfficeEmailBranding),
        typeof(OfficeProfile),
        typeof(OfficeCompliance),
        typeof(ActivityEntry),
        typeof(WorkspacePreference),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(CustomerAssignmentProjection),
    ];

    /// <summary>Tablas de la oficina que no se borran, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            [typeof(TaxVision.Tenant.Domain.Tenant)] = "The office record proves the purge happened.",
            [typeof(TenantStatusChange)] = "Status history proves when the office was closed.",
            [typeof(TenantPurgeRun)] = "The purge run is the report of the purge.",
            [typeof(TenantPurgeRunStep)] = "Per-service acknowledgements of the purge run.",
            // Auditoría de la oficina (quién reveló el EFIN y cuándo; sin el EFIN).
            [typeof(EfinRevealRecord)] = TenantPurgeLegalExceptions.OfficeAuditRecords,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await Delete<TenantBrandAsset>(tenantId, ct);
        deleted += await Delete<TenantBrandColor>(tenantId, ct);
        deleted += await Delete<TenantBrand>(tenantId, ct);
        deleted += await Delete<OfficeEmailBranding>(tenantId, ct);
        deleted += await db
            .OfficeProfiles.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .OfficeCompliances.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await Delete<ActivityEntry>(tenantId, ct);
        deleted += await Delete<WorkspacePreference>(tenantId, ct);
        deleted += await Delete<UserPermissionsProjection>(tenantId, ct);
        deleted += await Delete<RolePermissionsProjection>(tenantId, ct);
        deleted += await Delete<TenantPlanCodeProjection>(tenantId, ct);
        deleted += await Delete<CustomerAssignmentProjection>(tenantId, ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    private Task<int> Delete<T>(Guid tenantId, CancellationToken ct)
        where T : BuildingBlocks.Domain.TenantEntity =>
        db.Set<T>().IgnoreQueryFilters().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
}
