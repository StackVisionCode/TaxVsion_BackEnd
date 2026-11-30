using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.PaymentAppIntegrationEvents;

/// <summary>
/// Publicado por PaymentApp cuando el cargo prorrateado de un upgrade de plan (originado por
/// <see cref="SubscriptionIntegrationEvents.SubscriptionPlanChangeDueIntegrationEvent"/>) falla.
/// Sin WillRetry/NextRetryAtUtc a propósito: es un cargo interactivo iniciado por el usuario,
/// no dunning en background — un solo intento, y el request queda en PaymentFailed. Subscription
/// no toca el plan porque nunca lo había cambiado. Sin TenantSubscriptionId a propósito, igual
/// que <see cref="SubscriptionPlanChangePaymentSucceededIntegrationEvent"/>.
/// </summary>
[MessageIdentity(
    "BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SubscriptionPlanChangePaymentFailedIntegrationEvent"
)]
public sealed record SubscriptionPlanChangePaymentFailedIntegrationEvent : IntegrationEvent
{
    public required Guid PlanChangeRequestId { get; init; }
    public required Guid SaaSPaymentId { get; init; }
    public required string IdempotencyKey { get; init; }
    public required string FailureCode { get; init; }
    public required string FailureReason { get; init; }

    /// <summary>
    /// El usuario que pidió el upgrade de plan (<c>SaaSPayment.CreatedBy</c>) — cierre de la
    /// auditoría Fase 1B del plan de notificaciones dinámicas: sin este campo era imposible
    /// avisarle al usuario que su propio cargo falló.
    /// </summary>
    public required Guid RequestedByUserId { get; init; }
}
