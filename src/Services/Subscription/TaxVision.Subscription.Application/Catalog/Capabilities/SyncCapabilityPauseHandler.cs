using TaxVision.Subscription.Application.Abstractions;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>
/// Recorre todas las oficinas con suscripción, una página por mensaje: encola la sincronización de cada oficina (cada
/// una en su transacción, cola local durable) y la página siguiente. Reejecutarlo es seguro: sincronizar es idempotente.
/// </summary>
public static class SyncCapabilityPauseHandler
{
    public const int PageSize = 200;

    public static async Task<int> Handle(
        SyncCapabilityPauseCommand command,
        ISubscriptionRepository subscriptions,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var tenantIds = await subscriptions.GetTenantIdsAfterAsync(command.AfterTenantId, PageSize, ct);
        foreach (var tenantId in tenantIds)
        {
            bus.TenantId = tenantId.ToString();
            await bus.PublishAsync(new SyncTenantCapabilityPauseCommand(tenantId));
        }

        bus.TenantId = null;
        if (tenantIds.Count == PageSize)
            await bus.PublishAsync(new SyncCapabilityPauseCommand(tenantIds[^1]));
        return tenantIds.Count;
    }
}
