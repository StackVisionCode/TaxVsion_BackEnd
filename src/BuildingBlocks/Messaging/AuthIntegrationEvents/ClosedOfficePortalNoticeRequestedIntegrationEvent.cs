using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// CP-09 (D-91): la oficina cerró y su cliente del portal tiene un plazo para entrar solo a descargar sus documentos y
/// recibos. Auth publica uno por cliente activo, después de guardar el plazo; Notification le manda el correo.
/// <c>TenantId</c> es la oficina cerrada. Auth fija el <c>EventId</c> por oficina, cliente y fecha de corte.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record ClosedOfficePortalNoticeRequestedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "auth.closed_office_portal_notice_requested.v1";

    public required Guid UserId { get; init; }
    public required string Email { get; init; }
    public string? FirstName { get; init; }
    public required string OfficeName { get; init; }

    /// <summary>Host de la oficina (<c>{slug}.{dominio}</c>), para el enlace al portal.</summary>
    public required string OfficeHost { get; init; }

    /// <summary>Fin del plazo de descarga: después se corta el acceso.</summary>
    public required DateTime AccessEndsAtUtc { get; init; }
}
