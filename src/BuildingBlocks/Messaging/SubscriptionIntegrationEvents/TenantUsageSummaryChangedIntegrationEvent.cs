using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>
/// Consumo de una clave en un período, publicado por su servicio dueño (Signature, Communication, Financial
/// Insights, Connectors, CloudStorage, Campaigns) desde su libro de cuota y por el outbox, en la misma transacción
/// que el contador. Subscription lo proyecta para <c>GET /subscriptions/me/usage</c>. Solo informa: nunca es el
/// freno de un límite. Regulado (≤ 1 cada 5 min por oficina y clave, más los cruces del 80 % y del 100 % y el cambio
/// de período); <see cref="Sequence"/> es monótona por (oficina, clave, período) y el consumidor descarta la menor.
/// No lleva el límite (lo tiene la foto de Subscription) ni datos personales.
/// </summary>
[MessageIdentity("subscription.usage_summary_changed.v1")]
public sealed record TenantUsageSummaryChangedIntegrationEvent : IntegrationEvent
{
    public required string Key { get; init; }

    /// <summary>Fecha de inicio del período (<c>yyyy-MM-dd</c>) o <c>ongoing</c> en capacidad y concurrencia.</summary>
    public required string PeriodKey { get; init; }

    public required DateTime PeriodStartUtc { get; init; }

    /// <summary>Inicio del período siguiente; null en capacidad y concurrencia.</summary>
    public DateTime? PeriodEndUtc { get; init; }

    public required long Used { get; init; }
    public required long Reserved { get; init; }
    public required long Sequence { get; init; }
    public required DateTime MeasuredAtUtc { get; init; }
}
