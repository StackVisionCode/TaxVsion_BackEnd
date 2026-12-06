using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Un operador activo todavía no firmó la versión vigente del aviso (DV2-22): Notification le manda el correo con el
/// enlace a la consola. No lleva el texto del aviso.
/// </summary>
[MessageIdentity("auth.operator_attestation.requested.v1")]
public sealed record OperatorAttestationRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }
    public required Guid NoticeVersionId { get; init; }
    public required int NoticeVersion { get; init; }
}
