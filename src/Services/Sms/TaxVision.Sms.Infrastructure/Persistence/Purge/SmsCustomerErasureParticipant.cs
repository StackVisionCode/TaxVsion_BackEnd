using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace TaxVision.Sms.Infrastructure.Persistence.Purge;

/// <summary>
/// PB-07: los SMS del cliente quedan sin cuerpo, nombre ni número (se conservan estado, segmentos y costo, que
/// respaldan el cobro del wallet); se borran sus adjuntos y las proyecciones del cliente. La baja (STOP) se conserva con
/// su número: es la prueba TCPA. Solo esa oficina; idempotente.
/// </summary>
public sealed class SmsCustomerErasureParticipant(SmsDbContext db) : ICustomerErasureParticipant
{
    public const string ServiceName = "Sms";
    public const string RetainedOptOut = "OptOut";

    public string Service => ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var messages = db
            .SmsMessages.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && m.CustomerId == customerId);

        long deleted = await db
            .SmsMedia.IgnoreQueryFilters()
            .Where(media => messages.Any(m => m.Id == media.SmsMessageId))
            .ExecuteDeleteAsync(ct);

        var now = DateTime.UtcNow;
        long anonymized = await messages
            .Where(m => m.Body != "" || m.RecipientName != null || m.To != "" || m.FailureReason != null)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(m => m.Body, "")
                        .SetProperty(m => m.RecipientName, (string?)null)
                        .SetProperty(m => m.To, "")
                        .SetProperty(m => m.FailureReason, (string?)null)
                        .SetProperty(m => m.UpdatedAtUtc, now),
                ct
            );

        deleted += await db
            .CustomerContactPolicyProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        var retained = await db
            .SmsOptOuts.IgnoreQueryFilters()
            .AnyAsync(o => o.TenantId == tenantId && o.CustomerId == customerId, ct)
            ? new[] { RetainedOptOut }
            : [];
        return new CustomerErasureOutcome(anonymized, deleted, Retained: retained);
    }
}
