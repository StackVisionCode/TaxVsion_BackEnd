using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access;

/// <summary>
/// Lleva <c>access.client_mobile</c> de la foto de derechos a la proyección local. Idempotente por revisión; la fecha de
/// pérdida es la del evento, así Auth y Mobile calculan la misma gracia sin hablar entre ellos.
/// </summary>
public static class MobileAppAccessConsumer
{
    public static async Task Handle(
        TenantEntitlementsChangedIntegrationEvent evt,
        IMobileAppAccessRepository accesses,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        ICorrelationContext correlation,
        ILogger<MobileAppAccess> logger,
        CancellationToken ct
    )
    {
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var access = await accesses.GetAsync(evt.TenantId, ct);
            if (access is null)
            {
                access = MobileAppAccess.Create(evt.TenantId, now);
                await accesses.AddAsync(access, ct);
            }

            var value = ReadClientMobileAccess(evt);
            var applied = access.ApplyEntitlement(value, evt.RevisionNumber, GrantsAccess(evt), evt.OccurredOn, now);
            await unitOfWork.SaveChangesAsync(ct);
            logger.LogInformation(
                "MobileAppAccess for tenant {TenantId}: client_mobile {Value}, revision {Revision}, applied {Applied}.",
                evt.TenantId,
                value?.ToString() ?? "inherited",
                evt.RevisionNumber,
                applied
            );
        }
    }

    /// <summary>Clave ausente o ilegible = heredado (null).</summary>
    public static bool? ReadClientMobileAccess(TenantEntitlementsChangedIntegrationEvent evt) =>
        evt.EntitlementValues.TryGetValue(MobileAppAccess.EntitlementKey, out var raw)
        && bool.TryParse(raw, out var included)
            ? included
            : null;

    // Sin GrantsAccess (mensaje viejo) se usa el estado: suspendida o vencida no da acceso.
    private static bool GrantsAccess(TenantEntitlementsChangedIntegrationEvent evt) =>
        evt.GrantsAccess
        ?? !(
            string.Equals(evt.SubscriptionStatus, "Suspended", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evt.SubscriptionStatus, "Expired", StringComparison.OrdinalIgnoreCase)
        );
}
