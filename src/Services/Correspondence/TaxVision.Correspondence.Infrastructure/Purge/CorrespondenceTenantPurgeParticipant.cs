using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Correspondence.Domain.Audit;
using TaxVision.Correspondence.Domain.Backfill;
using TaxVision.Correspondence.Domain.Compose;
using TaxVision.Correspondence.Domain.Delivery;
using TaxVision.Correspondence.Domain.Inbox;
using TaxVision.Correspondence.Domain.Permissions;
using TaxVision.Correspondence.Domain.Projections;
using TaxVision.Correspondence.Domain.RateLimiting;
using TaxVision.Correspondence.Infrastructure.Persistence;

namespace TaxVision.Correspondence.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Correspondence todo lo de una oficina purgada, hijas primero. Los adjuntos solo se
/// borran como referencia (<c>FileId</c>); los binarios los purga CloudStorage. Conserva la auditoría del buzón
/// (decisión del dueño).
/// </summary>
public sealed class CorrespondenceTenantPurgeParticipant(CorrespondenceDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Correspondence";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(IncomingEmailAttachment),
        typeof(IncomingEmailMailbox),
        typeof(IncomingEmailRecipient),
        typeof(IncomingEmail),
        typeof(UnmatchedIncomingEmail),
        typeof(DraftAttachment),
        typeof(DraftRecipient),
        typeof(Draft),
        typeof(DeliveryNotice),
        typeof(EmailThread),
        typeof(TenantBackfillState),
        typeof(CustomerEmailAddress),
        typeof(MailboxOwnership),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
    ];

    /// <summary>Lo que se conserva, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Auditoría de la oficina, decisión del dueño.
            [typeof(CorrespondenceAuditLog)] = TenantPurgeLegalExceptions.OfficeAuditRecords,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        long deleted = 0;
        deleted += await Delete<IncomingEmailAttachment>(tenantId, ct);
        deleted += await Delete<IncomingEmailMailbox>(tenantId, ct);
        deleted += await Delete<IncomingEmailRecipient>(tenantId, ct);
        deleted += await Delete<IncomingEmail>(tenantId, ct);
        deleted += await Delete<UnmatchedIncomingEmail>(tenantId, ct);
        deleted += await Delete<DraftAttachment>(tenantId, ct);
        deleted += await Delete<DraftRecipient>(tenantId, ct);
        deleted += await Delete<Draft>(tenantId, ct);
        deleted += await Delete<DeliveryNotice>(tenantId, ct);
        deleted += await Delete<EmailThread>(tenantId, ct);
        deleted += await Delete<TenantBackfillState>(tenantId, ct);
        deleted += await Delete<CustomerEmailAddress>(tenantId, ct);
        deleted += await Delete<MailboxOwnership>(tenantId, ct);
        deleted += await Delete<UserPermissionsProjection>(tenantId, ct);
        deleted += await Delete<RolePermissionsProjection>(tenantId, ct);
        deleted += await Delete<TenantPlanCodeProjection>(tenantId, ct);
        deleted += await Delete<CustomerAssignmentProjection>(tenantId, ct);
        deleted += await Delete<TenantTimeZoneProjection>(tenantId, ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    private Task<int> Delete<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
