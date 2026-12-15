using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Application.Subscriptions.Abstractions;
using TaxVision.Auth.Domain.Audit;
using Wolverine;

namespace TaxVision.Auth.Application.Subscriptions.IntegrationEvents;

/// <summary>
/// Corte/reactivación de acceso por facturación (plan de Expiración/Dunning, Fase 2). Consume el
/// ciclo de vida de la suscripción y, cuando entra en <c>Suspended</c>/<c>Cancelled</c>/<c>Expired</c>, marca el tenant
/// como bloqueado por billing y REVOCA todas sus sesiones vivas (staff y clientes por igual — la
/// revocación no filtra por actor). Los gates de login/refresh consultan el flag y devuelven
/// <c>Auth.SubscriptionInactive</c> — distinto de la suspensión admin (<c>tenant.IsActive</c>). Al volver
/// a <c>Active</c> (recuperación de pago o reactivación) se limpia el bloqueo y los usuarios re-loguean.
/// PastDue y Trialing NO cortan acceso: es la regla de Subscription (<c>SubscriptionAccess.GrantsAccess</c>).
/// La anti-entropía de Subscription reanuncia el estado varias veces al día: solo un cambio real de
/// <c>BillingAccessBlocked</c> audita y corta sesiones. Sin esto, cada pasada sacaba al TenantAdmin que entró a renovar.
/// </summary>
public static class TenantSubscriptionAccessConsumer
{
    private static readonly HashSet<string> AccessBlockingStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Suspended",
        // V2-F5-L14: la cancelación inmediata corta como el vencimiento; Subscription ya apaga los módulos.
        "Cancelled",
        "Expired",
    };

    public static async Task Handle(
        TenantSubscriptionStatusChangedIntegrationEvent evt,
        ITenantRegistry tenants,
        SessionAccessCutoff accessCutoff,
        IAuthAuditWriter audit,
        ISubscriptionAccessMetrics metrics,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TenantSubscriptionStatusChangedIntegrationEvent> logger,
        IMessageBus bus,
        OfficeExportWithdrawal exportWithdrawal,
        CancellationToken ct
    )
    {
        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;

        using (correlation.Push(correlationId))
        {
            // Sin proyección todavía no se sabe el valor anterior: se trata como cambio.
            var office = await tenants.GetByIdAsync(evt.TenantId, ct);
            var wasBlocked = office?.BillingAccessBlocked;

            if (AccessBlockingStatuses.Contains(evt.Status))
            {
                await tenants.SetBillingBlockedAsync(evt.TenantId, blocked: true, reason: evt.Status, ct);
                if (wasBlocked == true)
                {
                    // Suspended → Expired mueve el motivo, no el acceso.
                    await unitOfWork.SaveChangesAsync(ct);
                    return;
                }

                // A5 (G10) — igual que la suspensión administrativa: denylist + anuncio + revocación.
                // Cortar solo en la base dejaba el access token vivo hasta 15 minutos.
                var cut = await accessCutoff.CutTenantAsync(evt.TenantId, "subscription_lapsed", ct);
                var revoked = cut.Revoked;
                // Auditoría (sistema, sin userId/IP): quién no, pero sí qué/por qué/cuánto — TargetType corto.
                await audit.AddAsync(
                    AuthAuditLog.Record(
                        evt.TenantId,
                        userId: null,
                        AuthAuditAction.SubscriptionAccessBlocked,
                        success: true,
                        ipAddress: null,
                        userAgent: null,
                        correlationId,
                        targetType: "TenantSubscription",
                        targetId: evt.TenantSubscriptionId,
                        detailsJson: $$"""{"status":"{{evt.Status}}","reason":"{{evt.Reason}}","revokedSessions":{{revoked}}}"""
                    ),
                    ct
                );
                await unitOfWork.SaveChangesAsync(ct);
                metrics.RecordAccessBlocked(evt.Status);
                // APP-013: tras guardar, un SessionEnded por sesión para que Notification apague su Push.
                foreach (var session in cut.Sessions)
                    await bus.PublishAsync(
                        SessionEndedEvents.ForSession(session, "subscription_lapsed", DateTime.UtcNow, correlationId)
                    );

                logger.LogWarning(
                    "Tenant {TenantId} access blocked for billing ({Status}); revoked {Count} session(s).",
                    evt.TenantId,
                    evt.Status,
                    revoked
                );
                return;
            }

            if (string.Equals(evt.Status, "Active", StringComparison.OrdinalIgnoreCase))
            {
                if (wasBlocked == false)
                    return;

                await tenants.SetBillingBlockedAsync(evt.TenantId, blocked: false, reason: null, ct);
                // Pagó: el pedido de exportación pendiente se retira y la oficina trabaja normal.
                var withdrawn = office is { IsActive: true }
                    ? await exportWithdrawal.ApplyAsync(office, correlationId, ct)
                    : null;
                await audit.AddAsync(
                    AuthAuditLog.Record(
                        evt.TenantId,
                        userId: null,
                        AuthAuditAction.SubscriptionAccessRestored,
                        success: true,
                        ipAddress: null,
                        userAgent: null,
                        correlationId,
                        targetType: "TenantSubscription",
                        targetId: evt.TenantSubscriptionId,
                        detailsJson: $$"""{"reason":"{{evt.Reason}}"}"""
                    ),
                    ct
                );
                await unitOfWork.SaveChangesAsync(ct);
                if (withdrawn is not null)
                    await bus.PublishAsync(withdrawn);
                metrics.RecordAccessRestored();

                logger.LogInformation("Tenant {TenantId} billing access restored (Active).", evt.TenantId);
            }
        }
    }
}
