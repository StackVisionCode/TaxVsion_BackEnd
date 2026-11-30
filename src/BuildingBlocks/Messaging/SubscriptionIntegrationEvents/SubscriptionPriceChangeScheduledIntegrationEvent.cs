using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>
/// PRC-01 — Publicado por Subscription, uno por oficina afectada, cuando una migración explícita agenda un precio nuevo
/// del plan, de un add-on o de un tipo de asiento para su próxima renovación (con al menos 30 días de aviso). Sale por el
/// outbox después de guardar el cambio agendado. Lo consume el aviso al cliente (Notification/Scribe).
/// </summary>
[MessageIdentity("subscription.price_change_scheduled.v1")]
public sealed record SubscriptionPriceChangeScheduledIntegrationEvent : IntegrationEvent
{
    /// <summary><c>Plan</c>, <c>AddOn</c> o <c>Seat</c>.</summary>
    public required string ConceptKind { get; init; }

    /// <summary>Código del plan o del add-on, o el tipo de asiento (<c>Standard</c>, <c>Portal</c>…).</summary>
    public required string ConceptCode { get; init; }

    /// <summary>Nombre comercial para el aviso («Pro», «Storage +10 GB», «Standard seat»). Nunca un código interno.</summary>
    public required string ConceptName { get; init; }

    /// <summary><c>Monthly</c> o <c>Yearly</c>: el ciclo de lo que paga la oficina.</summary>
    public required string BillingCycle { get; init; }

    /// <summary>Lo que paga hoy por renovación, todas las unidades afectadas juntas (centavos).</summary>
    public required long CurrentAmountCents { get; init; }

    /// <summary>Lo que pagará por renovación desde <see cref="EffectiveAtUtc"/> (centavos).</summary>
    public required long NewAmountCents { get; init; }

    public required string Currency { get; init; }

    /// <summary>Unidades afectadas: asientos de ese tipo o la cantidad del add-on. 1 para el plan.</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>Primera renovación con el precio nuevo.</summary>
    public required DateTime EffectiveAtUtc { get; init; }

    /// <summary>La migración que lo agendó (de suscriptores para el plan, de precio para add-on y asiento).</summary>
    public Guid? MigrationId { get; init; }
}
