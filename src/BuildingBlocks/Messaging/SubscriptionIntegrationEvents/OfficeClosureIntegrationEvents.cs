using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>
/// CP-03 (D-12): la oficina canceló o dejó de pagar y se cierra en <see cref="ClosesAtUtc"/>; mientras tanto puede
/// exportar. Lo publica el job de cierre de Subscription a 30, 7 y 1 día. Notification avisa a todos los administradores.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record OfficeClosureNoticeDueIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "subscription.office_closure_notice_due.v1";

    public required Guid OfficeTenantId { get; init; }
    public required DateTime ClosesAtUtc { get; init; }

    /// <summary>30, 7 o 1.</summary>
    public required int DaysBefore { get; init; }

    /// <summary>Cancelled o NonPayment.</summary>
    public required string Cause { get; init; }
}

/// <summary>
/// CP-03 (D-12): venció la ventana de exportación. Tenant cierra la oficina (si no la cerró antes) y la deja en la
/// purga de siempre. Idempotente del lado de Tenant.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record OfficeClosureDueIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "subscription.office_closure_due.v1";

    public required Guid OfficeTenantId { get; init; }
    public required string Cause { get; init; }
    public required DateTime ClosesAtUtc { get; init; }
}
