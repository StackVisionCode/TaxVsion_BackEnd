using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Domain.Feedback;
using TaxVision.Postmaster.Domain.Idempotency;
using TaxVision.Postmaster.Domain.Permissions;
using TaxVision.Postmaster.Domain.Projections;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.RateLimiting;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.Suppression;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Postmaster todo lo de una oficina purgada, hijas primero. Corre dentro de la
/// transacción del consumidor; no toca proveedores del sistema ni avisos sin correo asociado.
/// </summary>
public sealed class PostmasterTenantPurgeParticipant(PostmasterDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Postmaster";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(DeliveryFeedbackReceipt),
        typeof(DeliveryAttempt),
        typeof(SentMessageEvent),
        typeof(SentMessageRecipient),
        typeof(SentMessage),
        typeof(EmailIdempotency),
        typeof(ConnectedMailbox),
        typeof(TenantDirectoryEntry),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(ProviderHealthStatus),
        typeof(EngagementTrackingSetting),
    ];

    /// <summary>Tablas con TenantId que no se borran, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Registro legal: la dirección no vuelve a recibir correo (decisión del dueño).
            [typeof(SuppressionListEntry)] = TenantPurgeLegalExceptions.LegalRecords,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        var messages = db.SentMessages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId);
        long deleted = 0;
        deleted += await db
            .DeliveryFeedbackReceipts.Where(r => messages.Any(m => m.Id == r.SentMessageId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .DeliveryAttempts.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .SentMessageEvents.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .SentMessageRecipients.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await messages.ExecuteDeleteAsync(ct);
        deleted += await db.EmailIdempotencies.Where(i => i.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.ConnectedMailboxes.Where(m => m.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.TenantDirectory.Where(d => d.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RolePermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.ProviderHealthStatuses.Where(s => s.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.EngagementTrackingSettings.Where(s => s.TenantId == tenantId).ExecuteDeleteAsync(ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }
}
