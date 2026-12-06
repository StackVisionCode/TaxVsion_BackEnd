using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Documents.Domain.Branding;
using TaxVision.Documents.Domain.Generations;
using TaxVision.Documents.Domain.Offices;
using TaxVision.Documents.Domain.Permissions;
using TaxVision.Documents.Domain.RateLimiting;
using TaxVision.Documents.Domain.ValueObjects;
using TaxVision.Documents.Infrastructure.Persistence;

namespace TaxVision.Documents.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra todo lo de la oficina en la base de Documents salvo los recibos que TaxOffix le emitió
/// (<see cref="TenantPurgeLegalExceptions.TaxOffixSaasReceipts"/>). Los PDF los purga CloudStorage; aquí solo se borran
/// las filas con sus <c>FileId</c>.
/// </summary>
public sealed class DocumentsTenantPurgeParticipant(DocumentsDbContext db) : ITenantPurgeParticipant
{
    // Tipos de generación que se conservan por la excepción legal.
    private static readonly DocumentType SaasReceipt = DocumentType.Create("SaaSReceipt").Value;
    private static readonly DocumentType OnboardingReceipt = DocumentType.Create("OnboardingReceipt").Value;

    /// <summary>Entidades con TenantId que se borran (de DocumentGenerations, solo lo que no es recibo).</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(DocumentGeneration),
        typeof(DocumentBranding),
        typeof(TenantLogoRef),
        typeof(OfficeLanguageRef),
        typeof(TenantTimeZoneProjection),
        typeof(AuthzUserPermissionsProjection),
        typeof(AuthzRolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Entidades con TenantId que se conservan enteras (los recibos son filas de DocumentGenerations).</summary>
    public static IReadOnlyList<Type> RetainedEntities { get; } = [];

    public string Service => "Documents";

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        var generations = db.DocumentGenerations.IgnoreQueryFilters().Where(g => g.TenantId == tenantId);
        var receipts = generations.Where(g => g.DocumentType == SaasReceipt || g.DocumentType == OnboardingReceipt);
        var others = generations.Where(g => g.DocumentType != SaasReceipt && g.DocumentType != OnboardingReceipt);

        long deleted = 0;
        deleted += await others.ExecuteDeleteAsync(ct);
        deleted += await db
            .DocumentBrandings.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantLogoRefs.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .OfficeLanguageRefs.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<TenantTimeZoneProjection>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .AuthzUserPermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .AuthzRolePermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);

        var retained = await receipts.AnyAsync(ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: retained ? [TenantPurgeLegalExceptions.TaxOffixSaasReceipts] : []
        );
    }
}
