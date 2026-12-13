using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Quotas;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Domain.Analytics;
using TaxVision.Signature.Domain.Audit;
using TaxVision.Signature.Domain.Categories;
using TaxVision.Signature.Domain.Consents;
using TaxVision.Signature.Domain.Delivery;
using TaxVision.Signature.Domain.Permissions;
using TaxVision.Signature.Domain.Profiles;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.RateLimiting;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Domain.Templates;
using TaxVision.Signature.Domain.Validation;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Signature todo lo de una oficina purgada, hijas primero. Corre dentro de la
/// transacción del consumidor. Los PDF (originales, sellados, certificados) solo se borran como referencias: los
/// binarios los purga CloudStorage. La evidencia ESIGN (auditoría y consentimientos) no se toca: no tiene FK hacia las
/// solicitudes, así que se conserva sin frenar el borrado del resto.
/// </summary>
public sealed class SignatureTenantPurgeParticipant(SignatureDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Signature";

    public string Service => ServiceName;

    /// <summary>Tablas con TenantId que se borran (sus hijas sin TenantId caen con ellas).</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(SignedDocumentDelivery),
        typeof(SignatureRequest),
        typeof(SignatureTemplate),
        typeof(TenantSignatureCategory),
        typeof(SignatureProfile),
        typeof(DocumentValidationRecord),
        typeof(SignatureAnalyticsSnapshot),
        typeof(SignatureAnalyticsSealedRequest),
        typeof(TenantSignatureSettings),
        typeof(TenantSignatureLimits),
        typeof(CustomerEmailProjection),
        typeof(FileMetadataRef),
        typeof(SignerRoleAuditSnapshot),
        typeof(TenantBrandingRef),
        typeof(TenantLogoRef),
        typeof(AuthzUserPermissionsProjection),
        typeof(AuthzRolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(QuotaReservation),
        typeof(QuotaCounter),
        typeof(TenantTimeZoneProjection),
        typeof(CustomerAssignmentProjection),
    ];

    /// <summary>Tablas con TenantId que no se borran, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Registro legal (evidencia ESIGN), decisión del dueño.
            [typeof(SignatureAuditEvent)] = TenantPurgeLegalExceptions.LegalRecords,
            // CP-19: queda como prueba; ConsentEventRetentionJob le quita IP y navegador al vencer el plazo.
            [typeof(ConsentEvent)] = TenantPurgeLegalExceptions.LegalRecords,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await PurgeRequestsAsync(tenantId, ct);
        deleted += await PurgeTemplatesAsync(tenantId, ct);

        deleted += await Delete(db.SignatureCategories, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.SignatureProfiles, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.DocumentValidationRecords, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.SignatureAnalyticsSnapshots, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.SignatureAnalyticsSealedRequests, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.TenantSignatureSettings, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.TenantSignatureLimits, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.CustomerEmailProjections, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.FileMetadataRefs, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.SignerRoleAuditSnapshots, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.TenantBrandingRefs, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.TenantLogoRefs, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.AuthzUserPermissionsProjections, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.AuthzRolePermissionsProjections, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.TenantPlanCodeProjections, x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.Set<QuotaReservation>(), x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.Set<QuotaCounter>(), x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.Set<TenantTimeZoneProjection>(), x => x.TenantId == tenantId, ct);
        deleted += await Delete(db.CustomerAssignmentProjections, x => x.TenantId == tenantId, ct);
        await StampRetainedConsentsAsync(tenantId, ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    // CP-19: marca la fecha de la purga en los consentimientos conservados. Idempotente.
    private Task<int> StampRetainedConsentsAsync(Guid tenantId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return db
            .ConsentEvents.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.TenantPurgedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.TenantPurgedAtUtc, now), ct);
    }

    // Solicitudes con sus firmantes, campos, documentos, copias y entregas.
    private async Task<long> PurgeRequestsAsync(Guid tenantId, CancellationToken ct)
    {
        var requests = db.SignatureRequests.IgnoreQueryFilters().Where(r => r.TenantId == tenantId);
        var signers = db.Signers.IgnoreQueryFilters().Where(s => requests.Any(r => r.Id == s.SignatureRequestId));
        var documents = db
            .RequestDocuments.IgnoreQueryFilters()
            .Where(d => requests.Any(r => r.Id == d.SignatureRequestId));
        var deliveries = db.SignedDocumentDeliveries.IgnoreQueryFilters().Where(d => d.TenantId == tenantId);

        long deleted = 0;
        deleted += await Delete(db.Set<SignedFieldValue>(), v => signers.Any(s => s.Id == v.SignerId), ct);
        deleted += await Delete(
            db.SignatureFields,
            f => signers.Any(s => s.Id == f.SignerId) || documents.Any(d => d.Id == f.DocumentId),
            ct
        );
        deleted += await Delete(db.SignerDocumentViews, v => signers.Any(s => s.Id == v.SignerId), ct);
        deleted += await Delete(db.SignerDocumentCompletions, c => signers.Any(s => s.Id == c.SignerId), ct);
        deleted += await Delete(db.SignerVerificationChallenges, c => signers.Any(s => s.Id == c.SignerId), ct);
        deleted += await Delete(
            db.PreparerFields,
            f => requests.Any(r => r.Id == f.SignatureRequestId) || documents.Any(d => d.Id == f.DocumentId),
            ct
        );
        deleted += await Delete(db.Set<DeliveryItem>(), i => deliveries.Any(d => d.Id == i.DeliveryId), ct);
        deleted += await deliveries.ExecuteDeleteAsync(ct);
        deleted += await signers.ExecuteDeleteAsync(ct);
        deleted += await Delete(db.Set<CustomerFileCopy>(), c => requests.Any(r => r.Id == c.SignatureRequestId), ct);
        deleted += await documents.ExecuteDeleteAsync(ct);
        deleted += await requests.ExecuteDeleteAsync(ct);
        return deleted;
    }

    // Plantillas con sus documentos, campos y roles.
    private async Task<long> PurgeTemplatesAsync(Guid tenantId, CancellationToken ct)
    {
        var templates = db.SignatureTemplates.IgnoreQueryFilters().Where(t => t.TenantId == tenantId);

        long deleted = 0;
        deleted += await Delete(db.TemplateFields, f => templates.Any(t => t.Id == f.SignatureTemplateId), ct);
        deleted += await Delete(db.TemplatePreparerFields, f => templates.Any(t => t.Id == f.SignatureTemplateId), ct);
        deleted += await Delete(db.TemplateSignerSlots, s => templates.Any(t => t.Id == s.SignatureTemplateId), ct);
        deleted += await Delete(db.TemplateDocuments, d => templates.Any(t => t.Id == d.SignatureTemplateId), ct);
        // Tabla de la migración F8 fuera del modelo EF: se borra explícita para contarla.
        deleted += await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE q FROM dbo.SignatureTemplateMigrationQuarantines q
            INNER JOIN dbo.SignatureTemplates t ON t.Id = q.TemplateId
            WHERE t.TenantId = {tenantId}
            """,
            ct
        );
        deleted += await templates.ExecuteDeleteAsync(ct);
        return deleted;
    }

    private static Task<int> Delete<T>(
        IQueryable<T> set,
        System.Linq.Expressions.Expression<Func<T, bool>> filter,
        CancellationToken ct
    )
        where T : class => set.IgnoreQueryFilters().Where(filter).ExecuteDeleteAsync(ct);
}
