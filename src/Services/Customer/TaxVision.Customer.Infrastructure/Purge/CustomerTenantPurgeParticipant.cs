using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Domain.Addresses;
using TaxVision.Customer.Domain.Assignments;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.ContactPoints;
using TaxVision.Customer.Domain.Employees;
using TaxVision.Customer.Domain.Erasure;
using TaxVision.Customer.Domain.FiscalProfiles;
using TaxVision.Customer.Domain.Imports;
using TaxVision.Customer.Domain.Permissions;
using TaxVision.Customer.Domain.Privacy;
using TaxVision.Customer.Domain.RateLimiting;
using TaxVision.Customer.Domain.Relations;
using TaxVision.Customer.Infrastructure.Persistence;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Customer todo lo de una oficina purgada (clientes con sus datos fiscales,
/// relaciones, importaciones, auditoría propia y proyecciones), hijas primero. Las fotos solo se borran como
/// referencia; los binarios los purga CloudStorage. No toca los catálogos de plataforma (ocupaciones y actividades).
/// </summary>
public sealed class CustomerTenantPurgeParticipant(CustomerDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Customer";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(CustomerImportRow),
        typeof(CustomerImportAttempt),
        typeof(CustomerRelationFiscalProfile),
        typeof(CustomerRelation),
        typeof(CustomerFiscalProfile),
        typeof(CustomerAddress),
        typeof(CustomerContactPoint),
        typeof(CustomerAssignment),
        typeof(DomainCustomer),
        typeof(CustomerAuditLog),
        typeof(CustomerErasureStep),
        typeof(CustomerErasure),
        typeof(PrivacyRequest),
        typeof(ArchivedClientReview),
        typeof(TenantEmployeeDirectoryEntry),
        typeof(TenantTimeZoneProjection),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Tablas con TenantId que no se borran (ninguna: los catálogos no llevan TenantId).</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } = new Dictionary<Type, string>();

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await db
            .CustomerImportRows.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerImportAttempts.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerRelationFiscalProfiles.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerRelations.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        // Antes que el cliente: lo referencia sin cascada.
        deleted += await db
            .CustomerFiscalProfiles.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerAddresses.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerContactPoints.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerAssignments.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Customers.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        // Auditoría propia de la oficina: no es excepción legal fija y no tiene trigger.
        deleted += await db
            .CustomerAuditLogs.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        // PB-07: corridas de borrado de clientes y solicitudes de privacidad.
        deleted += await db.Set<CustomerErasureStep>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<CustomerErasure>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<PrivacyRequest>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        // PB-14: constancias de la revisión mensual de archivados.
        deleted += await db.Set<ArchivedClientReview>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantEmployeeDirectoryEntries.IgnoreQueryFilters()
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
