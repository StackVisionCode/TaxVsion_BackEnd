using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SignatureIntegrationEvents;

/// <summary>
/// PB-11: estado de conservación de una solicitud (fin del plazo y legal hold). CloudStorage lo guarda para
/// no dejar borrar el PDF firmado ni el acta desde la biblioteca. Lleva el estado completo: gana el más nuevo.
/// </summary>
[MessageIdentity("signature.request.retention-changed.v1")]
public sealed record SignatureRequestRetentionChangedIntegrationEvent : IntegrationEvent
{
    public required Guid SignatureRequestId { get; init; }
    public DateTime? CompletedAtUtc { get; init; }

    /// <summary>Fin del plazo de conservación; null mientras la solicitud no está completada.</summary>
    public DateTime? RetainUntilUtc { get; init; }

    public required bool LegalHold { get; init; }
    public required DateTime ChangedAtUtc { get; init; }
}
