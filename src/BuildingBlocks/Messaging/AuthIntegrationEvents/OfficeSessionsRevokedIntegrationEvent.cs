using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// El equipo de seguridad cortó todas las sesiones de una oficina para contener un incidente (V2-F3-L03).
/// <c>TenantId</c> es la oficina; sin datos personales ni del incidente. Auth fija el <c>EventId</c> por concesión:
/// Notification avisa una sola vez a sus administradores.
/// </summary>
[MessageIdentity("auth.office_sessions_revoked.v1")]
public sealed record OfficeSessionsRevokedIntegrationEvent : IntegrationEvent
{
    public required Guid GrantId { get; init; }
    public required int RevokedSessionCount { get; init; }
}
