using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// El administrador de una oficina bloqueada o cerrada pidió la exportación de sus datos (o el pedido sigue sin
/// respuesta, <see cref="IsReminder"/>). Va a la plataforma: Notification avisa a los operadores que pueden liberarla.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record OfficeExportRequestedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "auth.office_export_requested.v1";

    public required Guid RequestId { get; init; }
    public required Guid OfficeTenantId { get; init; }
    public required string OfficeName { get; init; }

    /// <summary>Número visible del pedido, por ejemplo <c>EX-1042</c>.</summary>
    public required string TicketNumber { get; init; }

    /// <summary>Blocked o Closed.</summary>
    public required string OfficeState { get; init; }

    public required string RequestedByName { get; init; }
    public required DateTime RequestedAtUtc { get; init; }
    public bool IsReminder { get; init; }
}

/// <summary>
/// TaxOffix respondió el pedido. Notification manda el correo a quien lo pidió; trae la dirección porque una oficina
/// cerrada ya no resuelve destinatarios.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record OfficeExportDecidedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "auth.office_export_decided.v1";

    public required Guid RequestId { get; init; }
    public required Guid UserId { get; init; }
    public required string Email { get; init; }
    public string? FirstName { get; init; }
    public required string OfficeName { get; init; }
    public required string OfficeHost { get; init; }
    public required string TicketNumber { get; init; }
    public required bool Released { get; init; }
    public DateTime? ReleasedUntilUtc { get; init; }

    /// <summary>Código del motivo fijo cuando no se liberó.</summary>
    public string? DeclineReason { get; init; }
}

/// <summary>
/// Estado del pedido para quien lleva el plazo de cierre (Subscription): pendiente lo congela; respondido, lo extiende
/// por el tiempo de espera y nunca cierra antes del fin de la liberación. Lleva el estado completo: es idempotente.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record OfficeExportStateChangedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "auth.office_export_state_changed.v1";

    public required Guid RequestId { get; init; }
    public required Guid OfficeTenantId { get; init; }
    public required DateTime RequestedAtUtc { get; init; }

    /// <summary>Null mientras está pendiente.</summary>
    public DateTime? ResolvedAtUtc { get; init; }

    public DateTime? ReleasedUntilUtc { get; init; }
}
