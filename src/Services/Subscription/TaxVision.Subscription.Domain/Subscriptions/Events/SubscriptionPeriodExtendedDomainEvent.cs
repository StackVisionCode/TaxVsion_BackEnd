using BuildingBlocks.Domain;

namespace TaxVision.Subscription.Domain.Subscriptions.Events;

/// <summary>V2-F6-L17: el operador extendió el período pagado. Lleva la fecha de fin anterior y la nueva.</summary>
public sealed record SubscriptionPeriodExtendedDomainEvent(
    Guid TenantId,
    Guid TenantSubscriptionId,
    SubscriptionStatus Status,
    DateTime PreviousPeriodEndUtc,
    DateTime NewPeriodEndUtc,
    int Days,
    Guid ActorUserId,
    DateTime OccurredAtUtc
) : IDomainEvent;
