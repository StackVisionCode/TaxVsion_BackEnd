using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Subscriptions.Events;
using Wolverine;

namespace TaxVision.Subscription.Application.Subscriptions.DomainEvents;

/// <summary>
/// PRC-01: si el cambio de edición agendado por una migración de suscriptores cambia el precio del ciclo de la oficina,
/// sale también el aviso de precio (uno por oficina). Cascada por el outbox, después de guardar lo agendado. Sin cambio
/// de precio no publica nada.
/// </summary>
public static class SubscriptionPriceChangeScheduledDomainEventHandler
{
    public static SubscriptionPriceChangeScheduledIntegrationEvent? Handle(
        SubscriptionVersionChangeScheduledDomainEvent scheduled,
        Envelope envelope
    ) =>
        scheduled.PriceChange is { Changes: true } price
            ? new SubscriptionPriceChangeScheduledIntegrationEvent
            {
                TenantId = scheduled.TenantId,
                CorrelationId = envelope.CorrelationId ?? string.Empty,
                ConceptKind = nameof(PriceConceptKind.Plan),
                ConceptCode = scheduled.PlanCode,
                ConceptName = scheduled.PlanName ?? scheduled.PlanCode,
                BillingCycle = price.Cycle.ToString(),
                CurrentAmountCents = price.CurrentCents,
                NewAmountCents = price.NewCents,
                Currency = price.Currency,
                EffectiveAtUtc = scheduled.EffectiveAtUtc,
                MigrationId = scheduled.MigrationId,
            }
            : null;
}
