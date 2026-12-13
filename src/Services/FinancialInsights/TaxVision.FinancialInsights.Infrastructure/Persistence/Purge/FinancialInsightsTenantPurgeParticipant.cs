using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de una oficina en la base de Financial Insights. Sin excepciones legales. Los estados de
/// cuenta importados solo se borran como referencia (FileId); el binario lo purga CloudStorage.
/// </summary>
public sealed class FinancialInsightsTenantPurgeParticipant(FinancialInsightsDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "FinancialInsights";

    public string Service => ServiceName;

    /// <summary>Lo que se borra, hijas primero.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(FinancialMovementChange),
        typeof(MovementExportRecord),
        typeof(FinancialMovement),
        typeof(ImportDocument),
        typeof(ImportBatch),
        typeof(AiProcessingReservation),
        typeof(OfficeCategory),
        typeof(CustomerAssignmentProjection),
        typeof(CustomerDirectoryProjection),
        typeof(TenantTimeZoneProjection),
        typeof(TenantDirectoryProjection),
        typeof(TenantEntitlementsProjection),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
    ];

    /// <summary>Lo que se conserva, con su motivo (nada).</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } = new Dictionary<Type, string>();

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        long deleted = await ByTenant<FinancialMovementChange>(tenantId, ct);
        deleted += await ByTenant<MovementExportRecord>(tenantId, ct);
        deleted += await ByTenant<FinancialMovement>(tenantId, ct);
        deleted += await db
            .ImportDocuments.IgnoreQueryFilters()
            .Where(d =>
                d.TenantId == tenantId
                || db.ImportBatches.IgnoreQueryFilters().Any(b => b.Id == d.BatchId && b.TenantId == tenantId)
            )
            .ExecuteDeleteAsync(ct);
        deleted += await ByTenant<ImportBatch>(tenantId, ct);
        deleted += await ByTenant<AiProcessingReservation>(tenantId, ct);
        deleted += await ByTenant<OfficeCategory>(tenantId, ct);
        deleted += await ByTenant<CustomerAssignmentProjection>(tenantId, ct);
        deleted += await ByTenant<CustomerDirectoryProjection>(tenantId, ct);
        deleted += await ByTenant<TenantTimeZoneProjection>(tenantId, ct);
        deleted += await ByTenant<TenantDirectoryProjection>(tenantId, ct);
        deleted += await ByTenant<TenantEntitlementsProjection>(tenantId, ct);
        deleted += await ByTenant<UserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<RolePermissionsProjection>(tenantId, ct);
        return new TenantPurgeOutcome(deleted);
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
