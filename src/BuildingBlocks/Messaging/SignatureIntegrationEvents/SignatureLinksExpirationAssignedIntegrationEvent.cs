using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SignatureIntegrationEvents;

/// <summary>
/// SP-19 (D-98): los enlaces de firma abiertos de la oficina que no vencían ahora vencen en
/// <see cref="ExpiresAtUtc"/>. Avisa a la audiencia <see cref="AudiencePermission"/> para que reenvíe
/// lo que siga pendiente antes de esa fecha.
/// </summary>
[MessageIdentity("signature.links_expiration_assigned.v1")]
public sealed record SignatureLinksExpirationAssignedIntegrationEvent : IntegrationEvent
{
    /// <summary>Cuántas solicitudes recibieron vencimiento en esta pasada.</summary>
    public required int RequestCount { get; init; }

    public required DateTime ExpiresAtUtc { get; init; }

    /// <summary>Permiso de quienes reciben el aviso.</summary>
    public required string AudiencePermission { get; init; }
}
