using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Domain.Subscriptions.Events;
using Wolverine;

namespace TaxVision.Subscription.Application.Subscriptions.DomainEvents;

/// <summary>
/// V2-F6-L17: el aviso a la oficina de que su período se extendió. Viaja por el canal de estado con el motivo
/// PeriodExtended (estado y estado previo iguales) y la nueva fecha de fin. Cascada por el outbox.
/// </summary>
public static class SubscriptionPeriodExtendedDomainEventHandler
{
    public static TenantSubscriptionStatusChangedIntegrationEvent Handle(
        SubscriptionPeriodExtendedDomainEvent extended,
        Envelope envelope
    ) =>
        new()
        {
            TenantId = extended.TenantId,
            TenantSubscriptionId = extended.TenantSubscriptionId,
            Status = extended.Status.ToString(),
            PreviousStatus = extended.Status.ToString(),
            Reason = nameof(SubscriptionChangeReason.PeriodExtended),
            ActorUserId = extended.ActorUserId,
            CorrelationId = envelope.CorrelationId ?? string.Empty,
            AccessEndsAtUtc = extended.NewPeriodEndUtc,
        };
}
