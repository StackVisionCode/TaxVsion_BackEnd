using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Scribe.Domain.EventMappings;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Permissions;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.RateLimiting;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Infrastructure.Persistence.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de una oficina en la base de Scribe. Sin excepciones legales. Las plantillas, layouts y
/// mapeos de sistema (TenantId NULL) no se tocan: solo se borra lo que lleva el TenantId de la oficina. Los logos se
/// borran como referencia; el binario lo purga CloudStorage.
/// </summary>
public sealed class ScribeTenantPurgeParticipant(ScribeDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Scribe";

    public string Service => ServiceName;

    /// <summary>Lo que se borra, hijas primero.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(TemplateVariableDefinition),
        typeof(EmailTemplateVersion),
        typeof(EmailTemplate),
        typeof(EmailLayoutVersion),
        typeof(EmailLayout),
        typeof(EventTemplateMapping),
        typeof(TenantEmailBrandRef),
        typeof(TenantLogoMissingNotification),
        typeof(TenantLogoRef),
        typeof(TenantProfileRef),
        typeof(TenantTimeZoneProjection),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Lo que se conserva, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Sin TenantId: logos y recursos de la plataforma.
            [typeof(SystemAssetRef)] = "Platform assets (no TenantId).",
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        var templates = db.EmailTemplates.IgnoreQueryFilters().Where(t => t.TenantId == tenantId);
        var layouts = db.EmailLayouts.IgnoreQueryFilters().Where(l => l.TenantId == tenantId);

        long deleted = await db
            .TemplateVariableDefinitions.IgnoreQueryFilters()
            .Where(d =>
                db.EmailTemplateVersions.IgnoreQueryFilters()
                    .Any(v => v.Id == d.EmailTemplateVersionId && templates.Any(t => t.Id == v.EmailTemplateId))
            )
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .EmailTemplateVersions.IgnoreQueryFilters()
            .Where(v => templates.Any(t => t.Id == v.EmailTemplateId))
            .ExecuteDeleteAsync(ct);
        deleted += await templates.ExecuteDeleteAsync(ct);
        deleted += await db
            .EmailLayoutVersions.IgnoreQueryFilters()
            .Where(v => layouts.Any(l => l.Id == v.EmailLayoutId))
            .ExecuteDeleteAsync(ct);
        deleted += await layouts.ExecuteDeleteAsync(ct);
        deleted += await db
            .EventTemplateMappings.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await ByTenant<TenantEmailBrandRef>(tenantId, ct);
        deleted += await ByTenant<TenantLogoMissingNotification>(tenantId, ct);
        deleted += await ByTenant<TenantLogoRef>(tenantId, ct);
        deleted += await ByTenant<TenantProfileRef>(tenantId, ct);
        deleted += await ByTenant<TenantTimeZoneProjection>(tenantId, ct);
        deleted += await ByTenant<UserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<RolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);
        return new TenantPurgeOutcome(deleted);
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
