using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>
/// Alinea una oficina con las capacidades pausadas: pausa los add-ons que solo dan capacidades pausadas (sin cobro),
/// reanuda los que vuelven (fecha corrida, ciclo de la base) y cancela los que vuelven sin base. Guarda antes de
/// publicar y siempre pide el recálculo: la capacidad también puede venir del plan o de una excepción.
/// </summary>
public static class SyncTenantCapabilityPauseHandler
{
    private const string BaseEndedReason = "Base subscription ended";

    public static async Task<Result> Handle(
        SyncTenantCapabilityPauseCommand command,
        ICapabilityAvailabilityRepository capabilities,
        ISubscriptionRepository subscriptions,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ILogger<SyncTenantCapabilityPauseCommand> logger,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetByTenantIdAsync(command.TenantId, ct);
        if (subscription is null)
            return Result.Success();

        var pausedKeys = await capabilities.GetPausedKeysAsync(ct);
        var nowUtc = DateTime.UtcNow;
        var superseded = new List<string>();
        var changed = 0;

        foreach (var addOn in await tenantAddOns.GetByTenantIdForUpdateAsync(command.TenantId, ct))
        {
            if (!addOn.CountsAsOwned)
                continue;
            var definition = await addOnDefinitions.GetByIdAsync(addOn.AddOnDefinitionId, ct);
            if (definition is null)
                continue;

            var fullyPaused = definition.IsFullyPausedBy(pausedKeys);
            if (fullyPaused && addOn.IsLive)
            {
                var paused = addOn.Pause(Guid.Empty, nowUtc);
                if (paused.IsFailure)
                    return paused;
                superseded.AddRange(paused.Value);
                changed++;
            }
            else if (!fullyPaused && addOn.Status == AddOnStatus.Paused)
            {
                var back = Bring(addOn, definition, subscription, nowUtc);
                if (back.IsFailure)
                    return back;
                changed++;
            }
        }

        if (changed > 0)
            await unitOfWork.SaveChangesAsync(ct);

        bus.TenantId = command.TenantId.ToString();
        await bus.PublishRenewalChargesSupersededAsync(command.TenantId, superseded, Guid.NewGuid().ToString("N"));
        await bus.PublishAsync(new RecalculateEntitlementsCommand(command.TenantId));

        if (changed > 0)
            logger.LogInformation(
                "Capability pause sync changed {Count} add-on(s) of tenant {TenantId}.",
                changed,
                command.TenantId
            );
        return Result.Success();
    }

    // Vuelve: sin base que siga se cancela; si no, se reanuda y toma el ciclo y el precio vigentes de la base.
    private static Result Bring(
        TenantAddOn addOn,
        AddOnDefinition definition,
        TenantSubscription subscription,
        DateTime nowUtc
    )
    {
        if (ExtraBilling.Decide(subscription.Status) == ExtraBillingDecision.Cancel)
            return addOn.CancelActive(BaseEndedReason, Guid.Empty, nowUtc);

        var resumed = addOn.Resume(Guid.Empty, nowUtc);
        if (resumed.IsFailure || addOn.BillingCycle == subscription.BillingCycle)
            return resumed;

        var price = definition.ResolveUnitPrice(subscription.BillingCycle, addOn.Quantity);
        return price.IsFailure
            ? Result.Success()
            : addOn.RepriceForNextRenewal(subscription.BillingCycle, price.Value, Guid.Empty, nowUtc);
    }
}
