using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Subscription.Application.Abstractions;

namespace TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;

/// <summary>
/// La oficina pidió exportar sus datos o TaxOffix le respondió (Auth): mientras espera, el plazo de cierre no corre.
/// Idempotente por la fecha del pedido.
/// </summary>
public static class OfficeExportStateChangedConsumer
{
    public static async Task Handle(
        OfficeExportStateChangedIntegrationEvent evt,
        ISubscriptionRepository subscriptions,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetByTenantIdAsync(evt.OfficeTenantId, ct);
        if (
            subscription is null
            || !subscription.ApplyExportRequestState(
                evt.RequestedAtUtc,
                evt.ResolvedAtUtc,
                evt.ReleasedUntilUtc,
                DateTime.UtcNow
            )
        )
            return;

        await unitOfWork.SaveChangesAsync(ct);
    }
}
