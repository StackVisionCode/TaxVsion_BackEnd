using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SignatureIntegrationEvents;

/// <summary>
/// Un formulario intentó enviar una solicitud de firma automáticamente y la oficina no tenía solicitudes en el
/// período (cuota en Enforce): la solicitud quedó sin enviar. Signature lo publica con un <c>EventId</c> fijo por
/// solicitud, así un reintento no repite el aviso. Sin datos del cliente final.
/// </summary>
[MessageIdentity("signature.auto_send_blocked_by_quota.v1")]
public sealed record SignatureAutoSendBlockedByQuotaIntegrationEvent : IntegrationEvent
{
    public required Guid SignatureRequestId { get; init; }

    /// <summary>Nombre de la solicitud (el que ya muestran los otros avisos de firma).</summary>
    public required string Title { get; init; }

    /// <summary>Solicitudes del período; null si no se conoce.</summary>
    public long? Limit { get; init; }

    /// <summary>Cuándo se reinicia el período; null si no se conoce.</summary>
    public DateTime? PeriodEndUtc { get; init; }
}
