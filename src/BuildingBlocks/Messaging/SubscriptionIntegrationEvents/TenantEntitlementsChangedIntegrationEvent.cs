using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>
/// Publicado por Subscription cada vez que se recalcula el entitlement snapshot de un
/// tenant (alta, cambio de plan, suspensión/reactivación, compra de seats, add-ons).
/// CloudStorage, Auth, Notification, Signature, Communication, Planner y Email lo
/// consumen para refrescar los límites/flags que aplican localmente. Es el único evento
/// de "algo cambió en la suscripción" del bounded context — reemplaza a los antiguos
/// SubscriptionActivated/PlanChanged/Suspended/SeatsPurchased (retirados en la fase de
/// cleanup). <see cref="EntitlementValues"/> trae el snapshot resuelto en el mismo
/// instante en que se calculó, así que no hace falta una llamada HTTP adicional a
/// Subscription para reaccionar — consumidores más adelante pueden seguir prefiriendo un
/// GET /entitlements/summary si necesitan el estado más reciente en vez del embebido aquí.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.SubscriptionIntegrationEvents.TenantEntitlementsChangedIntegrationEvent")]
public sealed record TenantEntitlementsChangedIntegrationEvent : IntegrationEvent
{
    public required long RevisionNumber { get; init; }
    public required string[] ChangedKeys { get; init; }
    public required string PlanCode { get; init; }
    public required string SubscriptionStatus { get; init; }
    public required int SeatCount { get; init; }
    public required int AvailableSeatCount { get; init; }

    /// <summary>
    /// Cupo efectivo de usuarios STAFF del tenant = `seats.max` incluido en el plan (3/10/25) + asientos
    /// STAFF (<c>SeatType.Standard</c>) no terminales comprados. Auth lo proyecta a
    /// <c>TenantPlanLimits.MaxUsers</c> y lo hace cumplir en <c>PlanGuard</c>. Distinto de
    /// <see cref="SeatCount"/> (todas las licencias de cualquier tipo). NON-required a propósito
    /// (evolución aditiva de un evento con ~7 consumidores): un mensaje viejo llega como null y Auth cae a
    /// <c>EntitlementValues["seats.max"]</c> — nunca a <see cref="SeatCount"/>, que arranca en 0.
    /// </summary>
    public int? MaxStaffUsers { get; init; }

    /// <summary>
    /// Inicio del período vigente de la suscripción. Su día local es el ancla de los cupos mensuales (P11): se
    /// reinician ese día de cada mes a medianoche de la oficina. Opcional: un mensaje viejo llega null y el
    /// consumidor sigue con el mes UTC.
    /// </summary>
    public DateTime? CurrentPeriodStartUtc { get; init; }

    /// <summary>Snapshot resuelto completo: EntitlementKey -&gt; valor stringificado
    /// (ej. "seats.max" -&gt; "15", "storage.max_bytes" -&gt; "107374182400",
    /// "module.signatures" -&gt; "True"). Mismo contenido que expondría
    /// GET /entitlements/summary en el instante del recálculo.</summary>
    public required IReadOnlyDictionary<string, string> EntitlementValues { get; init; }

    /// <summary>
    /// Claves de <see cref="EntitlementValues"/> cuyo valor base es una excepción de ESTA oficina (plan a la
    /// medida) y no el de su plan. Opcional y aditivo: un mensaje viejo llega null y se lee como "ninguna".
    /// Communication lo usa para dejar que la excepción pase el máximo global de la plataforma.
    /// </summary>
    public IReadOnlyList<string>? OverriddenKeys { get; init; }

    /// <summary>
    /// Claves que la plataforma pausó para todos ("Coming soon"); en <see cref="EntitlementValues"/> llegan en False.
    /// Opcional y aditivo: un mensaje viejo llega null y se lee como "ninguna".
    /// </summary>
    public IReadOnlyList<string>? PausedKeys { get; init; }

    /// <summary>
    /// Si la suscripción da acceso ahora (regla <c>SubscriptionAccess</c> de Subscription: Trialing, Active o
    /// PastDue, sin cobro retenido). Opcional y aditivo: un mensaje viejo llega null y el consumidor sigue con su
    /// regla anterior (comparar <see cref="SubscriptionStatus"/>).
    /// </summary>
    public bool? GrantsAccess { get; init; }

    /// <summary>
    /// V2-F5-L03: Subscription retiene el cobro porque la plataforma suspendió o cerró la oficina. Opcional y aditivo:
    /// un mensaje viejo llega null y el consumidor conserva lo que tenía.
    /// </summary>
    public bool? IsBillingHeld { get; init; }

    /// <summary>Desde cuándo se retiene el cobro; null si no hay retención o en mensajes viejos.</summary>
    public DateTime? BillingHeldAtUtc { get; init; }
}
